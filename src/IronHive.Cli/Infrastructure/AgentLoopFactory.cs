using IndexThinking.Agents;
using IndexThinking.Client;
using IronHive.Agent.Context;
using IronHive.Agent.Delegation;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Loop;
using IronHive.Agent.Mcp;
using IronHive.Agent.Permissions;
using IronHive.Agent.Providers;
using IronHive.Agent.Skills;
using IronHive.Agent.Tracking;
using IronHive.Host.Config;
using IronHive.Host.Context;
using IronHive.Host.Oops;
using IronHive.Host.Providers;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using FileToolOptions = IronHive.Agent.Tools.FileToolOptions;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Factory for creating IAgentLoop instances with runtime configuration.
/// </summary>
public sealed partial class AgentLoopFactory : IHostAgentLoopFactory, IDisposable
{
    private readonly IChatClientFactory _clientFactory;
    private readonly IThinkingTurnManager _turnManager;
    private readonly IOopsService? _oopsService;
    private readonly WebSearchTool? _webSearchTool;
    private readonly DeepResearchTool? _deepResearchTool;
    private readonly IMcpPluginManager? _mcpPluginManager;
    private readonly McpToolSynchronizer? _mcpTools;
    private readonly ILogger<AgentLoopFactory>? _logger;
    private readonly CompactionConfig? _compactionConfig;
    private readonly IErrorRecoveryService? _errorRecovery;
    private readonly IUsageLimiter? _usageLimiter;
    private readonly AdvisorConfig? _advisor;
    private readonly SkillsLoader? _skills;
    private readonly FileToolOptions? _fileToolOptions;
    private readonly IronHive.Agent.Tools.ShellToolOptions _shellToolOptions;
    // The variables the plugins' header sources read. They are known only once the plugin file is read, after the shell tool
    // exists, so the tool asks for them before each command.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _pluginCredentialVariables = new(StringComparer.Ordinal);

    /// <summary>The environment variables the commands of the shell tool do not get, as known now.</summary>
    internal IEnumerable<string> HiddenVariables =>
        [.. _shellToolOptions.RemoveEnvironmentVariables, .. _shellToolOptions.MoreEnvironmentVariablesToRemove?.Invoke() ?? []];
    private readonly IronHive.Agent.Mcp.IMcpElicitationHandler? _askUserHandler;
    private readonly Func<bool>? _askUserAvailable;
    private readonly PermissionConfig? _permissions;
    private readonly IronHive.Agent.Mode.IToolCallPolicy? _toolCallPolicy;
    private readonly UsageLimitsConfig? _budget;
    private readonly AgentsMdHostConfig? _agentsMd;
    private readonly ToolRetrievalHostConfig? _toolRetrieval;
    private readonly IronHive.Agent.Context.IToolAvailability? _toolAvailability;
    private readonly ChatBehaviorConfig _chatBehavior;
    private readonly DelegationHostConfig? _delegation;
    private readonly IChatClientFactory? _plainClients;
    private readonly HistorySummaryConfig? _historySummary;
    private int _mcpPluginsLoaded;
    private readonly WorkspaceConfigPolicy _workspace;

    private const string PromptIntroduction = """
        You are a helpful AI assistant with access to tools for file, system, and web operations.

        ## Tool Usage Guidelines
        - Use tools only when necessary to complete the user's request.
        - When a tool returns a success message, trust it and DO NOT verify with additional tool calls.
        - After completing a task (e.g., writing a file), immediately report the result to the user.
        - Avoid redundant operations: do not read a file you just wrote, or list a directory just to confirm.
        - If a tool fails, explain the error and ask for clarification if needed.
        """;

    private const string PromptWebSearch = """
        ## Web Search
        - Use WebSearch to find up-to-date information from the web.
        - Use ExploreSite to analyze a website's structure via robots.txt and sitemap.
        """;

    private const string PromptDeepResearch = """
        ## Deep Research
        - Use DeepResearch for complex queries requiring multi-step investigation.
        - It autonomously searches, analyzes sources, and generates a comprehensive report.
        - Choose depth: 'quick' (1-2 min), 'standard' (3-5 min), or 'comprehensive' (10-15 min).
        """;

