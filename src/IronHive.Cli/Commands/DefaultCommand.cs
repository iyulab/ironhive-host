using System.ComponentModel;
using System.Text.Json;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Agent.Tracking;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Default command - enters interactive chat mode.
/// </summary>
public class DefaultCommand : AsyncCommand<DefaultCommand.Settings>
{
    private readonly IAgentLoopFactory _factory;
    private readonly IUsageTracker _usageTracker;
    private readonly IModeManager _modeManager;
    private readonly IUpdateService _updateService;
    private readonly ISessionManager _sessionManager;
    private readonly IronHiveConfig _config;
    private SessionTurnRecorder? _recorder;

    // Where notices go - session restored / forked, mode, interrupt, update available. Under --output json|jsonl stdout carries
    // only the documented objects, so notices go to stderr there; otherwise they stay on the console as before.
    private IAnsiConsole _notices = AnsiConsole.Console;

    public DefaultCommand(
        IAgentLoopFactory factory,
        IUsageTracker usageTracker,
        IModeManager modeManager,
        IUpdateService updateService,
        ISessionManager sessionManager,
        IronHiveConfig config)
    {
        _factory = factory;
        _usageTracker = usageTracker;
        _modeManager = modeManager;
        _updateService = updateService;
        _sessionManager = sessionManager;
        _config = config;
    }

    public class Settings : CommandSettings
    {
        [CommandOption("-p|--prompt <PROMPT>")]
        [Description("Run a single prompt and exit")]
        public string? Prompt { get; init; }

        [CommandOption("-m|--model <MODEL>")]
        [Description("Model to use (e.g., gpt-4o-mini, llama3.2)")]
        public string? Model { get; init; }

        [CommandOption("--provider <PROVIDER>")]
        [Description("Provider (gpustack, openaiCompatible, openai, anthropic, google, xai, ollama, lmstudio, lmsupply)")]
        public string? Provider { get; init; }

        [CommandOption("--show-tokens")]
        [Description("Show token usage statistics")]
        public bool ShowTokens { get; init; }

        [CommandOption("--show-thinking")]
        [Description("Show thinking/reasoning content from the model")]
        public bool ShowThinking { get; init; }

        [CommandOption("--no-stream")]
        [Description("Disable streaming output (wait for complete response)")]
        public bool NoStream { get; init; }

        [CommandOption("--plan")]
        [Description("Enter planning mode (read-only exploration)")]
        public bool PlanMode { get; init; }

        [CommandOption("--dry-run")]
        [Description("Show what would be done without executing")]
        public bool DryRun { get; init; }

        [CommandOption("--update")]
        [Description("Check for updates after execution")]
        public bool CheckUpdate { get; init; }

        [CommandOption("-c|--continue")]
        [Description("Continue the most recent session")]
        public bool Continue { get; init; }

        [CommandOption("-r|--resume <SESSION_ID>")]
        [Description("Resume a specific session by ID")]
        public string? ResumeSessionId { get; init; }

        [CommandOption("--fork")]
        [Description("Fork the resumed session (create a new branch from the session)")]
        public bool Fork { get; init; }

        [CommandOption("-o|--output <FORMAT>")]
        [Description("Output format: text (default), json, jsonl (streaming JSON lines)")]
        public string? OutputFormat { get; init; }

        [CommandOption("--plain")]
        [Description("Plain text output without ANSI colors, spinners, or formatting")]
        public bool Plain { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Start background update check (unless --update flag is used, which will check after execution)
        // (update.check: false / IRONHIVE_UPDATE_CHECK=false skips it - no release source is contacted then.)
        if (!settings.CheckUpdate)
        {
            UpdateChecker.StartBackgroundCheck(_updateService, _config.Update);
        }

        var machineOutput = IsMachineOutput(settings);
        _notices = machineOutput
            ? AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(Console.Error) })
            : AnsiConsole.Console;

