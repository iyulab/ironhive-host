using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Loop;
using IronHive.Agent.Mcp;
using IronHive.Cli.Hooks;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using IronHive.Host.Utils;
using Microsoft.Extensions.AI;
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
    private readonly PromptInput _input;
    private readonly IronHive.Agent.Mode.IModeManager? _modeManager;
    private readonly HookRunner? _hooks;

    private readonly IronHive.Agent.Mode.ApprovalMemory? _approvals;

    public RunCommand(
        IHostAgentLoopFactory factory,
        IMcpPluginManager? pluginManager = null,
        HitlBridge? hitlBridge = null,
        IronHiveConfig? config = null,
        ISessionManager? sessionManager = null,
        IErrorRecoveryService? errorRecovery = null,
        IronHive.Agent.Mode.IToolCallPolicy? toolCallPolicy = null,
        WorkspaceConfigPolicy? workspace = null,
        IronHive.Agent.Mode.IModeManager? modeManager = null,
        PromptInput? input = null,
        HookRunner? hooks = null,
        IronHive.Agent.Mode.ApprovalMemory? approvals = null)
    {
        _approvals = approvals;
        _hooks = hooks;
        _input = input ?? PromptInput.Process;
        _modeManager = modeManager;
        _workspace = workspace ?? WorkspaceConfigPolicy.ReadWorkingFolder;
        _toolCallPolicy = toolCallPolicy;
        _factory = factory;
        _pluginManager = pluginManager;
        _hitlBridge = hitlBridge;
        _config = config;
        _sessionManager = sessionManager;
        _errorRecovery = errorRecovery;
    }

    public class Settings : OneShotSettings
    {
        [CommandArgument(0, "[PROMPT]")]
        [Description("The prompt to execute")]
        public string? PromptArg { get; init; }

        [CommandOption("--json")]
        [Description("Output the result as one JSON document (the same as --output json)")]
        public bool Json { get; init; }

        [CommandOption("--server")]
        [Description("Run in server mode (JSON Lines stdin/stdout)")]
        public bool Server { get; init; }

        internal override string? GivenPrompt => PromptArg ?? Prompt;

        internal OneShotFormat Format => Json ? OneShotFormat.Json : RequestedFormat;

        public override ValidationResult Validate()
        {
            if (Json && OutputFormat is not null && RequestedFormat != OneShotFormat.Json)
            {
                return ValidationResult.Error("--json and --output name different formats.");
            }

            if (PromptArg is not null && Prompt is not null)
            {
                return ValidationResult.Error("The prompt is given twice: as the argument and with --prompt.");
            }

            if (Server && (GivenPrompt is not null || PromptFile is not null || OutputFormat is not null || Json || Continue
                || ResumeSessionId is not null || Fork || PlanMode || DryRun || AutoCommit || TimeoutSeconds is not null
                || Instructions is not null || InstructionsFile is not null))
            {
                return ValidationResult.Error(
                    "A prompt, --output, --json, --continue, --resume, --fork, --plan, --dry-run, --auto-commit, --timeout and --instructions do not apply to --server.");
            }

            return base.Validate();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        using var interrupt = new ConsoleInterrupt(cancellationToken);
        return settings.Server
            ? await RunServerModeAsync(settings, interrupt.Token)
            : await RunOnceAsync(settings, Console.Out, interrupt.Token);
    }

    internal Task<int> RunOnceAsync(Settings settings, TextWriter stdout, CancellationToken cancellationToken)
        => new OneShotRunner(_factory, _sessionManager, _modeManager, _config, _workspace, _hooks)
            .RunAsync(settings, settings.Format, _input, stdout, Console.Error, cancellationToken);

    internal async Task<int> RunServerModeAsync(Settings settings, CancellationToken ct, TextWriter? startFailureStdout = null, TextWriter? startFailureStderr = null)
    {
        AgentRunSetup.ApplyLimits(settings, _config);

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

            await AgentRunSetup.NoticeUnusedProvidersAsync(settings.Provider, _config, Console.Error.WriteLineAsync);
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
                    sessionId, Directory.GetCurrentDirectory(), AgentRunSetup.ModelOf(created), ct);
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
            executionLog.Initialize(SessionManager.ExecutionLogPath(IronHiveHome.Resolve(), sessionId));

            // Keep the plugins connected: check the ones that are, and try the ones that could not be (a server that was not
            // ready when the engine started has no connected plugin at all).
            if (McpHealthCheckService.IsNeeded(_pluginManager))
            {
                healthCheck = new McpHealthCheckService(_pluginManager!);
                await healthCheck.StartAsync(ct);
            }

            // A call released to wait for the person's answer is reported as awaiting_input, not as a finished tool
            Func<string?, bool>? awaitingInput = _hitlBridge is { } released ? released.IsAwaitingInput : null;

            var hookTurns = new HookTurns(_hooks ?? HookRunner.None);
            await hookTurns.StartAsync(sessionId, agentLoop.History, ct);
            TurnOptions? askedWith = null;

            // A turn the stop hooks open after one of a client's messages: with the options of that message, except a tool mode
            // that forces a call - the message's own turn has made it.
            IAsyncEnumerable<AgentResponseChunk> Again(string text, CancellationToken token)
            {
                var options = TurnOptionsMapper.ToChatOptions(askedWith, agentLoop.Tools);
                if (options?.ToolMode is RequiredChatToolMode)
                {
                    options.ToolMode = ChatToolMode.Auto;
                }

                var chunks = agentLoop.RunStreamingAsync(text, options, token);
                return recorder is null ? chunks : recorder.RecordAsync(text, chunks, token);
            }

            // A turn: per-turn options become the loop's override for this turn only (a request without them runs on the
            // loop's configuration; an unknown tool name or an unusable declaration throws and reaches the client as an
            // ErrorEvent - never a silent drop), and tools the client declares make the turn able to end awaiting them.
            var hostToolTurns = new HostToolTurns(
                agentLoop,
                (chunks, token) => hookTurns.RunAsync(chunks, text => Again(text, token), token).ToServerEvents(pricing, executionLog, awaitingInput, token),
                recorder);

            async IAsyncEnumerable<ServerEvent> ProcessMessage(
                UserMessageRequest msg,
                [EnumeratorCancellation] CancellationToken token)
            {
                // While a turn waits for the client's tools the message is refused below; no hook sees it.
                if (!hostToolTurns.IsAwaiting)
                {
                    // Options the server cannot honour are refused before a hook runs: the message never reaches the model.
                    TurnOptionsMapper.ToChatOptions(msg.Options, agentLoop.Tools);
                    msg = msg with { Content = await hookTurns.PrepareAsync(msg.Content, token) };
                    askedWith = msg.Options;
                }

                if (recorder is not null)
                {
                    // Null too: a message without an id must not take the id of one that was refused before it was recorded
                    recorder.MessageId = msg.Id;
                }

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
                Approvals = _approvals,
            };
            if (_sessionManager is not null)
            {
                // Earlier conversations: a client lists the stored sessions and reads one, beside the running turn
                runner.SessionReader = new StoredSessionReader(_sessionManager, Directory.GetCurrentDirectory());
            }
            // A message with an id is on record from the moment it is taken, so one that waits survives a killed process
            runner.MessageLog = recorder;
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
}