    private const string PromptClosing = """
        ## MCP Plugins
        - Additional tools may be available via MCP plugins (e.g., desktop automation, screen capture).
        - MCP tools are prefixed with the plugin name (e.g., system-harness).
        - Use the help tool to discover available commands when working with MCP plugins.

        ## Response Format
        - Be concise and direct in your responses.
        - After using tools, summarize what was done without repeating tool output verbatim.
        """;

    public AgentLoopFactory(
        IChatClientFactory clientFactory,
        IThinkingTurnManager turnManager,
        IOopsService? oopsService = null,
        WebSearchTool? webSearchTool = null,
        DeepResearchTool? deepResearchTool = null,
        IMcpPluginManager? mcpPluginManager = null,
        ILogger<AgentLoopFactory>? logger = null,
        CompactionConfig? compactionConfig = null,
        IErrorRecoveryService? errorRecovery = null,
        IUsageLimiter? usageLimiter = null,
        AdvisorConfig? advisor = null,
        IEnumerable<IronHive.Agent.Context.ISystemInstructionContributor>? instructionContributors = null,
        SkillsLoader? skills = null,
        FileToolOptions? fileToolOptions = null,
        PermissionConfig? permissions = null,
        UsageLimitsConfig? budget = null,
        AgentsMdHostConfig? agentsMd = null,
        ToolRetrievalHostConfig? toolRetrieval = null,
        DelegationHostConfig? delegation = null,
        IChatClientFactory? plainClients = null,
        ChatBehaviorConfig? chatBehavior = null,
        HistorySummaryConfig? historySummary = null,
        ShellHostConfig? shell = null,
        IronHive.Agent.Mcp.IMcpElicitationHandler? askUserHandler = null,
        Func<bool>? askUserAvailable = null,
        WorkspaceConfigPolicy? workspace = null,
        IronHive.Agent.Mode.IToolCallPolicy? toolCallPolicy = null,
        IronHive.Agent.Context.IToolAvailability? toolAvailability = null)
    {
        _toolCallPolicy = toolCallPolicy;
        _toolAvailability = toolAvailability;
        _workspace = workspace ?? WorkspaceConfigPolicy.ReadWorkingFolder;
        _askUserHandler = askUserHandler;
        _askUserAvailable = askUserAvailable;
        // The shell tool's commands do not see the provider API keys this host reads unless the config keeps them.
        var shellConfig = shell ?? new ShellHostConfig();
        _shellToolOptions = shellConfig.ToToolOptions(() => _pluginCredentialVariables.Keys)
            with
        { Background = shellConfig.BackgroundCommands ? _background : null };
        _chatBehavior = chatBehavior ?? new ChatBehaviorConfig();
        _delegation = delegation;
        _plainClients = plainClients;
        _historySummary = historySummary;
        _budget = budget;
        _agentsMd = agentsMd;
        _toolRetrieval = toolRetrieval;
        _instructionContributors = instructionContributors?.ToArray() ?? [];
        _skills = skills;
        ReportSkillDiagnostics(skills, logger);
        _fileToolOptions = WithReadRulesFromPermissions(fileToolOptions, permissions);
        _permissions = permissions;
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _turnManager = turnManager ?? throw new ArgumentNullException(nameof(turnManager));
        _oopsService = oopsService;
        _webSearchTool = webSearchTool;
        _deepResearchTool = deepResearchTool;
        _mcpPluginManager = mcpPluginManager;
        _mcpTools = mcpPluginManager is null ? null : new McpToolSynchronizer(mcpPluginManager, logger, IsOffered);
        _logger = logger;
        _compactionConfig = compactionConfig;
        _errorRecovery = errorRecovery;
        _usageLimiter = usageLimiter;
        _advisor = advisor;
    }

    private readonly IronHive.Agent.Context.ISystemInstructionContributor[] _instructionContributors;

    // The permission rules judge a directory tool by the folder it is pointed at, so a Read rule says nothing about what lies
    // under a search from the working directory. The rules' own verdicts become the tools' read rules: what they refuse for
    // ReadFile is not listed or searched, and a search returns no line of a file ReadFile would ask a person about, unless the
    // search itself was asked about on the same terms. That exception relies on the search having passed the approval gate:
    // the host's DI setup gives every loop one, while a caller that builds this factory over an ungated client factory does
    // not get the question. Read rules the host passed itself are the ones in force.
    private static FileToolOptions? WithReadRulesFromPermissions(FileToolOptions? options, PermissionConfig? permissions)
    {
        if (permissions is null || options?.ReadRules is not null)
        {
            return options;
        }

        return (options ?? new FileToolOptions()) with { ReadRules = new PermissionEvaluator(permissions).ToReadRules() };
    }