        // Handle session resumption
        Session? session = null;
        var projectPath = Directory.GetCurrentDirectory();
        var resuming = !settings.Continue && !string.IsNullOrEmpty(settings.ResumeSessionId);

        if (settings.Continue)
        {
            session = await _sessionManager.GetLatestSessionAsync(projectPath, cancellationToken: cancellationToken);
            if (session is null)
            {
                _notices.MarkupLine("[yellow]No previous session found. Starting new session.[/]");
            }
            else
            {
                _notices.MarkupLine($"[grey]Continuing session: [cyan]{session.Id}[/][/]");
            }
        }
        else if (resuming)
        {
            session = await _sessionManager.LoadSessionAsync(settings.ResumeSessionId!, cancellationToken: cancellationToken);
            if (session is null)
            {
                return FailBeforeStart(settings, $"Session not found: {settings.ResumeSessionId}");
            }
        }

        // Create agent loop with optional model/provider override - before a session is created or forked, so a start that
        // fails leaves none behind.
        IAgentLoop agentLoop;
        try
        {
            agentLoop = await _factory.CreateAsync(new AgentLoopFactoryOptions
            {
                Provider = settings.Provider,
                Model = settings.Model
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A provider that cannot be used - not configured, or refused by its settings - ends the session as an error.
            return FailBeforeStart(settings, ex.Message);
        }

        try
        {
            if (resuming && settings.Fork)
            {
                var originalId = session!.Id;
                session = await _sessionManager.ForkSessionAsync(session, cancellationToken: cancellationToken);
                _notices.MarkupLine($"[grey]Forked session [cyan]{originalId}[/] → [cyan]{session.Id}[/][/]");
            }
            else if (resuming)
            {
                _notices.MarkupLine($"[grey]Resuming session: [cyan]{session!.Id}[/][/]");
            }

            // Create new session if not resuming
            session ??= await _sessionManager.CreateSessionAsync(projectPath, settings.Model ?? "default", cancellationToken: cancellationToken);

            // Every turn of this run is written to the session, so --continue / --resume pick up where it stopped
            _recorder = new SessionTurnRecorder(_sessionManager, session);

            // Show configuration info
            if (settings.Model is not null || settings.Provider is not null)
            {
                var info = new List<string>();
                if (settings.Provider is not null)
                {
                    info.Add($"provider: [cyan]{settings.Provider}[/]");
                }
                if (settings.Model is not null)
                {
                    info.Add($"model: [cyan]{settings.Model}[/]");
                }
                _notices.MarkupLine($"[grey]Using {string.Join(", ", info)}[/]");
            }

            // Restore context if resuming session
            if (settings.Continue || !string.IsNullOrEmpty(settings.ResumeSessionId))
            {
                var restoredMessages = IronHive.Host.Session.HistoryRepair.CloseUnansweredCalls(
                    await _sessionManager.RestoreContextAsync(session, cancellationToken: cancellationToken), skipCallIds: []);
                if (restoredMessages.Count > 0)
                {
                    agentLoop.InitializeHistory(restoredMessages);
                    _notices.MarkupLine($"[grey]Restored {restoredMessages.Count} messages from session history.[/]");
                }
            }

            // Initialize mode based on flags
            if (settings.PlanMode || settings.DryRun)
            {
                _modeManager.Fire(ModeTrigger.StartPlanning);
                _notices.MarkupLine("[grey]Mode: [yellow]Planning[/] (read-only)[/]");
                if (settings.DryRun)
                {
                    _notices.MarkupLine("[grey]Dry-run: [yellow]enabled[/] (no execution)[/]");
                }
            }
            else
            {
                _modeManager.Fire(ModeTrigger.StartWorking);
            }

            // Set up Ctrl+C handler for graceful shutdown
            using var cts = new CancellationTokenSource();
            var cancelCount = 0;
            Console.CancelKeyPress += (_, e) =>
            {
                cancelCount++;
                if (cancelCount >= 2)
                {
                    // Force exit on second Ctrl+C
                    _notices.MarkupLine("\n[red]Force exit.[/]");
                    Environment.Exit(130);
                    return;
                }

                e.Cancel = true;
                cts.Cancel();
                _notices.MarkupLine("\n[yellow]Interrupting... (press Ctrl+C again to force exit)[/]");
            };

            // Single prompt mode
            if (!string.IsNullOrWhiteSpace(settings.Prompt))
            {
                return await RunSinglePromptAsync(settings.Prompt, settings, agentLoop, cts.Token);
            }

            // Interactive mode
            return await RunInteractiveAsync(settings, agentLoop, _usageTracker, cts.Token);
        }
        finally
        {
            // Dispose agent loop if it implements IAsyncDisposable
            if (agentLoop is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }

            // Handle update check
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

    private async Task<int> RunSinglePromptAsync(string prompt, Settings settings, IAgentLoop agentLoop, CancellationToken cancellationToken = default)
    {
        var outputFormat = settings.OutputFormat?.ToLowerInvariant() ?? "text";

        try
        {
            // JSON output modes
            if (outputFormat is "json" or "jsonl")
            {
                return await RunSinglePromptJsonAsync(prompt, settings, agentLoop, outputFormat, cancellationToken);
            }

            // Non-streaming mode
            if (settings.NoStream)
            {
                return await RunSinglePromptNonStreamingAsync(prompt, settings, agentLoop, cancellationToken);
            }

            // Streaming mode (default)
            return await RunSinglePromptStreamingAsync(prompt, settings, agentLoop, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (outputFormat == "json")
            {
                OutputJson(new { error = "cancelled", code = 130 });
            }
            else if (outputFormat == "jsonl")
            {
                OutputJsonLine(new { type = "error", error = "cancelled" });
            }
            else
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
            }
            return 130; // Standard exit code for Ctrl+C
        }
        catch (Exception ex)
        {
            if (outputFormat == "json")
            {
                OutputJson(new { error = ex.Message, code = 1 });
            }
            else if (outputFormat == "jsonl")
            {
                OutputJsonLine(new { type = "error", error = ex.Message });
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
            }
            return 1;
        }
    }

    private async Task<int> RunSinglePromptJsonAsync(string prompt, Settings settings, IAgentLoop agentLoop, string format, CancellationToken cancellationToken)
    {
        var sessionId = _recorder?.Session.Id;

        if (format == "jsonl")
        {
            // JSON Lines streaming format
            OutputJsonLine(new { type = "start", sessionId });

            await foreach (var chunk in Record(prompt, agentLoop.RunStreamingAsync(prompt, cancellationToken), cancellationToken))
            {
                // Emit thinking content if available and --show-thinking is enabled
                if (settings.ShowThinking && !string.IsNullOrEmpty(chunk.ThinkingDelta))
                {
                    OutputJsonLine(new { type = "thinking", content = chunk.ThinkingDelta });
                }

                if (!string.IsNullOrEmpty(chunk.TextDelta))
                {
                    OutputJsonLine(new { type = "text", content = chunk.TextDelta });
                }

                // A turn observer's note — its own record type, so a reader can keep it apart from the model's text.
                if (!string.IsNullOrEmpty(chunk.Addendum))
                {
                    OutputJsonLine(new { type = "addendum", content = chunk.Addendum });
                }

                if (chunk.ToolCallDelta is { IsComplete: true } && !string.IsNullOrEmpty(chunk.ToolCallDelta.NameDelta))
                {
                    OutputJsonLine(new
                    {
                        type = "tool_call",
                        id = chunk.ToolCallDelta.Id,
                        name = chunk.ToolCallDelta.NameDelta,
                        arguments = chunk.ToolCallDelta.ArgumentsDelta
                    });
                }

                // A tool's outcome as it arrives; `id` pairs it with the tool_call record that started it.
                if (chunk.ToolResult is { } toolResult)
                {
                    OutputJsonLine(new
                    {
                        type = "tool_result",
                        id = toolResult.CallId,
                        name = toolResult.ToolName,
                        success = toolResult.Success,
                        result = toolResult.Result
                    });
                }
            }

            OutputJsonLine(new { type = "done", sessionId });
            return 0;
        }
        else
        {
            // Single JSON output (non-streaming)
            var response = await RunAndRecordAsync(agentLoop, prompt, cancellationToken);

            var result = new
            {
                content = response.Content,
                sessionId,
                usage = response.Usage is not null
                    ? new
                    {
                        inputTokens = response.Usage.InputTokens,
                        outputTokens = response.Usage.OutputTokens,
                        totalTokens = response.Usage.TotalTokens
                    }
                    : null,
                thinking = settings.ShowThinking && response.ThinkingContent?.Content is not null
                    ? new
                    {
                        content = response.ThinkingContent.Content,
                        tokenCount = response.ThinkingContent.TokenCount
                    }
                    : null,
                toolCalls = response.ToolCalls?.Count > 0
                    ? response.ToolCalls.Select(t => new
                    {
                        name = t.ToolName,
                        arguments = t.Arguments,
                        result = t.Result,
                        success = t.Success
                    }).ToArray()
                    : null
            };

            OutputJson(result);
            return 0;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static bool IsMachineOutput(Settings settings) =>
        settings.OutputFormat?.ToLowerInvariant() is "json" or "jsonl";

    // A run that ends before its prompt starts: under --output json|jsonl the failure is the one documented error object on
    // stdout (the same shape a failing prompt writes), otherwise the red line as before.
    private static int FailBeforeStart(Settings settings, string message)
    {
        switch (settings.OutputFormat?.ToLowerInvariant())
        {
            case "json":
                OutputJson(new { error = message, code = 1 });
                break;
            case "jsonl":
                OutputJsonLine(new { type = "error", error = message });
                break;
            default:
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(message)}");
                break;
        }

        return 1;
    }

    private static void OutputJson(object obj)
    {
        var json = JsonSerializer.Serialize(obj, JsonOptions);
        Console.WriteLine(json);
    }

    private static void OutputJsonLine(object obj)
    {
        var json = JsonSerializer.Serialize(obj, JsonOptions);
        Console.WriteLine(json);
    }

    private async Task<int> RunSinglePromptNonStreamingAsync(string prompt, Settings settings, IAgentLoop agentLoop, CancellationToken cancellationToken)
    {
        AgentResponse response;

        if (settings.Plain)
        {
            // Plain mode: no spinner, no ANSI
            response = await RunAndRecordAsync(agentLoop, prompt, cancellationToken);
        }
        else
        {
            response = await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("blue"))
                .StartAsync("Thinking...", async _ =>
                {
                    return await RunAndRecordAsync(agentLoop, prompt, cancellationToken);
                });
        }

        // Plain output mode
        if (settings.Plain)
        {
            if (settings.ShowThinking && response.ThinkingContent?.Content is not null)
            {
                Console.WriteLine("[Thinking]");
                Console.WriteLine(response.ThinkingContent.Content);
                Console.WriteLine();
            }

            Console.WriteLine(response.Content);

            if (settings.ShowTokens && response.Usage is not null)
            {
                Console.WriteLine($"Tokens: {response.Usage.InputTokens} in / {response.Usage.OutputTokens} out / {response.Usage.TotalTokens} total");
            }

            return 0;
        }

        // Rich output mode (default)
        if (settings.ShowThinking && response.ThinkingContent?.Content is not null)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Panel(Markup.Escape(response.ThinkingContent.Content))
                .Header("[yellow]Thinking[/]")
                .Border(BoxBorder.Rounded)
                .BorderColor(Color.Yellow));

            if (response.ThinkingContent.TokenCount.HasValue)
            {
                AnsiConsole.MarkupLine($"[grey]Thinking tokens: {response.ThinkingContent.TokenCount.Value}[/]");
            }
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(response.Content)
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Blue));

        if (settings.ShowTokens && response.Usage is not null)
        {
            AnsiConsole.MarkupLine($"[grey]Tokens: {response.Usage.InputTokens} in / {response.Usage.OutputTokens} out / {response.Usage.TotalTokens} total[/]");
        }

        return 0;
    }

