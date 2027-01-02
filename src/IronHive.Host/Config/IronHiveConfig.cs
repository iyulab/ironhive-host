using IronHive.Agent.Context;
using IronHive.Agent.Permissions;
using IronHive.Agent.Tracking;
using IronHive.Providers.OpenAI.Compatible;
using YamlDotNet.Serialization;

namespace IronHive.Host.Config;

/// <summary>
/// Configuration for IronHive CLI.
/// Loaded from .env file and environment variables.
/// </summary>
public class IronHiveConfig
{
    /// <summary>
    /// GpuStack configuration (primary provider).
    /// </summary>
    public GpuStackConfig GpuStack { get; set; } = new();

    /// <summary>
    /// OpenAI configuration.
    /// </summary>
    [YamlMember(Alias = "openai")]
    public OpenAIConfig OpenAI { get; set; } = new();

    /// <summary>
    /// Anthropic configuration.
    /// </summary>
    public AnthropicConfig Anthropic { get; set; } = new();

    /// <summary>
    /// Google AI configuration.
    /// </summary>
    [YamlMember(Alias = "googleai")]
    public GoogleAIConfig GoogleAI { get; set; } = new();

    /// <summary>
    /// Xai (Grok) configuration.
    /// </summary>
    public XaiConfig Xai { get; set; } = new();

    /// <summary>
    /// LMSupply configuration (fallback provider).
    /// </summary>
    [YamlMember(Alias = "lmsupply")]
    public LMSupplyConfig LMSupply { get; set; } = new();

    /// <summary>
    /// Ollama configuration.
    /// </summary>
    public OllamaConfig Ollama { get; set; } = new();

    /// <summary>
    /// LMStudio configuration.
    /// </summary>
    [YamlMember(Alias = "lmstudio")]
    public LMStudioConfig LMStudio { get; set; } = new();

    /// <summary>
    /// Any server that speaks the OpenAI Chat Completions API — an organization's model gateway, vLLM, llama-server, a
    /// cloud provider's compatible endpoint. Provider name <c>openaiCompatible</c>. The <c>openai</c> provider speaks
    /// the Responses API instead.
    /// </summary>
    [YamlMember(Alias = "openaiCompatible")]
    public OpenAICompatibleHostConfig OpenAICompatible { get; set; } = new();

    /// <summary>
    /// Providers declared as data: any number of them, each named by its <c>id</c> and reached over the wire format it
    /// declares (<c>OpenAIChatCompletions</c>, <c>OpenAIResponses</c>, <c>Anthropic</c>, <c>GoogleAI</c>). They come after the
    /// named blocks above in the default order. Edit <c>config.yaml</c>; <c>ironhive set</c> does not write lists.
    /// </summary>
    public List<DeclaredProviderConfig> Providers
    {
        get => _providers;
        // `providers:` with nothing under it, or an item with nothing in it, is read as an empty list or an incomplete entry
        // (reported with the others), not as null.
        set => _providers = value is null ? [] : value.Contains(null!) ? [.. value.Select(e => e ?? new DeclaredProviderConfig())] : value;
    }

    private List<DeclaredProviderConfig> _providers = [];

    /// <summary>
    /// Permission configuration for pattern-based allow/deny/ask rules.
    /// </summary>
    public PermissionConfig Permissions { get; set; } = PermissionConfig.CreateDefault();

    /// <summary>
    /// Compaction configuration for context management. Uses the agent's
    /// <see cref="IronHive.Agent.Context.CompactionConfig"/> directly (single source of truth;
    /// the host previously duplicated a subset of these fields).
    /// </summary>
    public CompactionConfig Compaction { get; set; } = new();

    /// <summary>
    /// Usage budget per agent session (one agent loop — a CLI session, or one server session): <c>maxSessionTokens</c>,
    /// <c>maxSessionCost</c> (USD, priced from the TokenMeter catalog), <c>warningThreshold</c>, <c>stopOnLimit</c>. Uses the
    /// agent's <see cref="UsageLimitsConfig"/> directly. Checked before every model call, each tool round included; a call
    /// past the limit ends the turn with <c>UsageLimitExceededException</c>. Zero (the default) means no limit.
    /// </summary>
    public UsageLimitsConfig Budget { get; set; } = new();

    /// <summary>
    /// AGENTS.md loading for CLI / <c>run --server</c> loops: the files from the repository root down to the session's
    /// working directory join the system instructions, nearest last. On unless <see cref="AgentsMdHostConfig.Enabled"/>
    /// is <c>false</c>.
    /// </summary>
    public AgentsMdHostConfig AgentsMd { get; set; } = new();

    /// <summary>
    /// Tool retrieval for CLI / <c>run --server</c> loops: when on, each request sends the model only the tools most
    /// relevant to the user's request (<c>IronHive.Agent.Context.KeywordToolRetriever</c>) instead of every registered
    /// tool. Off unless <see cref="ToolRetrievalHostConfig.Enabled"/> is <c>true</c>.
    /// </summary>
    public ToolRetrievalHostConfig ToolRetrieval { get; set; } = new();

    /// <summary>
    /// WebLookup web search configuration.
    /// </summary>
    public WebSearchConfig WebSearch { get; set; } = new();

    /// <summary>
    /// DeepResearch configuration.
    /// </summary>
    public DeepResearchConfig DeepResearch { get; set; } = new();

    /// <summary>
    /// Chat-behavior configuration — caps that govern how
    /// <c>FunctionInvokingChatClient</c> orchestrates tool-call iteration. Exposed so
    /// consumers can tune per-model behavior (small 4K-window models often want a
    /// lower iteration cap; 16K+ models can take a higher one) without forking the
    /// host source.
    /// </summary>
    public ChatBehaviorConfig ChatBehavior { get; set; } = new();