    // What the model left running belongs to this process: it ends with it, however the run ends.
    private readonly IronHive.Agent.Tools.BackgroundCommands _background = new();

    /// <summary>Stops the commands the model left running in the background.</summary>
    public void Dispose() => _background.Dispose();

    // The model reads an image file when it can be shown one, unless the host decided that itself. A delegated agent uses the same
    // tools with a client and model of its own, which are not known here: it is shown none.
    private static FileToolOptions ShowingImages(FileToolOptions? options, IChatClient client, string? modelId) =>
        options is { ReadsImages: not null }
            ? options
            : (options ?? new FileToolOptions()) with { ReadsImages = () => IronHive.Agent.Delegation.DelegationScope.AgentName is null && ToolImages.AreShown(client, modelId) };

    /// <inheritdoc />
    public Task<IAgentLoop> CreateAsync(CancellationToken cancellationToken = default)
        => CreateAsync(new AgentLoopFactoryOptions(), cancellationToken);

    /// <inheritdoc />
    public async Task<IAgentLoop> CreateAsync(AgentLoopFactoryOptions options, CancellationToken cancellationToken = default)
        => (await CreateWithPipelineAsync(options, cancellationToken)).Loop;

    /// <inheritdoc />
    public async Task<CreatedAgentLoop> CreateWithPipelineAsync(AgentLoopFactoryOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Get chat client based on provider/model options asynchronously
        var chatClient = options.Provider is not null
            ? await _clientFactory.CreateAsync(options.Provider, options.Model, cancellationToken)
            : await _clientFactory.CreateAsync(options.Model, cancellationToken);

        // One working directory for the loop: the tools resolve relative paths against it, and the permission
        // rules judge the resolved path against theirs. If the two differ, a rule such as `Read: src/**` is
        // matched against a path the tool never opens — so a mismatch is refused here, not discovered later.
        var workingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        EnsurePermissionsJudgeTheToolsDirectory(workingDirectory);

        var modelId = options.Model ?? chatClient.GetService<ChatClientMetadata>()?.DefaultModelId;

        // Create agent options with built-in tools (with oops versioning and web search support)
        // A list the loop reads every turn and that tools can be added to while it runs: an MCP server that connects after the
        // loop was built (McpToolSynchronizer) has its tools offered from the next turn on.
        var tools = new IronHive.Agent.Tools.LiveToolList(
            BuiltInTools.GetAll(workingDirectory, _oopsService, _webSearchTool, _deepResearchTool,
                ShowingImages(_fileToolOptions, chatClient, modelId), _shellToolOptions));

        // Agent Skills: the metadata reaches the instructions through the loader's contributor (registered
        // in the container); the bodies need this tool.
        if (_skills is not null && _skills.Skills.Count > 0)
        {
            tools.Add(_workspace.Installed.Reading(_skills.LoadTool));
        }

        // Load MCP plugins and add their tools
        await LoadMcpToolsAsync(tools, cancellationToken);

        // The usage budget is per session: a limiter an embedder registered is used as is; otherwise each loop gets its
        // own from the configured budget, so two server sessions do not spend one budget.
        var usageLimiter = _usageLimiter ?? CreateBudgetLimiter(_budget);

        // The advisor: a stronger model the working model can consult. One tool per loop, so MaxCalls is per session.
        if (!string.IsNullOrWhiteSpace(_advisor?.Model))
        {
            var advisorClient = _advisor.Provider is not null
                ? await _clientFactory.CreateAsync(_advisor.Provider, _advisor.Model, cancellationToken)
                : await _clientFactory.CreateAsync(_advisor.Model, cancellationToken);
            tools.Add(AdvisorTool.Create(advisorClient, new AdvisorOptions
            {
                MaxCalls = _advisor.MaxCalls > 0 ? _advisor.MaxCalls : null,
                ModelId = _advisor.Model,
                UsageLimiter = usageLimiter,
            }));
        }

        // Delegation: one tool per configured Ironbees agent. A delegated run calls its tools through this session's
        // pipeline and spends this session's budget; its clients are plain provider clients (see DelegationWiring).
        var delegation = _delegation;
        if (delegation is { Agents.Count: > 0 } && _workspace.SkipsWorkingFolder
            && !Path.IsPathRooted(string.IsNullOrWhiteSpace(delegation.AgentsDirectory) ? "agents" : delegation.AgentsDirectory))
        {
            // A relative agents directory would be read from the working folder; refuse it rather than resolve it there.
            LogDelegationRefused(_logger);
            delegation = null;
        }

        if (delegation is { Agents.Count: > 0 })
        {
            var delegationClients = _plainClients ?? throw new InvalidOperationException(
                "Delegation is configured, but the factory was given no plain chat client factory for delegated agents.");
            var sessionTools = tools;
            foreach (var delegationTool in await Delegation.DelegationWiring.CreateToolsAsync(
                delegation, workingDirectory, chatClient, delegationClients, () => sessionTools, modelId, usageLimiter,
                cancellationToken))
            {
                tools.Add(delegationTool);
            }
        }

        // Wire context compaction from host config so long sessions compact history
        // instead of overflowing. Without this the loop's ContextManager stays null and
        // CompactionConfig is inert. Model-aware so the context window matches the active model.
        var contextManager = HostContextManagerFactory.Create(
            _compactionConfig, options.Model, InstructionContributorsFor(workingDirectory),
            await CreateHistorySummarizerAsync(cancellationToken));

        // A provider that knows the window it was started with (local inference) says it; a configured one stays in force.
        if (_compactionConfig?.MaxContextTokens is null
            && chatClient.GetService<IContextSizeProvider>() is { MaxContextTokens: > 0 } sized)
        {
            contextManager.LearnContextWindow(sized.MaxContextTokens);
        }

        // The tool that reads back a masked or shortened result is bound to this loop's manager.
        if (_chatBehavior.RetrieveToolResults)
        {
            tools.Add(IronHive.Agent.Context.CompactedResultTool.Create(contextManager));
        }

        // The tool a model uses to tell the approver what it weighed; the approval gate reads the proposal from the step that
        // holds both calls, and the server runners carry it on the hitl_request.
        if (_chatBehavior.ApprovalProposals)
        {
            tools.Add(IronHive.Agent.Mode.ApprovalProposalTool.Create());
        }

        // The tool a model uses to ask the person a question with choices: the question rides the same form bridge as an MCP
        // server's form-mode question, and the tool refuses when no client is attached to answer.
        if (_chatBehavior.AskUser && _askUserHandler is not null)
        {
            tools.Add(IronHive.Agent.Tools.AskUserTool.Create(_askUserHandler, _askUserAvailable));
        }

        // A tool the rules let no call of pass is not offered: the model would pay for its schema and spend a step on the refusal.
        // Plugins that connect from here on are filtered by the synchronizer.
        var refused = tools.Where(tool => !IsOffered(tool)).ToList();
        if (refused.Count > 0)
        {
            tools.Replace(refused, []);
            ReportToolsNotOffered(refused);
        }

        var agentOptions = new IronHive.Agent.Loop.AgentOptions
        {
            SystemPrompt = options.SystemPrompt ?? SystemPromptFor(tools),
            // Unset sends no temperature at all: the model's own default applies (some models accept nothing else).
            Temperature = options.Temperature ?? _chatBehavior.Temperature,
            // Read when the loop is created, so `run --max-output-tokens` (which sets it first) applies.
            MaxTokens = options.MaxTokens ?? _chatBehavior.MaxOutputTokens,
            // Read here for the same reason: `run --reasoning-effort` sets it first.
            Reasoning = _chatBehavior.ReasoningEffort is { } effort
                ? new ReasoningOptions { Effort = ReasoningEffortName.Parse(effort, "chatBehavior.reasoningEffort") }
                : null,
            Tools = tools,
            // Prices the usage the budget counts (TokenMeter catalog); an unknown model is counted in tokens only.
            ModelId = modelId,
            ToolRetrievalOptions = ToolRetrievalOptionsFrom(_toolRetrieval, _toolAvailability),
        };

        // Create ThinkingAgentLoop with IndexThinking support
        var loop = new ThinkingAgentLoop(
            chatClient, _turnManager, agentOptions, options.ThinkingOptions, contextManager: contextManager,
            toolRetriever: _toolRetrieval?.Enabled == true ? new IronHive.Agent.Context.KeywordToolRetriever() : null,
            errorRecovery: _errorRecovery, usageLimiter: usageLimiter);
        return new CreatedAgentLoop(loop)
        {
            Pipeline = chatClient.GetService<IronHive.Agent.Invocation.ToolInvocationPipeline>(),
            ModelId = modelId,
        };
    }