    private async Task<int> RunSinglePromptStreamingAsync(string prompt, Settings settings, IAgentLoop agentLoop, CancellationToken cancellationToken)
    {
        if (!settings.Plain)
        {
            AnsiConsole.WriteLine();
        }

        var hasOutput = false;
        var hasThinking = false;

        await foreach (var chunk in Record(prompt, agentLoop.RunStreamingAsync(prompt, cancellationToken), cancellationToken))
        {
            // Handle thinking output (if --show-thinking is enabled)
            if (settings.ShowThinking && !string.IsNullOrEmpty(chunk.ThinkingDelta))
            {
                if (!hasThinking)
                {
                    hasThinking = true;
                    if (settings.Plain)
                    {
                        Console.WriteLine("[Thinking]");
                    }
                    else
                    {
                        AnsiConsole.MarkupLine("[yellow]Thinking...[/]");
                    }
                }
                Console.Write(chunk.ThinkingDelta);
            }

            // Handle text output
            if (!string.IsNullOrEmpty(chunk.TextDelta))
            {
                if (hasThinking && !hasOutput)
                {
                    Console.WriteLine();
                    if (!settings.Plain)
                    {
                        AnsiConsole.MarkupLine("[yellow]Response:[/]");
                    }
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
                    if (settings.Plain)
                    {
                        Console.WriteLine($"-> Calling tool: {toolCall.NameDelta}");
                    }
                    else
                    {
                        AnsiConsole.MarkupLine($"[grey]→ Calling tool: [cyan]{Markup.Escape(toolCall.NameDelta)}[/][/]");
                    }
                    hasOutput = true;
                }
            }
        }

        Console.WriteLine();

        return 0;
    }