    /// <summary>
    /// The <c>update</c> section: whether the interactive / <c>-p</c> command asks a release source for a newer version in
    /// the background on every run.
    /// </summary>
    public UpdateHostConfig Update { get; set; } = new();

    /// <summary>
    /// Advisor configuration — a stronger model the working model can consult through the <c>advisor</c> tool.
    /// Off until <see cref="AdvisorConfig.Model"/> is set.
    /// </summary>
    public AdvisorConfig Advisor { get; set; } = new();

    /// <summary>
    /// The model that writes a summary of the older messages when compaction drops them. Off until
    /// <see cref="HistorySummaryConfig.Model"/> is set: compaction then replaces them with an omission note.
    /// </summary>
    public HistorySummaryConfig HistorySummary { get; set; } = new();

    /// <summary>
    /// Agent Skills (<c>SKILL.md</c> bundles) the host's loops may use. Off until <see cref="SkillsHostConfig.Roots"/>
    /// names at least one directory.
    /// </summary>
    public SkillsHostConfig Skills { get; set; } = new();

    /// <summary>
    /// Ironbees named agents the working model may delegate to, one tool per agent. Off until
    /// <see cref="DelegationHostConfig.Agents"/> lists at least one agent.
    /// </summary>
    public DelegationHostConfig Delegation { get; set; } = new();

    /// <summary>
    /// How a tool call that needs a person's approval is waited on when a client answers it over the wire
    /// (<c>run --server</c>).
    /// </summary>
    public ApprovalHostConfig Approval { get; set; } = new();

    /// <summary>MCP servers' questions to the person (<c>mcp</c> section).</summary>
    public McpHostConfig Mcp { get; set; } = new();

    /// <summary>
    /// What the commands the model runs through the shell tool may see of the host's environment. By default the provider
    /// API keys the host reads (<see cref="ConfigurationManager.ProviderCredentialVariables"/>) are removed.
    /// </summary>
    public ShellHostConfig Shell { get; set; } = new();

    /// <summary>
    /// <see cref="Shell"/> as the tools get it: the variables the providers' <c>apiKeySource</c> reads are removed too. Use
    /// this, not <see cref="Shell"/>, for the shell tool of a loaded configuration.
    /// </summary>
    public ShellHostConfig ShellForTools() => new()
    {
        BackgroundCommands = Shell.BackgroundCommands,
        Environment = new()
        {
            Remove = [.. Shell.Environment.Remove, .. ProviderKeySource.EnvironmentVariables(this)],
            Passthrough = [.. Shell.Environment.Passthrough],
        },
    };
}

/// <summary>
/// The shell tool — the <c>shell</c> section of <c>config.yaml</c>.
/// </summary>
public class ShellHostConfig
{
    /// <summary>The environment of the commands the model runs.</summary>
    public ShellEnvironmentHostConfig Environment { get; set; } = new();

    /// <summary>
    /// Whether the model may leave a command running (<c>ExecuteCommand</c> with <c>background</c>, <c>ReadCommandOutput</c>,
    /// <c>StopCommand</c>). What still runs is stopped when the process ends. Default <c>true</c>.
    /// </summary>
    public bool BackgroundCommands { get; set; } = true;

    /// <summary>
    /// The shell tool options these settings stand for: the provider API keys the host reads, plus
    /// <see cref="ShellEnvironmentHostConfig.Remove"/>, minus <see cref="ShellEnvironmentHostConfig.Passthrough"/>.
    /// </summary>
    /// <param name="learnedLater">
    /// More variables to remove that the host learns after the tools are built (the ones its plugins' header sources read),
    /// asked for before each command. <see cref="ShellEnvironmentHostConfig.Passthrough"/> keeps these too.
    /// </param>
    public IronHive.Agent.Tools.ShellToolOptions ToToolOptions(Func<IEnumerable<string>>? learnedLater = null)
    {
        // Environment variable names compare the way the operating system compares them.
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var remove = new HashSet<string>(ConfigurationManager.ProviderCredentialVariables, comparer);
        remove.UnionWith(Environment.Remove.Where(name => !string.IsNullOrWhiteSpace(name)));
        remove.ExceptWith(Environment.Passthrough);
        var passthrough = new HashSet<string>(Environment.Passthrough, comparer);
        return new IronHive.Agent.Tools.ShellToolOptions
        {
            RemoveEnvironmentVariables = [.. remove],
            KeepEnvironmentVariables = [.. passthrough],
            MoreEnvironmentVariablesToRemove = learnedLater is null ? null : () => learnedLater().Where(name => !passthrough.Contains(name)),
        };
    }
}

/// <summary>
/// The <c>shell.environment</c> section: which of the host's environment variables the commands the model runs do not see.
/// </summary>
/// <remarks>
/// A command such as <c>env</c> prints its environment into the tool result, where it reaches the model, its transcript
/// and the logs. Removing a variable hides its value from the command; it does not confine the command, which can still
/// read any file the host can.
/// </remarks>
public class ShellEnvironmentHostConfig
{
    /// <summary>More variables to remove, beyond the provider API keys the host reads (a database password, a token).</summary>
    public List<string> Remove { get; set; } = [];

    /// <summary>
    /// Provider API keys the commands should still see — for a task that calls the same provider itself. A name listed
    /// here is kept even if <see cref="Remove"/> lists it too.
    /// </summary>
    public List<string> Passthrough { get; set; } = [];
}

