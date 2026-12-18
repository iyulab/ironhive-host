using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Loop;
using IronHive.Agent.Mcp;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using IronHive.Host.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Run command - executes a single prompt and exits.
/// </summary>
public class RunCommand : AsyncCommand<RunCommand.Settings>
{
    private readonly IHostAgentLoopFactory _factory;
    private readonly IMcpPluginManager? _pluginManager;
    private readonly HitlBridge? _hitlBridge;
    private readonly IronHiveConfig? _config;
    private readonly ISessionManager? _sessionManager;
    private readonly IErrorRecoveryService? _errorRecovery;
    private readonly IronHive.Agent.Mode.IToolCallPolicy? _toolCallPolicy;
    private readonly WorkspaceConfigPolicy _workspace;

    public RunCommand(
        IHostAgentLoopFactory factory,
        IMcpPluginManager? pluginManager = null,
        HitlBridge? hitlBridge = null,
        IronHiveConfig? config = null,
        ISessionManager? sessionManager = null,
        IErrorRecoveryService? errorRecovery = null,
        IronHive.Agent.Mode.IToolCallPolicy? toolCallPolicy = null,
        WorkspaceConfigPolicy? workspace = null)
    {
        _workspace = workspace ?? WorkspaceConfigPolicy.ReadWorkingFolder;
        _toolCallPolicy = toolCallPolicy;
        _factory = factory;
        _pluginManager = pluginManager;
        _hitlBridge = hitlBridge;
        _config = config;
        _sessionManager = sessionManager;
        _errorRecovery = errorRecovery;
    }

    public class Settings : CommandSettings
    {
        [CommandArgument(0, "[PROMPT]")]
        [Description("The prompt to execute")]
        public string? PromptArg { get; init; }

        [CommandOption("-p|--prompt <PROMPT>")]
        [Description("The prompt to execute (alternative to argument)")]
        public string? PromptOption { get; init; }

        [CommandOption("-m|--model <MODEL>")]
        [Description("Model to use")]
        public string? Model { get; init; }

        [CommandOption("--provider <PROVIDER>")]
        [Description("Provider (gpustack, openaiCompatible, openai, anthropic, google, xai, ollama, lmstudio, lmsupply)")]
        public string? Provider { get; init; }

        [CommandOption("--json")]
        [Description("Output the result as JSON: content, stop_reason, duration_ms, tool call counts, usage")]
        public bool Json { get; init; }

        // Read before the container is built (Program.cs), because the configuration is assembled then; declared here so the
        // parser accepts it and `run --help` lists it. IRONHIVE_NO_WORKSPACE_CONFIG=1 does the same for every command.
        [CommandOption("--no-workspace-config")]
        [Description("Do not read the working folder as configuration: .env, .ironhive/config.yaml, permissions and plugin files, and a plugins.* file at its root are skipped; relative skills.roots and delegation.agentsDirectory are refused (env: IRONHIVE_NO_WORKSPACE_CONFIG=1)")]
        public bool NoWorkspaceConfig { get; init; }

        // Read before the container is built, like the switch above. The host's own plugin source: the one way to give the engine MCP
        // plugins when the working folder is not read as configuration. Read with or without the switch.
        [CommandOption("--plugins-file <PATH>")]
        [Description("MCP plugins file the host supplies (absolute path; .json, .yaml or .yml). It is then the only plugin source: the working folder's plugin files are not read, with or without --no-workspace-config (env: IRONHIVE_PLUGINS_FILE)")]
        public string? PluginsFile { get; init; }

        // Read before the container is built, like the two above. The host's own permission rules: with the switch on, the only
        // other place rules can come from is the global config.yaml.
        [CommandOption("--permissions-file <PATH>")]
        [Description("Permission file the host supplies (absolute path; .json, .yaml or .yml, the format of .ironhive/permissions.*). It is then the only source of permission rules: the working folder's permission file and the permissions section of config.yaml are not used, with or without --no-workspace-config (env: IRONHIVE_PERMISSIONS_FILE)")]
        public string? PermissionsFile { get; init; }