    private async Task<int> RunInteractiveAsync(Settings settings, IAgentLoop agentLoop, IUsageTracker usageTracker, CancellationToken cancellationToken)
    {
        AnsiConsole.Write(new FigletText("IronHive")
            .Color(Color.Yellow));

        AnsiConsole.MarkupLine("[grey]Type 'exit' or press Ctrl+C to quit.[/]");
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

        // Create a linked token source for per-request cancellation
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // cancellation-ends-loop: Ctrl+C quits the interactive session, like typing 'exit'
        while (!cancellationToken.IsCancellationRequested)
        {
            string prompt;
            try
            {
                prompt = AnsiConsole.Prompt(
                    new TextPrompt<string>("[green]>[/] ")
                        .AllowEmpty());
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

            // Handle /help command
            if (prompt.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine("[yellow]Available commands:[/]");
                AnsiConsole.MarkupLine("  [cyan]/model[/]  - Show provider options");
                AnsiConsole.MarkupLine("  [cyan]/help[/]   - Show this help");
                AnsiConsole.MarkupLine("  [cyan]exit[/]    - Exit the program");
                AnsiConsole.WriteLine();
                continue;
            }

            try
            {
                if (settings.NoStream)
                {
                    // Non-streaming mode
                    var response = await RunAndRecordAsync(agentLoop, prompt, cancellationToken);
                    DisplayNonStreamingResponse(response, settings, usageTracker);
                }
                else
                {
                    // Streaming mode
                    await DisplayStreamingResponseAsync(agentLoop, prompt, settings, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[yellow]Request cancelled. Ready for next input.[/]");
                AnsiConsole.WriteLine();
                // Continue the loop - don't exit on single request cancellation
                continue;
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

        await foreach (var chunk in Record(prompt, agentLoop.RunStreamingAsync(prompt, cancellationToken), cancellationToken))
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