/// <summary>
/// Waiting for an approval answered by the client (<c>hitl_request</c> -> <c>hitl_response</c>).
/// </summary>
public class ApprovalHostConfig
{
    /// <summary>
    /// How long a request waits for the client's answer before it is closed as a denial. Default 300 (five minutes);
    /// raise it when a person answers from another device or later.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// How long a request may hold its turn before the turn goes on without the call (<c>run --server</c>). Past it the
    /// call does not run, the model reads that it waits for approval, other messages are answered, and the request stays
    /// open until <see cref="TimeoutSeconds"/> (counted from when it was sent): its answer opens a turn that runs the call.
    /// Unset (the default) keeps the request in its turn. Set <see cref="TimeoutSeconds"/> to how long a person may take
    /// (hours) and this to how long a client should wait inline (seconds).
    /// </summary>
    public int? DeferAfterSeconds { get; set; }
}

/// <summary>
/// The <c>mcp</c> section of <c>config.yaml</c>.
/// </summary>
public class McpHostConfig
{
    /// <summary>What happens when an MCP server asks the person something and the person is slow.</summary>
    public McpElicitationHostConfig Elicitation { get; set; } = new();
}

/// <summary>
/// An MCP server's question to the person (<c>elicitation_request</c> -> <c>elicitation_response</c>) in <c>run --server</c>.
/// </summary>
public class McpElicitationHostConfig
{
    /// <summary>
    /// How long a tool call may hold its turn while the person answers a server's question. Past it the call does not finish,
    /// the model reads that it waits for the person's answer (<c>awaiting_input</c>), other messages are answered, and the
    /// question stays open until <see cref="ApprovalHostConfig.TimeoutSeconds"/> (counted from when it was sent): its answer
    /// sends the call again to the server and opens a turn that tells the model the outcome. Unset (the default) keeps the
    /// call in its turn, as before. Applies to a call that is the only one in flight on its server, in <c>run --server</c> only.
    /// A value at or above <see cref="ApprovalHostConfig.TimeoutSeconds"/> never releases (the wait ends at that limit first); a
    /// negative value is refused at start.
    /// </summary>
    public int? DeferAfterSeconds { get; set; }
}

/// <summary>
/// Delegation — the <c>delegation</c> section of <c>config.yaml</c>. Each listed agent (an Ironbees agent directory,
/// <c>agents/&lt;name&gt;/agent.yaml</c>) becomes a tool the working model can hand a task to. A delegated run calls its
/// tools through the session's own approval path (permission rules, planning mode, the human approval prompt) and
/// spends the session's budget.
/// </summary>
public class DelegationHostConfig
{
    /// <summary>
    /// Where the agent directories are. A relative path is taken from the session's working directory. Default
    /// <c>agents</c>.
    /// </summary>
    public string? AgentsDirectory { get; set; }

    /// <summary>The agents to offer. Empty (the default) turns delegation off.</summary>
    public List<DelegatedAgentHostConfig> Agents { get; set; } = [];

    /// <summary>How deep delegations may nest. 0 uses the library default (2).</summary>
    public int MaxDepth { get; set; }

    /// <summary>How many delegated runs may be in flight at once across all agents. 0 uses the library default (3).</summary>
    public int MaxConcurrent { get; set; }
}

/// <summary>One agent offered for delegation.</summary>
public class DelegatedAgentHostConfig
{
    /// <summary>The agent's name — its directory under <see cref="DelegationHostConfig.AgentsDirectory"/>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Provider of the model (e.g. <c>gpustack</c>). Unset uses the default provider.</summary>
    public string? Provider { get; set; }

    /// <summary>The model the agent runs on. Unset uses the model in its <c>agent.yaml</c>, else the session's model.</summary>
    public string? Model { get; set; }

    /// <summary>What the tool tells the working model about the agent. Unset uses the agent's own description.</summary>
    public string? Description { get; set; }

    /// <summary>How many tool turns one delegated run may take. Unset uses the agent runtime's default.</summary>
    public int? MaxToolTurns { get; set; }
}

/// <summary>
/// The advisor: a stronger model the working model consults through a no-argument <c>advisor</c> tool, which sends
/// it the conversation so far and returns its review. Set <see cref="Model"/> to turn it on.
/// </summary>
public class AdvisorConfig
{
    /// <summary>Provider of the advisor model (e.g. <c>anthropic</c>). Unset uses the default provider.</summary>
    public string? Provider { get; set; }

    /// <summary>The advisor model. The tool is offered only when this is set.</summary>
    public string? Model { get; set; }

    /// <summary>How many times one session may consult the advisor. Default 5.</summary>
    public int MaxCalls { get; set; } = 5;
}

/// <summary>
/// The history summarizer: when compaction drops older messages, this model writes a summary of them (tool calls and
/// results included) that stays in the conversation. Set <see cref="Model"/> to turn it on; unset (the default) keeps
/// the deterministic compaction, which replaces them with an omission note and costs no model call.
/// </summary>
public class HistorySummaryConfig
{
    /// <summary>Provider of the summary model (e.g. <c>gpustack</c>). Unset uses the default provider.</summary>
    public string? Provider { get; set; }

    /// <summary>The summary model. Compaction calls it only when this is set — one call per compaction.</summary>
    public string? Model { get; set; }
}

/// <summary>
/// Agent Skills for the host's loops — the <c>skills</c> section of <c>config.yaml</c>. Maps onto
/// <see cref="IronHive.Agent.Skills.SkillsConfig"/>; the loop gets the skills' metadata in its system
/// instructions and a <c>load_skill</c> tool for the bodies. Nothing is loaded while <see cref="Roots"/> is empty.
/// </summary>
public class SkillsHostConfig
{
    /// <summary>Directories whose subdirectories are skills, in precedence order (the first root wins a name collision).</summary>
    public List<string> Roots { get; set; } = [];

    /// <summary>Names to use, in the order the model sees them; unset means every valid skill.</summary>
    public List<string>? Enabled { get; set; }

