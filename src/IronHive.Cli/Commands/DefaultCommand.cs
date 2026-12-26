using System.ComponentModel;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Agent.Tracking;
using IronHive.Cli.Hooks;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Default command - enters interactive chat mode, or runs one prompt and exits (<c>-p</c>, <see cref="OneShotRunner"/>).
/// </summary>
public class DefaultCommand : AsyncCommand<DefaultCommand.Settings>
{
    private readonly IHostAgentLoopFactory _factory;
    private readonly IUsageTracker _usageTracker;
    private readonly IModeManager _modeManager;
    private readonly IUpdateService _updateService;
    private readonly ISessionManager _sessionManager;
    private readonly IronHiveConfig _config;
    private readonly WorkspaceConfigPolicy _workspace;
    private readonly PromptInput _input;
    private readonly HookRunner? _hooks;
    private readonly HookTurns _hookTurns;
    private SessionTurnRecorder? _recorder;

    // How Ctrl+C reaches an interactive session; a test presses it itself.
    internal Func<CancellationToken, SessionInterrupt> Interrupts { get; init; } =
        outer => new SessionInterrupt(line => AnsiConsole.MarkupLine($"\n[yellow]{Markup.Escape(line)}[/]"), outer);

    // Where the update notice goes: stdout of a one-shot run carries only its record, so the notice goes to stderr there.
    private IAnsiConsole _notices = AnsiConsole.Console;

    private readonly ApprovalMemory _approvals;

    public DefaultCommand(
        IHostAgentLoopFactory factory,
        IUsageTracker usageTracker,
        IModeManager modeManager,
        IUpdateService updateService,
        ISessionManager sessionManager,
        IronHiveConfig config,
        WorkspaceConfigPolicy? workspace = null,
        PromptInput? input = null,
        HookRunner? hooks = null,
        ApprovalMemory? approvals = null)
    {
        _approvals = approvals ?? new ApprovalMemory();
        _hooks = hooks;
        _hookTurns = new HookTurns(hooks ?? HookRunner.None);
        _input = input ?? PromptInput.Process;
        _workspace = workspace ?? WorkspaceConfigPolicy.ReadWorkingFolder;
        _factory = factory;
        _usageTracker = usageTracker;
        _modeManager = modeManager;
        _updateService = updateService;
        _sessionManager = sessionManager;
        _config = config;
    }

    public class Settings : OneShotSettings
    {
        [CommandOption("--update")]
        [Description("Check for updates after execution")]
        public bool CheckUpdate { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Start background update check (unless --update flag is used, which will check after execution)
        // (update.check: false / IRONHIVE_UPDATE_CHECK=false skips it - no release source is contacted then.)
        if (!settings.CheckUpdate)
        {
            UpdateChecker.StartBackgroundCheck(_updateService, _config.Update);
        }

        var oneShot = settings.IsOneShot(_input);
        _notices = oneShot
            ? AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(Console.Error) })
            : AnsiConsole.Console;