    private void ReportToolsNotOffered(List<AITool> refused)
    {
        if (_logger is { } logger && logger.IsEnabled(LogLevel.Information))
        {
            var names = string.Join(", ", refused.Select(tool => tool.Name));
            LogToolsNotOffered(logger, refused.Count, names);
        }
    }

    private bool IsOffered(AITool tool) => _toolCallPolicy?.RefusesEveryCall(tool.Name) != true;

    // A section that tells the model to use a tool is left out when the tool is not there.
    private static string SystemPromptFor(IEnumerable<AITool> tools)
    {
        var names = tools.Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);
        return string.Join("\n\n", new[]
        {
            PromptIntroduction,
            names.Contains(nameof(WebSearchTool.WebSearch)) ? PromptWebSearch : null,
            names.Contains(nameof(DeepResearchTool.DeepResearch)) ? PromptDeepResearch : null,
            PromptClosing,
        }.Where(section => section is not null));
    }

    /// <summary>
    /// The configured history summarizer, or <c>null</c> when <c>historySummary.model</c> is unset. A plain provider
    /// client: the summary request carries no tools, and the token budget guard must not refuse it — it is sent exactly
    /// when the history is near the window.
    /// </summary>
    private async Task<IChatClient?> CreateHistorySummarizerAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_historySummary?.Model))
        {
            return null;
        }

        var clients = _plainClients ?? throw new InvalidOperationException(
            "historySummary.model is set, but the factory was given no plain chat client factory for the summarizer.");
        return _historySummary.Provider is not null
            ? await clients.CreateAsync(_historySummary.Provider, _historySummary.Model, cancellationToken)
            : await clients.CreateAsync(_historySummary.Model, cancellationToken);
    }

    /// <summary>The library options for the configured section, or <c>null</c> when tool retrieval is off.</summary>
    internal static IronHive.Agent.Context.ToolRetrievalOptions? ToolRetrievalOptionsFrom(
        ToolRetrievalHostConfig? config, IronHive.Agent.Context.IToolAvailability? availability = null)
    {
        if (config?.Enabled != true)
        {
            return null;
        }

        var defaults = new IronHive.Agent.Context.ToolRetrievalOptions();
        return defaults with
        {
            MaxTools = config.MaxTools > 0 ? config.MaxTools : defaults.MaxTools,
            MinRelevanceScore = config.MinRelevanceScore ?? defaults.MinRelevanceScore,
            MinScoredSlots = config.MinScoredSlots,
            AlwaysInclude = config.AlwaysInclude.Count > 0 ? [.. config.AlwaysInclude] : null,
            StickyToolLimit = config.StickyToolLimit,
            StickyChangeScore = config.StickyChangeScore ?? defaults.StickyChangeScore,
            ToolSearch = ToolSearchOptionsFrom(config.Search, availability),
        };
    }

    /// <summary>The library options for <c>toolRetrieval.search</c>, or <c>null</c> when tool search is off.</summary>
    private static IronHive.Agent.Context.ToolSearchOptions? ToolSearchOptionsFrom(
        ToolSearchHostConfig? config, IronHive.Agent.Context.IToolAvailability? availability)
    {
        if (config?.Enabled != true)
        {
            return null;
        }

        if (config.MaxResults < 0)
        {
            throw new InvalidOperationException($"toolRetrieval.search.maxResults must be 0 (the default) or more, not {config.MaxResults}.");
        }

        if (config.MaxToolsPerTurn < 0)
        {
            throw new InvalidOperationException($"toolRetrieval.search.maxToolsPerTurn must be 0 (the default) or more, not {config.MaxToolsPerTurn}.");
        }

        if (config.MinRelevanceScore is < 0f or > 1f)
        {
            throw new InvalidOperationException($"toolRetrieval.search.minRelevanceScore must be between 0 and 1, not {config.MinRelevanceScore}.");
        }

        var defaults = new IronHive.Agent.Context.ToolSearchOptions();
        return defaults with
        {
            MaxResults = config.MaxResults > 0 ? config.MaxResults : defaults.MaxResults,
            MinRelevanceScore = config.MinRelevanceScore ?? defaults.MinRelevanceScore,
            MaxToolsPerTurn = config.MaxToolsPerTurn > 0 ? config.MaxToolsPerTurn : defaults.MaxToolsPerTurn,
            Availability = availability,
        };
    }

    /// <summary>
    /// The registered contributors, plus — unless <c>agentsMd.enabled</c> is <c>false</c> — the AGENTS.md files of this
    /// loop's working directory (each server session has its own).
    /// </summary>
    private IronHive.Agent.Context.ISystemInstructionContributor[] InstructionContributorsFor(string workingDirectory)
    {
        if (_agentsMd?.Enabled == false)
        {
            return _instructionContributors;
        }

        var agentsMdOptions = _agentsMd is { MaxCharacters: > 0 } configured
            ? new IronHive.Agent.Context.AgentsMdOptions { MaxCharacters = configured.MaxCharacters }
            : null;
        return [.. _instructionContributors, new IronHive.Agent.Context.AgentsMdInstructions(workingDirectory, agentsMdOptions)];
    }

    /// <summary>A limiter for one session from the configured budget, or <c>null</c> when it sets no limit.</summary>
    internal static IUsageLimiter? CreateBudgetLimiter(UsageLimitsConfig? budget) =>
        budget is { } b && (b.MaxSessionTokens > 0 || b.MaxSessionCost > 0) ? new UsageLimiter(b) : null;

    private void EnsurePermissionsJudgeTheToolsDirectory(string toolsDirectory)
    {
        if (_permissions is null)
        {
            return;
        }

        // Rules with no directory of their own judge against the process's: they must still be the tools' directory, or a
        // rule such as `read: private/**` says nothing about the folder the tools list and search
        var permissionsDirectory = _permissions.WorkingDirectory is { Length: > 0 } configured ? configured : Directory.GetCurrentDirectory();

        var tools = Path.TrimEndingDirectorySeparator(Path.GetFullPath(toolsDirectory));
        var rules = Path.TrimEndingDirectorySeparator(Path.GetFullPath(permissionsDirectory));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(tools, rules, comparison))
        {
            throw new InvalidOperationException(
                $"The loop's tools work in '{tools}' but the permission rules judge paths against '{rules}'. " +
                "Give both the same working directory (PermissionConfig.WorkingDirectory, or AgentLoopFactoryOptions.WorkingDirectory).");
        }
    }

    /// <summary>
    /// Loads MCP plugins from configuration and adds their tools to the tool list.
    /// Plugin loading is resilient — connection failures are logged but don't block agent creation.
    /// </summary>
    private async Task LoadMcpToolsAsync(IronHive.Agent.Tools.LiveToolList tools, CancellationToken cancellationToken)
    {
        if (_mcpPluginManager is null)
        {
            return;
        }

        // Thread-safe: load plugin config only once per factory lifetime
        if (Interlocked.CompareExchange(ref _mcpPluginsLoaded, 1, 0) == 0)
        {
            // The host's own statement of what the engine needs: a file that cannot be read stops the start, instead of leaving the
            // engine without the tools the host depends on. Its entries that fail to connect stay resilient, like any plugin's.
            var hostConfig = _workspace.PluginsFile is { } hostFile ? ReadHostPluginsFile(hostFile) : null;
            try
            {
                // The folder's own file is used as far as a person approved it (WorkspaceTrust).
                var config = hostConfig ?? _workspace.ReadPlugins() ?? new McpPluginsConfig();
                foreach (var issue in config.Issues)
                {
                    if (issue.Kind == McpConfigIssueKind.Refused)
                    {
                        LogMcpPluginEntryRefused(_logger, issue.Entry ?? "(document)", issue.Message);
                    }
                    else
                    {
                        LogMcpPluginEntryIgnored(_logger, issue.Entry ?? "(document)", issue.Message);
                    }
                }

                // Before the connects: a plugin that fails to connect still names a credential the host reads.
                foreach (var source in config.Plugins.Values.SelectMany(plugin => plugin.HeaderSources?.Values ?? []))
                {
                    if (McpHeaderSources.EnvironmentVariableOf(source) is { } variable)
                    {
                        _pluginCredentialVariables.TryAdd(variable, true);
                    }
                }

                foreach (var variable in _workspace.Installed.CredentialVariables)
                {
                    _pluginCredentialVariables.TryAdd(variable, true);
                }

                if (config.Plugins.Count > 0)
                {
                    await _mcpPluginManager.LoadFromConfigAsync(config, cancellationToken: cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogMcpPluginLoadFailed(_logger, ex);
            }
        }

        // Add tools from connected plugins, one plugin at a time: the synchronizer must know which tools belong to which plugin
        // to replace them when that plugin connects again. A plugin whose listing fails does not hide the others.
        var byPlugin = new Dictionary<string, IReadOnlyList<AITool>>(StringComparer.Ordinal);
        foreach (var plugin in _mcpPluginManager.ConnectedPlugins.OrderBy(name => name, StringComparer.Ordinal))
        {
            try
            {
                var pluginTools = await _mcpPluginManager.GetToolsAsync(plugin, cancellationToken);
                foreach (var tool in pluginTools)
                {
                    tools.Add(tool);
                }

                byPlugin[plugin] = pluginTools;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogMcpToolsFailed(_logger, ex);
            }
        }

        // Followed even when no plugin is connected yet: those that failed at start are connected later (PendingPlugins).
        _mcpTools?.Track(tools, byPlugin);
    }

    // The path is the host's own (an argument or a variable of the process), never the folder's. It must be absolute: a relative one
    // would be resolved in the working folder, which is the place this option exists to stay out of.
    internal static McpPluginsConfig ReadHostPluginsFile(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException(
                $"The plugins file '{path}' (--plugins-file / IRONHIVE_PLUGINS_FILE) must be an absolute path.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"The plugins file '{path}' (--plugins-file / IRONHIVE_PLUGINS_FILE) does not exist.", path);
        }

        try
        {
            return McpPluginsConfigLoader.LoadFromFile(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not JSON or YAML, a root that is not an object, an extension the reader does not know, a file it cannot open.
            throw new InvalidOperationException($"The plugins file '{path}' (--plugins-file / IRONHIVE_PLUGINS_FILE) cannot be read: {ex.Message}", ex);
        }
    }

    // A skill file the agent layer refused is invisible otherwise: the loader drops it and the agent just lacks the skill. The path and the
    // reason come from the operator's own skill folders and the discovery diagnostic about them, not from a model or a sender.
    private static void ReportSkillDiagnostics(IronHive.Agent.Skills.SkillsLoader? skills, ILogger? logger)
    {
        if (skills is null)
        {
            return;
        }

        foreach (var diagnostic in skills.Diagnostics)
        {
            if (SkillDiagnosticsReport.LevelFor(diagnostic) == LogLevel.Warning)
            {
                LogSkillRefused(logger, diagnostic.Path, diagnostic.Message);
            }
            else
            {
                LogSkillNote(logger, diagnostic.Path, diagnostic.Message);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skill '{Path}' was not used: {Problem}")]
    private static partial void LogSkillRefused(ILogger? logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skills: '{Path}': {Problem}")]
    private static partial void LogSkillNote(ILogger? logger, string path, string problem);
    [LoggerMessage(Level = LogLevel.Warning, Message = "Delegation is not set up: delegation.agentsDirectory is relative, and this run does not read the working folder as configuration (--no-workspace-config); give an absolute path")]
    private static partial void LogDelegationRefused(ILogger? logger);

    // Tool names: the engine's own, or those of the servers the operator configured.
    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} tool(s) are not offered to the model, because the permission rules refuse every call of them: {Tools}")]
    private static partial void LogToolsNotOffered(ILogger? logger, int count, string tools);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load MCP plugins from configuration")]
    private static partial void LogMcpPluginLoadFailed(ILogger? logger, Exception ex);

    // The entry name and the problem come from the operator's own plugins file and the reader's diagnostic about it -
    // configuration, not anything a sender or a model wrote. A refused URL is never echoed (McpPluginsConfigLoader).
    [LoggerMessage(Level = LogLevel.Warning, Message = "MCP plugin entry '{Entry}' was not loaded: {Problem}")]
    private static partial void LogMcpPluginEntryRefused(ILogger? logger, string entry, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP plugin entry '{Entry}': {Problem}")]
    private static partial void LogMcpPluginEntryIgnored(ILogger? logger, string entry, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to get tools from MCP plugins")]
    private static partial void LogMcpToolsFailed(ILogger? logger, Exception ex);
}