    /// <summary>Names never used.</summary>
    public List<string> Exclude { get; set; } = [];

    /// <summary>The most characters the skills section of the system instructions may take. Default 12 000.</summary>
    public int MaxMetadataCharacters { get; set; } = 12_000;

    /// <summary>
    /// Load a skill whose frontmatter has keys the specification does not define, reporting them as a warning,
    /// instead of rejecting it. Off by default — the specification's validator rejects such skills — but bundles
    /// written for another client often carry its keys, and this is how they are accepted.
    /// </summary>
    public bool AcceptUnknownFields { get; set; }

    /// <summary>
    /// The agent-layer configuration this section describes. A root starting with <c>~</c> is under the user's home
    /// directory; other relative roots resolve against <paramref name="baseDirectory"/>.
    /// </summary>
    /// <param name="baseDirectory">The directory a relative root resolves against.</param>
    /// <param name="allowRelativeRoots">
    /// <c>false</c> drops a root that is neither under the home directory (<c>~</c>) nor absolute, so no folder is resolved
    /// against <paramref name="baseDirectory"/>.
    /// </param>
    public IronHive.Agent.Skills.SkillsConfig ToSkillsConfig(string baseDirectory, bool allowRelativeRoots = true) => new()
    {
        Roots = Roots.Select(ExpandHome)
            .Where(r => allowRelativeRoots || Path.IsPathRooted(r))
            .Select(r => Path.GetFullPath(r, baseDirectory)).ToList(),
        Enabled = Enabled,
        Exclude = Exclude,
        MaxMetadataCharacters = MaxMetadataCharacters,
        UnknownFields = AcceptUnknownFields
            ? IronHive.Agent.Skills.UnknownFieldPolicy.Accept
            : IronHive.Agent.Skills.UnknownFieldPolicy.Reject
    };

    // «~» and «~/…» (either separator) name the home directory, as the README examples write them. Path.GetFullPath does
    // not expand it: «~/.ironhive/skills» became a directory literally named «~» under the working directory.
    internal static string ExpandHome(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path == "~")
        {
            return home;
        }

        return path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)
            ? Path.Combine(home, path[2..])
            : path;
    }
}

/// <summary>
/// GpuStack/OpenAI-compatible API configuration.
/// </summary>
public class GpuStackConfig
{
    /// <summary>
    /// API endpoint URL.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// API key for authentication.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>
    /// Model name for chat/completion.
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// Whether an image a tool returns (an MCP tool drawing a chart, a screenshot) is sent to the model in a user message
    /// after the tool results. This endpoint speaks Chat Completions, whose tool messages hold text only; without this the
    /// image is replaced by a note. Turn it on for a vision model. Unset = off.
    /// </summary>
    public bool? CarryToolImages { get; set; }

    /// <summary>
    /// Where a turn's own instructions go (<c>systemAppend</c> · <c>separateSystemMessage</c> · <c>leadingUserTurn</c>).
    /// Every placement keeps the agent's prompt cacheable when only the instructions change. On a chat template that
    /// renders tools inside the system turn, <c>leadingUserTurn</c> (every template) or <c>separateSystemMessage</c>
    /// (Qwen 2.5/3, Llama 3.x — not Gemma 3, the DeepSeek-R1 distills or gpt-oss, which reject or drop a second system
    /// message) keeps the tool definitions cached too. Unset = <c>systemAppend</c>.
    /// </summary>
    public InstructionsPlacement? InstructionsPlacement { get; set; }


    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether GpuStack is configured.
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrEmpty(Endpoint) &&
        ProviderKeySource.HasKey(ApiKey, ApiKeySource) &&
        !string.IsNullOrEmpty(Model);
}

/// <summary>
/// Caps that govern <c>FunctionInvokingChatClient</c>'s tool-call orchestration loop.
/// Exposed so the values can be tuned per model without forking.
/// </summary>
/// <remarks>
/// <para>
/// <b>MaximumIterationsPerRequest</b> is the most consequential knob for small
/// quantized models on tight 4K context windows. Lower it (e.g. 5) when a model
/// struggles to self-correct empty-args calls within the default 10 iterations and
/// the retry-storm is overflowing the context window before <c>TokenBudgetChatClient</c>
/// can rescue. Raise it (e.g. 15-20) on 16K+ models where the model legitimately
/// needs more rounds for multi-step task completion.
/// </para>
/// <para>
/// <b>MaximumConsecutiveErrorsPerRequest</b> caps how many back-to-back tool errors are
/// tolerated before the framework aborts. With <see cref="Tools.ResilientArgumentsMiddleware"/>
/// (or <see cref="Tools.ResilientFunctionInvoker"/>) installed this is rarely hit (argument errors
/// are answered with a refusal the model can act on), but it remains a backstop. In the CLI, the tool invocation
/// pipeline also ends the turn when the same tool fails with the same error three times in a row;
/// raising this cap does not raise that limit.
/// </para>
/// </remarks>
public class ChatBehaviorConfig
{
    /// <summary>
    /// Maximum tool-call iteration rounds the M.E.AI <c>FunctionInvokingChatClient</c>
    /// will run inside a single request. Default: 10. Lower values (5-7) help small/quantized
    /// models on 4K context windows; higher values (15-20) suit large-context models that
    /// need more rounds for multi-step tasks.
    /// </summary>
    public int MaximumIterationsPerRequest { get; set; } = 10;

    /// <summary>
    /// Maximum consecutive tool errors before the framework gives up. Default: 3.
    /// With <see cref="Tools.ResilientArgumentsMiddleware"/> in the tool invocation pipeline (or
    /// <see cref="Tools.ResilientFunctionInvoker"/> as the invoker) this is rarely hit.
    /// </summary>
    public int MaximumConsecutiveErrorsPerRequest { get; set; } = 3;