        try
        {
            if (!oneShot)
            {
                return await RunInteractiveSessionAsync(settings, cancellationToken);
            }

            using var interrupt = new ConsoleInterrupt(cancellationToken);
            return await new OneShotRunner(_factory, _sessionManager, _modeManager, _config, _workspace, _hooks)
                .RunAsync(settings, settings.RequestedFormat, _input, Console.Out, Console.Error, interrupt.Token);
        }
        finally
        {
            if (settings.CheckUpdate)
            {
                // --update flag: check for updates after execution
                await CheckAndDisplayUpdateAsync(cancellationToken);
            }
            else
            {
                // Normal mode: display notification if background check found an update
                UpdateChecker.DisplayUpdateNotificationIfAvailable(_notices);
            }
        }
    }

    private async Task<int> RunInteractiveSessionAsync(Settings settings, CancellationToken cancellationToken)
    {
        static Task Notice(string line)
        {
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(line)}[/]");
            return Task.CompletedTask;
        }

        var projectPath = Directory.GetCurrentDirectory();
        Session? found;
        CreatedAgentLoop created;
        try
        {
            AgentRunSetup.ApplyLimits(settings, _config);
            found = await AgentRunSetup.FindSessionAsync(settings, _sessionManager, projectPath, Notice, cancellationToken);

            // Before a session is created or forked, so a start that fails leaves none behind.
            await AgentRunSetup.NoticeUnusedProvidersAsync(settings.Provider, _config, Notice);
            created = await _factory.CreateWithPipelineAsync(new AgentLoopFactoryOptions
            {
                Provider = settings.Provider,
                Model = settings.Model
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A session that does not exist, or a provider that cannot be used, ends the command as an error.
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return RunOutcome.Error;
        }

        var agentLoop = created.Loop;
        try
        {
            var session = await AgentRunSetup.OpenSessionAsync(found, settings, _sessionManager, projectPath, created, Notice, cancellationToken);

            // Every turn of this run is written to the session, so --continue / --resume pick up where it stopped
            _recorder = new SessionTurnRecorder(_sessionManager, session);
            await AgentRunSetup.EnterModeAsync(settings, _modeManager, Notice);

            using var interrupt = Interrupts(cancellationToken);
            try
            {
                await _hookTurns.StartAsync(session.Id, agentLoop.History, interrupt.Session);
            }
            catch (OperationCanceledException) when (interrupt.Session.IsCancellationRequested)
            {
                return RunOutcome.Cancelled;
            }

            return await RunInteractiveAsync(settings, agentLoop, _usageTracker, interrupt);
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

    private async Task CheckAndDisplayUpdateAsync(CancellationToken cancellationToken)
    {
        _notices.WriteLine();
        _notices.Write(new Rule("[blue]Update Check[/]").RuleStyle("grey"));

        UpdateInfo updateInfo;
        try
        {
            updateInfo = await _notices.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("blue"))
                .StartAsync("Checking for updates...", _ => _updateService.CheckForUpdateAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _notices.MarkupLine($"[grey]Could not check for updates: {Markup.Escape(ex.Message)}[/]");
            return;
        }

        if (updateInfo.IsUpdateAvailable)
        {
            _notices.MarkupLine($"[green]New version available: v{updateInfo.LatestVersion}[/]");
            _notices.MarkupLine($"[grey]Current version: v{updateInfo.CurrentVersion}[/]");
            _notices.MarkupLine("[grey]Run [cyan]ironhive update[/] to update.[/]");
        }
        else
        {
            _notices.MarkupLine($"[green]You are running the latest version (v{updateInfo.CurrentVersion}).[/]");
        }
    }

    private IAsyncEnumerable<AgentResponseChunk> Record(
        string prompt, IAsyncEnumerable<AgentResponseChunk> turn, CancellationToken cancellationToken)
        => _recorder is null ? turn : _recorder.RecordAsync(prompt, turn, cancellationToken);

    private async Task<AgentResponse> RunAndRecordAsync(IAgentLoop agentLoop, string prompt, CancellationToken cancellationToken)
    {
        var response = await agentLoop.RunAsync(prompt, cancellationToken);
        if (_recorder is not null)
        {
            await _recorder.RecordAsync(prompt, response, cancellationToken);
        }

        return response;
    }

    private async Task<int> RunInteractiveAsync(Settings settings, IAgentLoop agentLoop, IUsageTracker usageTracker, SessionInterrupt interrupt)
    {
        AnsiConsole.Write(new FigletText("IronHive")
            .Color(Color.Yellow));

        AnsiConsole.MarkupLine("[grey]Type 'exit' or press Ctrl+C to quit. While an answer is written, Ctrl+C stops that answer.[/]");
        if (settings.ShowThinking)
        {
            AnsiConsole.MarkupLine("[grey]Thinking mode: [yellow]enabled[/][/]");
        }
        if (!settings.NoStream)
        {
            AnsiConsole.MarkupLine("[grey]Streaming: [green]enabled[/] (use --no-stream to disable)[/]");
        }
        if (settings.ShowTokens)
        {
            AnsiConsole.MarkupLine("[grey]Token tracking: [green]enabled[/][/]");
        }
        AnsiConsole.WriteLine();

        // cancellation-ends-loop: Ctrl+C at the prompt quits the interactive session, like typing 'exit'
        while (!interrupt.Session.IsCancellationRequested)
        {
            string prompt;
            try
            {
                prompt = await AnsiConsole.PromptAsync(
                    new TextPrompt<string>("[green]>[/] ")
                        .AllowEmpty(),
                    interrupt.Session);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(prompt))
            {
                continue;
            }

            if (prompt.Equals("exit", StringComparison.OrdinalIgnoreCase) ||
                prompt.Equals("quit", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            // Handle /model command
            if (prompt.StartsWith("/model", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine("[yellow]To change provider, restart with --provider option:[/]");
                AnsiConsole.MarkupLine("  [cyan]ironhive --provider gpustack[/]  (remote API)");
                AnsiConsole.MarkupLine("  [cyan]ironhive --provider local[/]     (local LMSupply)");
                AnsiConsole.MarkupLine("  [cyan]ironhive --provider lmsupply[/]  (local LMSupply)");
                AnsiConsole.WriteLine();
                continue;
            }

            if (ApprovalsPrompt.IsMeant(prompt))
            {
                foreach (var line in ApprovalsPrompt.Run(prompt, _approvals))
                {
                    AnsiConsole.MarkupLine(line);
                }

                AnsiConsole.WriteLine();
                continue;
            }

            // Handle /help command
            if (prompt.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine("[yellow]Available commands:[/]");
                AnsiConsole.MarkupLine("  [cyan]/model[/]  - Show provider options");
                AnsiConsole.MarkupLine("  [cyan]/approvals[/] - Show what is always approved, and take it back");
                AnsiConsole.MarkupLine("  [cyan]/help[/]   - Show this help");
                AnsiConsole.MarkupLine("  [cyan]exit[/]    - Exit the program");
                AnsiConsole.WriteLine();
                continue;
            }

            using var turn = interrupt.BeginTurn();
            var cancellationToken = turn.Token;
            try
            {
                var asked = await _hookTurns.PrepareAsync(prompt, cancellationToken);
                if (settings.NoStream)
                {
                    // Non-streaming mode
                    await foreach (var response in _hookTurns.RunAsync(asked, text => RunAndRecordAsync(agentLoop, text, cancellationToken), cancellationToken))
                    {
                        DisplayNonStreamingResponse(response, settings, usageTracker);
                    }
                }
                else
                {
                    // Streaming mode
                    await DisplayStreamingResponseAsync(agentLoop, asked, settings, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The answer was stopped, or the session was ended from outside - then the loop ends.
                if (!interrupt.Session.IsCancellationRequested)
                {
                    AnsiConsole.WriteLine();
                    AnsiConsole.MarkupLine("[yellow]Answer stopped. Ready for next input.[/]");
                    AnsiConsole.WriteLine();
                }
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
            }
        }

        // Display session statistics
        DisplaySessionStatistics(usageTracker);

        AnsiConsole.MarkupLine("[grey]Goodbye![/]");
        return 0;
    }

    private static void DisplayNonStreamingResponse(AgentResponse response, Settings settings, IUsageTracker? usageTracker = null)
    {
        // Show thinking content if available and requested
        if (settings.ShowThinking && response.ThinkingContent?.Content is not null)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Panel(Markup.Escape(response.ThinkingContent.Content))
                .Header("[yellow]Thinking[/]")
                .Border(BoxBorder.Rounded)
                .BorderColor(Color.Yellow)
                .Collapse());

            if (response.ThinkingContent.TokenCount.HasValue)
            {
                AnsiConsole.MarkupLine($"[grey]Thinking tokens: {response.ThinkingContent.TokenCount.Value}[/]");
            }
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[blue]{Markup.Escape(response.Content)}[/]");
        AnsiConsole.WriteLine();

        // Track and display usage
        if (response.Usage is not null)
        {
            usageTracker?.Record(response.Usage);

            if (settings.ShowTokens)
            {
                AnsiConsole.MarkupLine($"[grey]Tokens: {response.Usage.InputTokens} in / {response.Usage.OutputTokens} out / {response.Usage.TotalTokens} total[/]");
            }
        }

        AnsiConsole.WriteLine();
    }

    private async Task DisplayStreamingResponseAsync(IAgentLoop agentLoop, string prompt, Settings settings, CancellationToken cancellationToken)
    {
        AnsiConsole.WriteLine();

        var hasOutput = false;
        var hasThinking = false;

        IAsyncEnumerable<AgentResponseChunk> Turn(string text) => Record(text, agentLoop.RunStreamingAsync(text, cancellationToken), cancellationToken);
        await foreach (var chunk in _hookTurns.RunAsync(Turn(prompt), Turn, cancellationToken))
        {
            // Handle thinking output (if --show-thinking is enabled)
            if (settings.ShowThinking && !string.IsNullOrEmpty(chunk.ThinkingDelta))
            {
                if (!hasThinking)
                {
                    hasThinking = true;
                    AnsiConsole.MarkupLine("[yellow]Thinking...[/]");
                }
                // Write thinking in yellow/dimmed
                AnsiConsole.Markup($"[grey]{Markup.Escape(chunk.ThinkingDelta)}[/]");
            }

            // Handle text output
            if (!string.IsNullOrEmpty(chunk.TextDelta))
            {
                if (hasThinking && !hasOutput)
                {
                    // Transition from thinking to response
                    Console.WriteLine();
                    AnsiConsole.MarkupLine("[yellow]Response:[/]");
                }
                if (!hasOutput)
                {
                    hasOutput = true;
                }
                // Write text directly for real-time streaming (no markup processing)
                Console.Write(chunk.TextDelta);
            }

            // A turn observer's note follows the model's text, set apart by a blank line.
            if (!string.IsNullOrEmpty(chunk.Addendum))
            {
                Console.WriteLine();
                Console.WriteLine();
                Console.Write(chunk.Addendum);
            }

            // Handle tool calls (the complete call; argument fragments are progress)
            if (chunk.ToolCallDelta is { IsComplete: true })
            {
                var toolCall = chunk.ToolCallDelta;
                if (!string.IsNullOrEmpty(toolCall.NameDelta))
                {
                    if (hasOutput)
                    {
                        Console.WriteLine();
                    }
                    AnsiConsole.MarkupLine($"[grey]→ Calling tool: [cyan]{Markup.Escape(toolCall.NameDelta)}[/][/]");
                    hasOutput = true;
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine();
    }

    private static void DisplaySessionStatistics(IUsageTracker usageTracker)
    {
        var session = usageTracker.GetSessionUsage();

        if (session.RequestCount == 0)
        {
            return;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule("[yellow]Session Statistics[/]").RuleStyle("grey"));

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]Metric[/]").LeftAligned())
            .AddColumn(new TableColumn("[grey]Value[/]").RightAligned());

        table.AddRow("Requests", session.RequestCount.ToString());
        table.AddRow("Input Tokens", session.TotalInputTokens.ToString("N0"));
        table.AddRow("Output Tokens", session.TotalOutputTokens.ToString("N0"));
        table.AddRow("Total Tokens", session.TotalTokens.ToString("N0"));
        table.AddRow("Avg per Request", session.AverageTokensPerRequest.ToString("N1"));
        table.AddRow("Est. Cost (USD)", $"${session.EstimatedCostUsd:F6}");

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
    }
}