        [CommandOption("--max-iterations <N>")]
        [Description("Model-call rounds allowed in this turn (overrides chatBehavior.maximumIterationsPerRequest)")]
        public int? MaxIterations { get; init; }

        [CommandOption("--max-output-tokens <N>")]
        [Description("Output tokens per model call (overrides chatBehavior.maxOutputTokens)")]
        public int? MaxOutputTokens { get; init; }

        [CommandOption("--reasoning-effort <LEVEL>")]
        [Description("How much the model reasons per call: none, low, medium, high, extra_high (overrides chatBehavior.reasoningEffort)")]
        public string? ReasoningEffort { get; init; }

        [CommandOption("--tool-timeout <SECONDS>")]
        [Description("Longest one tool call may run before it is stopped (overrides chatBehavior.toolCallTimeoutSeconds)")]
        public int? ToolTimeoutSeconds { get; init; }

        [CommandOption("--timeout <SECONDS>")]
        [Description("Stop the run after this many seconds (stop_reason \"timeout\", exit code 2)")]
        public int? TimeoutSeconds { get; init; }

        [CommandOption("--show-tokens")]
        [Description("Show token usage statistics")]
        public bool ShowTokens { get; init; }

        [CommandOption("--show-thinking")]
        [Description("Show thinking/reasoning content from the model")]
        public bool ShowThinking { get; init; }

        [CommandOption("--server")]
        [Description("Run in server mode (JSON Lines stdin/stdout)")]
        public bool Server { get; init; }

        [CommandOption("--session-id <SESSION_ID>")]
        [Description("Session ID for server mode")]
        public string? SessionId { get; init; }

        [CommandOption("--auto-commit")]
        [Description("Automatically commit changes after successful execution")]
        public bool AutoCommit { get; init; }

        [CommandOption("--commit-message <MESSAGE>")]
        [Description("Custom commit message (default: auto-generated from prompt)")]
        public string? CommitMessage { get; init; }

        public string? GetPrompt() => PromptArg ?? PromptOption;