    /// <summary>
    /// Output tokens allowed per model call. Default: 4096. A reasoning model spends part of it on its thinking, so a
    /// turn that ends at <c>output_limit</c> with little or no answer needs a larger value (e.g. 16384) — within what the
    /// server allows.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>
    /// Sampling temperature sent on every model call. Null (the default) sends nothing, so the model uses its own
    /// default — the only value some models accept (a server answers HTTP 400 to any other). A server turn's
    /// <c>options.temperature</c> replaces it for that turn.
    /// </summary>
    public float? Temperature { get; set; }

    /// <summary>
    /// How much the model reasons on every call: <c>none</c>, <c>low</c>, <c>medium</c>, <c>high</c> or
    /// <c>extra_high</c> (<see cref="ReasoningEffortName"/>). Null (the default) sends nothing, so a reasoning model
    /// uses its own default — which can be tens of thousands of thinking tokens on one call. <c>none</c> turns thinking
    /// off; the other levels are requests a server may hold loosely. A server turn's <c>reasoning_effort</c> replaces it
    /// for that turn.
    /// </summary>
    public string? ReasoningEffort { get; set; }

    /// <summary>
    /// How much the model reasons on the one call after it was refused for repeating itself, when <see cref="ReasoningEffort"/>
    /// is a lower level: the same values, <c>none</c> not among the useful ones. For a model run with reasoning off or low,
    /// which otherwise tends to make the refused call again until the turn ends as stuck. The provider has to accept a changed
    /// level within a tool loop. Null (the default): the level never changes.
    /// </summary>
    public string? ReasoningWhenRepeating { get; set; }

    /// <summary>
    /// Longest one tool call may run, in seconds. Past it the call is stopped and the model reads that the tool ran out
    /// of time (so it can ask for less), and the same slow call repeated three times ends the turn. Only the tool's own
    /// run is timed — an approval prompt in front of it is not. Null (the default): no limit. Must be positive when set.
    /// </summary>
    public int? ToolCallTimeoutSeconds { get; set; }

    /// <summary>
    /// How long, in seconds and in all, one model call waits for a provider that answers that it is busy (HTTP 429, 503, 529)
    /// before the turn ends with that failure. Each wait is what the provider asks for (<c>Retry-After</c>), or else 1, 2, 4, …
    /// seconds; a provider that asks for more than is left ends the turn at once. Default: 30. An unattended run against a server
    /// that answers one request at a time may want minutes. 0: no wait.
    /// </summary>
    public int BusyWaitSeconds { get; set; } = 30;

    /// <summary>
    /// Whether the loop offers <c>retrieve_tool_result</c> (IronHive.Agent <c>CompactedResultTool</c>): the context manager
    /// then keeps the original of every tool result it masks or shortens, and the placeholder tells the model to read it
    /// back by id instead of repeating the call — which a tool with side effects cannot. Default <c>false</c>: no tool,
    /// nothing kept, placeholders ask for the same call again.
    /// </summary>
    public bool RetrieveToolResults { get; set; }

    /// <summary>
    /// Whether the loop offers <c>propose_for_approval</c> (IronHive.Agent <c>ApprovalProposalTool</c>): the model can tell the
    /// person approving a call what it weighed - up to 5 options, the one it recommends, or one question - in the same step as
    /// the call. A client of <c>run --server</c> then receives it as <c>model_proposal</c> on the <c>hitl_request</c>, a field of
    /// its own that is the model's claim, not something the host verified. Information only: it changes no verdict and
    /// approves nothing. Default <c>false</c>: no tool, and a <c>hitl_request</c> never carries <c>model_proposal</c>.
    /// </summary>
    public bool ApprovalProposals { get; set; }

    /// <summary>
    /// Whether the terminal prompts show the option the model recommends in a proposal (<see cref="ApprovalProposals"/>).
    /// Default <c>false</c>: the options and the model's reasons are listed in the order the model gave them, with no
    /// recommendation line, so the person decides from the call itself before reading what the model prefers - a model's
    /// stated preference placed in front of the question tends to be followed rather than weighed. Turn it on to see the
    /// recommendation. Only the terminal's display changes; <c>run --server</c> always carries <c>recommended_option_id</c> on
    /// the wire and the client decides how to show it.
    /// </summary>
    public bool ShowProposalRecommendation { get; set; }

    /// <summary>
    /// Whether a client of <c>run --server</c> can show a form: when true the host advertises MCP form-mode elicitation next to
    /// URL mode, and a server that needs a few non-sensitive values (a choice of account, a missing argument) sends the client an
    /// <c>elicitation_request</c> with <c>mode: "form"</c> and a <c>requested_schema</c>; the client answers with an
    /// <c>elicitation_response</c> whose <c>content</c> the host checks against that schema before the server hears it (a wrong
    /// answer comes back as an <c>error</c> coded <c>invalid_elicitation_content</c> and the question stays open). Default
    /// <c>false</c>: form mode is not advertised, a form request is answered <c>decline</c>, and no event carries a schema. The
    /// terminal does not show forms - only a client on the wire answers them. A form is never a place for secrets: servers ask
    /// for those in URL mode.
    /// </summary>
    public bool ElicitationForms { get; set; }

    /// <summary>
    /// Whether the loop offers <c>ask_user</c> (IronHive.Agent <c>AskUserTool</c>): the model can ask the person a short question
    /// with a few choices - and, when it allows, an answer of their own - and carry on with the answer in the same turn. A client of
    /// <c>run --server</c> receives it as an <c>elicitation_request</c> with <c>mode: "form"</c> and <c>plugin: "model"</c> (the
    /// model asking, not an MCP server), the same card as a server's form question. Turning it on also turns on form mode
    /// (<see cref="ElicitationForms"/>), since the client that shows this card shows the other. With no client attached - a
    /// scheduled or background run, or a terminal session - the tool refuses and the model decides itself. Default <c>false</c>:
    /// no tool.
    /// </summary>
    public bool AskUser { get; set; }
}

/// <summary>
/// LMSupply local inference configuration.
/// </summary>
public class LMSupplyConfig
{
    /// <summary>
    /// Whether LMSupply fallback is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Generator model identifier: a GGUF alias LMSupply registers (<c>"gguf:auto"</c> picks by
    /// hardware; <c>"gguf:basic"</c>, <c>"gguf:phi-4-mini"</c>, ...), <c>"auto"</c>, or a
    /// HuggingFace model ID. Default <c>"gguf:auto"</c> — the previous <c>"gguf:default"</c> is not an
    /// alias LMSupply knows, so a fresh install failed at its first local inference.
    /// </summary>
    public string GeneratorModel { get; set; } = "gguf:auto";

    /// <summary>
    /// Maximum context length for local models.
    /// Lower values use less memory. Set to 0 or null for auto-detection based on available RAM.
    /// Recommended: 16384 (4GB RAM), 32768 (8GB), 65536 (16GB), 131072 (32GB+).
    /// Default: null (auto-detect).
    /// </summary>
    public int? MaxContextLength { get; set; }
}

/// <summary>
/// OpenAI API configuration.
/// </summary>
public class OpenAIConfig
{
    /// <summary>
    /// API key for authentication.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>
    /// Model name (e.g., "gpt-4o", "gpt-4o-mini").
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// Optional custom endpoint URL (for OpenAI-compatible APIs).
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether OpenAI is configured.
    /// </summary>
    public bool IsConfigured =>
        ProviderKeySource.HasKey(ApiKey, ApiKeySource) &&
        !string.IsNullOrEmpty(Model);
}

/// <summary>
/// Anthropic API configuration.
/// </summary>
public class AnthropicConfig
{
    /// <summary>
    /// API key for authentication.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>
    /// Model name (e.g., "claude-sonnet-4-20250514", "claude-3-5-haiku-20241022").
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether Anthropic is configured.
    /// </summary>
    public bool IsConfigured =>
        ProviderKeySource.HasKey(ApiKey, ApiKeySource) &&
        !string.IsNullOrEmpty(Model);
}

/// <summary>
/// Google AI (Gemini) configuration.
/// </summary>
public class GoogleAIConfig
{
    /// <summary>
    /// API key for authentication.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>
    /// Model name (e.g., "gemini-2.0-flash", "gemini-1.5-pro").
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether Google AI is configured.
    /// </summary>
    public bool IsConfigured =>
        ProviderKeySource.HasKey(ApiKey, ApiKeySource) &&
        !string.IsNullOrEmpty(Model);
}

/// <summary>
/// Xai (Grok) API configuration.
/// Uses OpenAI-compatible API.
/// </summary>
public class XaiConfig
{
    /// <summary>
    /// API endpoint URL.
    /// Default: "https://api.x.ai/v1"
    /// </summary>
    public string Endpoint { get; set; } = "https://api.x.ai/v1";

    /// <summary>
    /// API key for authentication.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>
    /// Model name (e.g., "grok-3", "grok-3-mini").
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether Xai is configured.
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrEmpty(Endpoint) &&
        ProviderKeySource.HasKey(ApiKey, ApiKeySource) &&
        !string.IsNullOrEmpty(Model);
}

/// <summary>
/// Ollama local inference configuration.
/// </summary>
public class OllamaConfig
{
    /// <summary>
    /// Ollama API endpoint URL.
    /// Default: "http://localhost:11434"
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:11434";

    /// <summary>
    /// Default model name (e.g., "llama3.2", "qwen2.5").
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// Whether Ollama provider is enabled.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Whether an image a tool returns (an MCP tool drawing a chart, a screenshot) is sent to the model in a user message
    /// after the tool results. This endpoint speaks Chat Completions, whose tool messages hold text only; without this the
    /// image is replaced by a note. Turn it on for a vision model. Unset = off.
    /// </summary>
    public bool? CarryToolImages { get; set; }

    /// <summary>
    /// Where a turn's own instructions go (<c>systemAppend</c> · <c>separateSystemMessage</c> · <c>leadingUserTurn</c>).
    /// Every placement keeps the agent's prompt cacheable when only the instructions change. On a chat template that
    /// renders tools inside the system turn, <c>leadingUserTurn</c> (every template) or <c>separateSystemMessage</c>
    /// (Qwen 2.5/3, Llama 3.x — not Gemma 3, the DeepSeek-R1 distills or gpt-oss, which reject or drop a second system
    /// message) keeps the tool definitions cached too. Unset = <c>systemAppend</c>.
    /// </summary>
    public InstructionsPlacement? InstructionsPlacement { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether Ollama is configured and enabled.
    /// </summary>
    public bool IsConfigured => Enabled && !string.IsNullOrEmpty(Endpoint);
}

/// <summary>
/// LMStudio local inference configuration.
/// </summary>
public class LMStudioConfig
{
    /// <summary>
    /// LMStudio API endpoint URL (OpenAI-compatible).
    /// Default: "http://localhost:1234/v1"
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:1234/v1";

    /// <summary>
    /// Default model name (loaded in LMStudio).
    /// </summary>
    public string? Model { get; set; }