        public override ValidationResult Validate()
        {
            if (MaxIterations is <= 0)
            {
                return ValidationResult.Error("--max-iterations must be a positive number.");
            }

            if (MaxOutputTokens is <= 0)
            {
                return ValidationResult.Error("--max-output-tokens must be a positive number.");
            }

            if (ReasoningEffort is not null && !ReasoningEffortName.TryParse(ReasoningEffort, out _))
            {
                return ValidationResult.Error(
                    $"--reasoning-effort must be one of {string.Join(", ", ReasoningEffortName.Values)}.");
            }

            if (TimeoutSeconds is <= 0)
            {
                return ValidationResult.Error("--timeout must be a positive number of seconds.");
            }

            if (ToolTimeoutSeconds is <= 0)
            {
                return ValidationResult.Error("--tool-timeout must be a positive number of seconds.");
            }

            return ValidationResult.Success();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Ctrl+C cancels the run the way a caller's token does (a single run exits 130, a server stops and ends its turn)
        // instead of killing the process mid-write; a second Ctrl+C still ends the process — the interactive command's
        // convention.
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var presses = 0;
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            if (Interlocked.Increment(ref presses) > 1)
            {
                return;
            }

            e.Cancel = true;
            interrupt.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (!settings.Server && ServerStartFailure.UnconfiguredProviderMessage(settings.Provider, _config) is { } unconfigured)
            {
                throw new InvalidOperationException(unconfigured);
            }

            if (settings.Server)
            {
                return await RunServerModeAsync(settings, interrupt.Token);
            }

            return await RunOnceAsync(settings, Console.Out, interrupt.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// One prompt, one turn, then exit — the code a script reads (<see cref="RunOutcome"/>): 0 completed, 1 error,
    /// 2 stopped short (a step, output or time limit, or a guard), 3 content filter, 130 cancelled by the caller
    /// (<paramref name="cancellationToken"/>). Under <c>--json</c>
    /// <paramref name="stdout"/> carries only the result document.
    /// </summary>
    internal async Task<int> RunOnceAsync(Settings settings, TextWriter stdout, CancellationToken cancellationToken)
    {
        var prompt = settings.GetPrompt();

        if (string.IsNullOrWhiteSpace(prompt))
        {
            if (settings.Json)
            {
                await stdout.WriteLineAsync(RunOutcome.FailureJson(RunOutcome.ErrorReason, "A prompt is required.", 0));
                return RunOutcome.Error;
            }

            AnsiConsole.MarkupLine("[red]Error: Prompt is required.[/]");
            AnsiConsole.MarkupLine("[grey]Usage: ironhive run -p \"your prompt here\"[/]");
            return RunOutcome.Error;
        }

        // This process runs one turn, so the flag is the turn's setting: the chat client reads the cap when the loop is
        // created below.
        if (settings.MaxOutputTokens is { } maxOutputTokens && _config is not null)
        {
            _config.ChatBehavior.MaxOutputTokens = maxOutputTokens;
        }

        if (settings.ReasoningEffort is { } reasoningEffort && _config is not null)
        {
            _config.ChatBehavior.ReasoningEffort = reasoningEffort;
        }

        if (settings.MaxIterations is { } maxIterations && _config is not null)
        {
            _config.ChatBehavior.MaximumIterationsPerRequest = maxIterations;
        }

        if (settings.ToolTimeoutSeconds is { } toolTimeout && _config is not null)
        {
            _config.ChatBehavior.ToolCallTimeoutSeconds = toolTimeout;
        }

        // Capture initial Git state if auto-commit is enabled
        GitStatus? initialStatus = null;
        if (settings.AutoCommit && _workspace.SkipsWorkingFolder)
        {
            await Console.Error.WriteLineAsync(WorkspaceConfigPolicy.AutoCommitWarning);
        }

        if (settings.AutoCommit && GitHelper.IsGitRepository())
        {
            initialStatus = GitHelper.GetStatus();
        }

        using var timeout = settings.TimeoutSeconds is { } seconds ? new CancellationTokenSource(TimeSpan.FromSeconds(seconds)) : null;
        using var linked = timeout is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var clock = Stopwatch.StartNew();
        IAgentLoop? agentLoop = null;
        // The turn is streamed so a run cut short still reports what it did: without it a timeout left only «it did not
        // finish», and half a benchmark's runs could not be read.
        var progress = new RunProgress();

        try
        {
            // Inside the error boundary: a provider that cannot be created is reported like any other failure (JSON
            // under --json), not as unstructured text from the host.
            agentLoop = await _factory.CreateAsync(new AgentLoopFactoryOptions
            {
                Provider = settings.Provider,
                Model = settings.Model
            }, linked.Token);

            await foreach (var chunk in agentLoop.RunStreamingAsync(prompt, linked.Token))
            {
                progress.Add(chunk);
            }

            var response = progress.Completed
                ?? throw new InvalidOperationException("The turn ended without its final record.");
            var stopReason = response.StopReason ?? TurnStopReason.Completed;
            clock.Stop();

            if (settings.Json)
            {
                await stdout.WriteLineAsync(RunOutcome.Json(response, clock.ElapsedMilliseconds, settings.ShowThinking));
            }
            else
            {
                // Show thinking content if available and requested
                if (settings.ShowThinking && response.ThinkingContent?.Content is not null)
                {
                    await stdout.WriteLineAsync("=== Thinking ===");
                    await stdout.WriteLineAsync(response.ThinkingContent.Content);
                    if (response.ThinkingContent.TokenCount.HasValue)
                    {
                        await stdout.WriteLineAsync($"(Thinking tokens: {response.ThinkingContent.TokenCount.Value})");
                    }
                    await stdout.WriteLineAsync("================");
                    await stdout.WriteLineAsync();
                }

                await stdout.WriteLineAsync(response.Content);

                if (settings.ShowTokens && response.Usage is not null)
                {
                    await stdout.WriteLineAsync();
                    await stdout.WriteLineAsync($"Tokens: {response.Usage.InputTokens} in / {response.Usage.OutputTokens} out / {response.Usage.TotalTokens} total");
                }

                if (stopReason != TurnStopReason.Completed)
                {
                    await Console.Error.WriteLineAsync($"Stopped: {RunOutcome.ReasonOf(stopReason)}");
                }
            }

            // Handle auto-commit if enabled
            if (settings.AutoCommit && initialStatus is not null)
            {
                await HandleAutoCommitAsync(settings, prompt);
            }

            return RunOutcome.ExitCodeFor(stopReason);
        }
        catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            var message = $"The run did not finish within {settings.TimeoutSeconds} s.";
            if (settings.Json)
            {
                await stdout.WriteLineAsync(RunOutcome.CutShortJson(RunOutcome.Timeout, message, progress.SoFar(), clock.ElapsedMilliseconds, settings.ShowThinking));
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(message)}[/]");
            }

            return RunOutcome.Incomplete;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled: neither a failure of the run nor the timeout.
            const string message = "The run was cancelled.";
            if (settings.Json)
            {
                await stdout.WriteLineAsync(RunOutcome.CutShortJson(RunOutcome.CancelledReason, message, progress.SoFar(), clock.ElapsedMilliseconds, settings.ShowThinking));
            }
            else
            {
                AnsiConsole.MarkupLine($"[yellow]{message}[/]");
            }

            return RunOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            if (settings.Json)
            {
                await stdout.WriteLineAsync(RunOutcome.ErrorJson(ex, progress.SoFar(), clock.ElapsedMilliseconds, settings.ShowThinking));
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
            }

            return RunOutcome.Error;
        }
        finally
        {
            // Dispose agent loop if it implements IAsyncDisposable
            if (agentLoop is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    internal async Task<int> RunServerModeAsync(Settings settings, CancellationToken ct, TextWriter? startFailureStdout = null, TextWriter? startFailureStderr = null)
    {
        // Before the plugins connect (the loop factory below connects them: the plugin manager reads the handler's DeferAfter
        // then): with mcp.elicitation.deferAfterSeconds a tool call that holds its turn too long while the client answers a
        // server's question is released, and the bridge keeps the question open for its answer
        using var releasedCalls = ReleasedCallWiring.Observe(_hitlBridge, _pluginManager, _config?.Mcp.Elicitation.DeferAfterSeconds);

        // Before the loop is built: a server that is not ready at start fails inside that call, and the engine may run for days.
        if (_pluginManager is not null)
        {
            McpDiagnostics.Attach(_pluginManager, Console.Error);
        }

        // stdout is the protocol channel: a loop that cannot start is one `error` event (and the sentence on stderr), never prose
        CreatedAgentLoop created;
        try
        {
            if (ServerStartFailure.UnconfiguredProviderMessage(settings.Provider, _config) is { } unconfigured)
            {
                throw new InvalidOperationException(unconfigured);
            }

            created = await _factory.CreateWithPipelineAsync(new AgentLoopFactoryOptions
            {
                Provider = settings.Provider,
                Model = settings.Model
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await ServerStartFailure.ReportAsync(ex, startFailureStdout ?? Console.Out, startFailureStderr ?? Console.Error, CancellationToken.None);
            return RunOutcome.Error;
        }

        var agentLoop = created.Loop;
        // turn_end's cost: the same catalog lookup the loop's usage budget prices with
        var pricing = string.IsNullOrEmpty(created.ModelId) ? null : TokenMeter.ModelCatalog.FindModel(created.ModelId);

        McpHealthCheckService? healthCheck = null;
        try
        {
            // The session is the resume key: started again with the same --session-id, the server continues the
            // conversation it had (each turn, and each tool call as it completes, is written as it happens).
            SessionTurnRecorder? recorder = null;
            IReadOnlyList<ApprovalWaitEntry> pending = [];
            IReadOnlyList<AwaitingInputEntry> pendingInputs = [];
            var sessionId = settings.SessionId ?? Guid.NewGuid().ToString("N");
            if (_sessionManager is not null)
            {
                var session = await _sessionManager.OpenSessionAsync(
                    sessionId, Directory.GetCurrentDirectory(), settings.Model ?? "default", ct);
                var history = await _sessionManager.RestoreContextAsync(session, ct);
                var waits = _hitlBridge is not null ? await _sessionManager.GetPendingApprovalsAsync(session, ct) : [];
                var waitingInputs = _hitlBridge is not null ? await _sessionManager.GetPendingAwaitingInputsAsync(session, ct) : [];

                // A call nobody answered (the server stopped while a turn waited for the client's tools) is closed as failed so
                // the next request is valid; the calls of approval waits and of questions put to the person stay open - the resume
                // below finishes them.
                history = HistoryRepair.CloseUnansweredCalls(history, waits.Select(w => w.ToolUseId).Concat(waitingInputs.Select(w => w.ToolUseId)));
                if (history.Count > 0)
                {
                    await agentLoop.InitializeHistoryAsync(history, ct);
                }

                recorder = new SessionTurnRecorder(_sessionManager, session);
                if (_hitlBridge is not null)
                {
                    // Approval waits are written to the session, so a restart can offer them again and finish the turn
                    _hitlBridge.WaitLog = recorder;
                    _hitlBridge.AwaitingLog = recorder;
                    pending = waits;
                    pendingInputs = waitingInputs;
                }
            }

            await AgentServerRunner.WriteEventAsync(
                Console.Out,
                new SessionStartedEvent(sessionId), cancellationToken: ct);

            await using var executionLog = new ExecutionLogService();
            var logDir = Path.Combine(IronHiveHome.Resolve(), "logs");
            Directory.CreateDirectory(logDir);
            executionLog.Initialize(Path.Combine(logDir, $"{sessionId}.execlog.jsonl"));

            // Keep the plugins connected: check the ones that are, and try the ones that could not be (a server that was not
            // ready when the engine started has no connected plugin at all).
            if (McpHealthCheckService.IsNeeded(_pluginManager))
            {
                healthCheck = new McpHealthCheckService(_pluginManager!);
                await healthCheck.StartAsync(ct);
            }

            // A call released to wait for the person's answer is reported as awaiting_input, not as a finished tool
            Func<string?, bool>? awaitingInput = _hitlBridge is { } released ? released.IsAwaitingInput : null;

            // A turn: per-turn options become the loop's override for this turn only (a request without them runs on the
            // loop's configuration; an unknown tool name or an unusable declaration throws and reaches the client as an
            // ErrorEvent - never a silent drop), and tools the client declares make the turn able to end awaiting them.
            var hostToolTurns = new HostToolTurns(
                agentLoop, (chunks, token) => chunks.ToServerEvents(pricing, executionLog, awaitingInput, token), recorder);

            async IAsyncEnumerable<ServerEvent> ProcessMessage(
                UserMessageRequest msg,
                [EnumeratorCancellation] CancellationToken token)
            {
                await foreach (var evt in hostToolTurns.RunAsync(msg, token))
                {
                    yield return evt;
                }
            }

            async IAsyncEnumerable<ServerEvent> AfterClosingHostCalls(
                IAsyncEnumerable<ServerEvent> turn,
                [EnumeratorCancellation] CancellationToken token)
            {
                await foreach (var closed in hostToolTurns.CloseWaitingAsync(
                    "A deferred approval's turn ran on this conversation first, so this call was closed without an answer.", token))
                {
                    yield return closed;
                }

                await foreach (var evt in turn.WithCancellation(token))
                {
                    yield return evt;
                }
            }

            var logger = NullLogger<AgentServerRunner>.Instance;
            var runner = new AgentServerRunner(ProcessMessage, logger, hitlBridge: _hitlBridge)
            {
                // The client answers the calls of a turn that ended awaiting its tools; a cancel closes them
                HostToolResultTurn = (request, token) => hostToolTurns.ContinueAsync(request, token),
                HostToolCancelTurn = token => hostToolTurns.CancelAsync(token),
            };
            if (_sessionManager is not null)
            {
                // Earlier conversations: a client lists the stored sessions and reads one, beside the running turn
                runner.SessionReader = new StoredSessionReader(_sessionManager, Directory.GetCurrentDirectory());
            }
            if (_errorRecovery is not null)
            {
                // The same classifier error recovery uses (with the gateways' failure readers), so ErrorEvent.Code agrees with it.
                runner.ErrorClassifier = _errorRecovery;
            }
            if (_hitlBridge is { } hitl)
            {
                // A deferred request's answer (or expiry) opens a turn that runs the call; with deferAfterSeconds unset
                // the bridge never defers and this is never called
                // It runs on the same conversation: calls a turn still holds for the client's tools are closed as failed first
                // (an unanswered call would make the next model request invalid, and the client's late answer would follow
                // the deferred turn's reply)
                runner.DeferredAnswerTurn = (answer, token) => AfterClosingHostCalls(
                    DeferredApprovalTurn
                        .RunAsync(agentLoop, answer, hitl, recorder, created.Loop.Tools, created.Pipeline, token)
                        .ToServerEvents(pricing, executionLog, awaitingInput, token),
                    token);

                // The answer to a released call's question sends the call again and tells the model; with
                // mcp.elicitation.deferAfterSeconds unset no call is released and this is never called. It runs on the same
                // conversation, so held host calls are closed first here too.
                if (_pluginManager is { } manager)
                {
                    var releasedCallTurn = ReleasedCallWiring.Turn(agentLoop, hitl, manager, recorder, _toolCallPolicy, Console.Error);
                    runner.AwaitingInputTurn = (answer, token) => AfterClosingHostCalls(
                        releasedCallTurn(answer, token).ToServerEvents(pricing, executionLog, awaitingInput, token),
                        token);
                }
            }
            if (pendingInputs.Count > 0 && _hitlBridge is { } inputBridge)
            {
                await ReleasedCallWiring.RestoreAsync(inputBridge, recorder, pendingInputs, Console.Error, ct);
            }
            if (pending.Count > 0 && recorder is not null && _hitlBridge is not null)
            {
                var bridge = _hitlBridge;
                // Deferred waits hold no turn: they are sent again and wait for their answer. A wait a turn was holding
                // when the process stopped resumes that turn.
                foreach (var deferred in pending.Where(w => w.Deferred))
                {
                    bridge.RestoreDeferred(deferred);
                }

                var inTurn = pending.Where(w => !w.Deferred).ToList();
                if (inTurn.Count > 0)
                {
                    runner.ResumeTurn = token => SuspendedTurnResumer
                        .ResumeAsync(agentLoop, inTurn, bridge, recorder, created.Loop.Tools, created.Pipeline, token)
                        .ToServerEvents(pricing, executionLog, awaitingInput, token);
                }
            }
            await runner.RunAsync(ct);

            return 0;
        }
        finally
        {
            if (healthCheck is not null)
            {
                await healthCheck.DisposeAsync();
            }

            if (agentLoop is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    private static Task HandleAutoCommitAsync(Settings settings, string prompt)
    {
        if (!GitHelper.IsGitRepository())
        {
            AnsiConsole.MarkupLine("[yellow]Auto-commit skipped: Not a Git repository[/]");
            return Task.CompletedTask;
        }

        var status = GitHelper.GetStatus();
        if (!status.HasChanges)
        {
            AnsiConsole.MarkupLine("[grey]Auto-commit skipped: No changes detected[/]");
            return Task.CompletedTask;
        }

        // Stage all changes
        if (!GitHelper.StageAll())
        {
            AnsiConsole.MarkupLine("[red]Auto-commit failed: Could not stage changes[/]");
            return Task.CompletedTask;
        }

        // Generate commit message
        var commitMessage = settings.CommitMessage ?? GenerateCommitMessage(prompt, status);

        // Create commit
        if (GitHelper.Commit(commitMessage))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[green]✓[/] Changes committed: {Markup.Escape(commitMessage)}");
            AnsiConsole.MarkupLine($"[grey]  {status.TotalChangedFiles} file(s) changed[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[red]Auto-commit failed: Could not create commit[/]");
        }

        return Task.CompletedTask;
    }

    private static string GenerateCommitMessage(string prompt, GitStatus status)
    {
        // Create a concise commit message based on the prompt
        var truncatedPrompt = prompt.Length > 50
            ? string.Concat(prompt.AsSpan(0, 47), "...")
            : prompt;

        // Clean up the prompt for use in commit message
        truncatedPrompt = truncatedPrompt
            .Replace("\n", " ")
            .Replace("\r", "")
            .Trim();

        return $"ironhive: {truncatedPrompt}";
    }
}