    /// <summary>
    /// Whether LMStudio provider is enabled.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Whether an image a tool returns (an MCP tool drawing a chart, a screenshot) is sent to the model in a user message
    /// after the tool results. This endpoint speaks Chat Completions, whose tool messages hold text only; without this the
    /// image is replaced by a note. Turn it on for a vision model. Unset = off.
    /// </summary>
    public bool? CarryToolImages { get; set; }

    /// <summary>
    /// Where a turn's own instructions go (<c>systemAppend</c> · <c>separateSystemMessage</c> · <c>leadingUserTurn</c>).
    /// Every placement keeps the agent's prompt cacheable when only the instructions change. On a chat template that
    /// renders tools inside the system turn, <c>leadingUserTurn</c> (every template) or <c>separateSystemMessage</c>
    /// (Qwen 2.5/3, Llama 3.x — not Gemma 3, the DeepSeek-R1 distills or gpt-oss, which reject or drop a second system
    /// message) keeps the tool definitions cached too. Unset = <c>systemAppend</c>.
    /// </summary>
    public InstructionsPlacement? InstructionsPlacement { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit. Unlike a whole-request deadline it
    /// tells a slow stream (a long answer still flowing) from a dead one, so for a local server on slow hardware set it
    /// above the prompt-evaluation time before the first token.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets whether LMStudio is configured and enabled.
    /// </summary>
    public bool IsConfigured => Enabled && !string.IsNullOrEmpty(Endpoint);
}

/// <summary>
/// A server that speaks the OpenAI Chat Completions API (<c>POST {endpoint}/chat/completions</c>), named for the wire API
/// rather than a product: an organization's model gateway, vLLM, llama-server, a cloud provider's compatible endpoint.
/// </summary>
public class OpenAICompatibleHostConfig
{
    /// <summary>
    /// Base URL including the API version path, e.g. <c>http://gateway:8000/v1</c>; requests go to
    /// <c>{endpoint}/chat/completions</c>.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Optional. Sent as <c>Authorization: Bearer</c> when set. Leave it unset for a server that needs no key, or when a
    /// proxy in front of the server adds the credential.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both; with a source the provider's key environment
    /// variable does not set <see cref="ApiKey"/>. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>Model name the server serves.</summary>
    public string? Model { get; set; }

    /// <summary>
    /// Whether an image a tool returns (an MCP tool drawing a chart, a screenshot) is sent to the model in a user message
    /// after the tool results. Chat Completions tool messages hold text only; without this the image is replaced by a
    /// note. Turn it on for a vision model. Unset = off.
    /// </summary>
    public bool? CarryToolImages { get; set; }

    /// <summary>
    /// Where a turn's own instructions go (<c>systemAppend</c> · <c>separateSystemMessage</c> · <c>leadingUserTurn</c>).
    /// Every placement keeps the agent's prompt cacheable when only the instructions change. On a chat template that
    /// renders tools inside the system turn, <c>leadingUserTurn</c> (every template) or <c>separateSystemMessage</c>
    /// (Qwen 2.5/3, Llama 3.x — not Gemma 3, the DeepSeek-R1 distills or gpt-oss, which reject or drop a second system
    /// message) keeps the tool definitions cached too. Unset = <c>systemAppend</c>.
    /// </summary>
    public InstructionsPlacement? InstructionsPlacement { get; set; }

    /// <summary>
    /// How long a streaming response may stay silent — before its first event and between events — before the request
    /// ends with a «stream idle timeout». Seconds; must be positive. Unset = no limit.
    /// </summary>
    public int? StreamIdleTimeoutSeconds { get; set; }

    /// <summary>Gets whether the endpoint and model are set (the key is optional).</summary>
    public bool IsConfigured => !string.IsNullOrEmpty(Endpoint) && !string.IsNullOrEmpty(Model);
}

/// <summary>
/// WebLookup web search configuration.
/// </summary>
public class WebSearchConfig
{
    /// <summary>
    /// Whether web search tools are enabled.
    /// Default: true (uses DuckDuckGo which requires no API key).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Default maximum search results.
    /// </summary>
    public int DefaultMaxResults { get; set; } = 10;

    /// <summary>
    /// Maximum sitemap entries to return.
    /// </summary>
    public int MaxSitemapEntries { get; set; } = 50;

    /// <summary>
    /// Whether site exploration opens public internet addresses only (default <c>true</c>). The model names the site, so a
    /// loopback, private or link-local (cloud metadata) address is refused, also when a name resolves to one or a site
    /// redirects to one. While it is on, no proxy is used for these requests; behind a proxy, or to explore an intranet
    /// site, set it to <c>false</c>.
    /// </summary>
    public bool PublicAddressesOnly { get; set; } = true;

    /// <summary>
    /// DuckDuckGo region (e.g., "wt-wt" for worldwide, "kr-kr" for Korea).
    /// </summary>
    public string? DuckDuckGoRegion { get; set; }

    /// <summary>
    /// Tavily API key (optional, enables Tavily search).
    /// </summary>
    public string? TavilyApiKey { get; set; }

    /// <summary>
    /// SearchApi API key (optional, enables SearchApi search).
    /// </summary>
    public string? SearchApiKey { get; set; }

    /// <summary>
    /// SearchApi engine (default: "google").
    /// </summary>
    public string SearchApiEngine { get; set; } = "google";
}

/// <summary>
/// DeepResearch autonomous research configuration.
/// </summary>
public class DeepResearchConfig
{
    /// <summary>
    /// Whether DeepResearch tools are enabled.
    /// Requires a Tavily API key for search functionality.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Tavily API key for DeepResearch search. Falls back to WebSearch.TavilyApiKey if not set.
    /// </summary>
    public string? TavilyApiKey { get; set; }

    /// <summary>
    /// Whether research reads pages on public internet addresses only (default <c>true</c>); see
    /// <c>DeepResearchOptions.PublicAddressesOnly</c>. Behind a proxy, or to research an intranet, set it to <c>false</c>.
    /// </summary>
    public bool PublicAddressesOnly { get; set; } = true;

    /// <summary>
    /// Maximum research iterations per query.
    /// </summary>
    public int MaxIterations { get; set; } = 5;

    /// <summary>
    /// Provider name for the research LLM (e.g., "openai", "anthropic").
    /// If not set, uses the default provider.
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>
    /// Model name for the research LLM.
    /// If not set, uses the provider's default model.
    /// </summary>
    public string? Model { get; set; }
}

/// <summary>
/// The <c>toolRetrieval</c> section: whether CLI / server loops send the model a selection of the registered tools, and how
/// that selection is made. The fields map onto <c>IronHive.Agent.Context.ToolRetrievalOptions</c>.
/// </summary>
public sealed class ToolRetrievalHostConfig
{
    /// <summary><c>true</c> turns tool retrieval on; unset (the default) or <c>false</c> sends every tool.</summary>
    public bool? Enabled { get; set; }

    /// <summary>The most tools a request carries, pinned tools aside (0 = the library default, 10).</summary>
    public int MaxTools { get; set; }

    /// <summary>The least relevance (0–1) a scored tool needs (unset = the library default, 0.3).</summary>
    public float? MinRelevanceScore { get; set; }

    /// <summary>Scored slots kept even when <see cref="AlwaysInclude"/> fills <see cref="MaxTools"/> (0 = none guaranteed).</summary>
    public int MinScoredSlots { get; set; }

    /// <summary>Tool names sent with every request whatever their score.</summary>
    public List<string> AlwaysInclude { get; set; } = [];

    /// <summary>
    /// When above 0, the tools a conversation already sent are sent again unchanged while they serve the request; the
    /// set changes only for a pin, an exact name or alias, or the request's best-scored tool, and starts over when it
    /// would exceed this many. Keeps a prefix-cached server's prompt cache; 0 (the default) selects every request on
    /// its own.
    /// </summary>
    public int StickyToolLimit { get; set; }

    /// <summary>
    /// With <see cref="StickyToolLimit"/> on, the score (0–1) a scored tool the carried set lacks must reach before it may
    /// change the set; below it the set is held and the tool is withheld (unset = the library default, 0.7). Pins, exact
    /// names and aliases change the set whatever this is.
    /// </summary>
    public float? StickyChangeScore { get; set; }

    /// <summary>
    /// The <c>search</c> subsection: lets the model ask the registered tools that retrieval left out of a request for the ones it
    /// needs, inside the turn (<c>IronHive.Agent.Context.ToolSearchOptions</c>). Needs <see cref="Enabled"/>; off unless
    /// <see cref="ToolSearchHostConfig.Enabled"/> is <c>true</c>.
    /// </summary>
    public ToolSearchHostConfig Search { get; set; } = new();
}

/// <summary>
/// The <c>toolRetrieval.search</c> subsection: a request that left registered tools out also offers the read-only
/// <c>search_tools</c> tool, so a model that cannot find what it needs among the tools it was sent can ask for it instead of
/// concluding that the capability does not exist. The tools a search returns are called through the same approval gate and
/// permission rules as any tool; a tool that a permission rule denies by name is never offered - not in the first selection, not
/// through a search (a search names it as not permitted here, with the reason). Only reached when
/// <see cref="ToolRetrievalHostConfig.Enabled"/> is <c>true</c>. The relevance floor is on the retriever's scale: the CLI's
/// keyword retriever suits the default; a negative count or a floor outside 0-1 is a configuration error.
/// </summary>
public sealed class ToolSearchHostConfig
{
    /// <summary><c>true</c> turns tool search on; unset (the default) or <c>false</c> leaves requests exactly as retrieval selected them.</summary>
    public bool? Enabled { get; set; }

    /// <summary>The most tools one search returns (0 = the library default, 5).</summary>
    public int MaxResults { get; set; }

    /// <summary>The least relevance (0-1) a tool needs to be returned by a search (unset = the library default, 0.001: any tool the search matched at all).</summary>
    public float? MinRelevanceScore { get; set; }

    /// <summary>The most tools searches may add to one turn in total (0 = the library default, 20).</summary>
    public int MaxToolsPerTurn { get; set; }
}

/// <summary>
/// The <c>update</c> section: the background check for a newer release.
/// </summary>
/// <remarks>
/// The check is one request per run of the default command (the interactive session and <c>-p</c>) to the release source of
/// the installation - GitHub releases, or nuget.org for a dotnet tool install - and carries no conversation content. It is
/// skipped when <c>ironhive --update</c> or <c>ironhive update</c> asks for the check itself. <c>run</c> and
/// <c>run --server</c> do not make it.
/// </remarks>
public sealed class UpdateHostConfig
{
    /// <summary>
    /// <c>false</c> turns the background check off, so the default command contacts no release source (the environment
    /// variable <c>IRONHIVE_UPDATE_CHECK=false</c> does the same and wins over the file). Default <c>true</c>.
    /// </summary>
    public bool Check { get; set; } = true;
}

/// <summary>
/// The <c>agentsMd</c> section: whether CLI / server loops read the AGENTS.md files that apply to their working directory
/// (<c>IronHive.Agent.Context.AgentsMdInstructions</c>) and how much of them.
/// </summary>
public sealed class AgentsMdHostConfig
{
    /// <summary><c>false</c> turns AGENTS.md loading off; unset (the default) or <c>true</c> keeps it on.</summary>
    public bool? Enabled { get; set; }

    /// <summary>The most characters of AGENTS.md text to add (0 = the library default, 32,000).</summary>
    public int MaxCharacters { get; set; }
}
