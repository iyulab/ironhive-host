using IronHive.Agent.Loop;

namespace IronHive.Cli.Commands;

/// <summary>
/// What a one-shot run writes on stdout, in one of the formats of <see cref="OneShotFormat"/>: the answer for a person, one
/// JSON document, or one JSON object per event. Anything that is not the run's record goes to stderr.
/// </summary>
internal abstract class OneShotOutput(TextWriter stdout, bool showThinking)
{
    protected TextWriter Stdout { get; } = stdout;

    protected bool ShowThinking { get; } = showThinking;

    protected string? SessionId { get; private set; }

    public static OneShotOutput Create(OneShotFormat format, OneShotSettings settings, TextWriter stdout, TextWriter stderr) => format switch
    {
        OneShotFormat.Json => new JsonDocumentOutput(stdout, settings.ShowThinking),
        OneShotFormat.Jsonl => new JsonLinesOutput(stdout, settings.ShowThinking),
        _ => new TextOutput(stdout, stderr, settings),
    };

    /// <summary>The run is about to send its prompt, recorded in <paramref name="sessionId"/>.</summary>
    public virtual Task StartAsync(string? sessionId)
    {
        SessionId = sessionId;
        return Task.CompletedTask;
    }

    /// <summary>A piece of the turn as it arrives.</summary>
    public virtual Task AddAsync(AgentResponseChunk chunk) => Task.CompletedTask;

    /// <summary>The turn ended.</summary>
    public abstract Task EndAsync(RunReport report, long durationMs);

    /// <summary>The run failed or was cut short; <paramref name="soFar"/> is what it did until then.</summary>
    public abstract Task FailAsync(string stopReason, string error, string? errorKind, RunReport soFar, long durationMs);

    private sealed class JsonDocumentOutput(TextWriter stdout, bool showThinking) : OneShotOutput(stdout, showThinking)
    {
        public override Task EndAsync(RunReport report, long durationMs)
            => Stdout.WriteLineAsync(RunOutcome.Json(report, durationMs, ShowThinking, SessionId));

        public override Task FailAsync(string stopReason, string error, string? errorKind, RunReport soFar, long durationMs)
            => Stdout.WriteLineAsync(RunOutcome.FailedJson(stopReason, error, errorKind, soFar, durationMs, ShowThinking, SessionId));
    }

    private sealed class JsonLinesOutput(TextWriter stdout, bool showThinking) : OneShotOutput(stdout, showThinking)
    {
        public override async Task StartAsync(string? sessionId)
        {
            await base.StartAsync(sessionId);
            await WriteAsync(new { type = "start", session_id = sessionId });
        }

        public override async Task AddAsync(AgentResponseChunk chunk)
        {
            if (ShowThinking && !string.IsNullOrEmpty(chunk.ThinkingDelta))
            {
                await WriteAsync(new { type = "thinking", content = chunk.ThinkingDelta });
            }

            if (!string.IsNullOrEmpty(chunk.TextDelta))
            {
                await WriteAsync(new { type = "text", content = chunk.TextDelta });
            }

            // A turn observer's note - its own record type, so a reader can keep it apart from the model's text.
            if (!string.IsNullOrEmpty(chunk.Addendum))
            {
                await WriteAsync(new { type = "addendum", content = chunk.Addendum });
            }

            if (chunk.ToolCallDelta is { IsComplete: true } call && !string.IsNullOrEmpty(call.NameDelta))
            {
                await WriteAsync(new { type = "tool_call", id = call.Id, name = call.NameDelta, arguments = call.ArgumentsDelta });
            }

            // A tool's outcome as it arrives; `id` pairs it with the tool_call record that started it.
            if (chunk.ToolResult is { } result)
            {
                await WriteAsync(new { type = "tool_result", id = result.CallId, name = result.ToolName, success = result.Success, refusal_kind = RunOutcome.RefusalKindOf(result), result = result.Result });
            }
        }

        public override Task EndAsync(RunReport report, long durationMs)
            => Stdout.WriteLineAsync(RunOutcome.DoneLine(report, durationMs, SessionId));

        public override Task FailAsync(string stopReason, string error, string? errorKind, RunReport soFar, long durationMs)
            => Stdout.WriteLineAsync(RunOutcome.ErrorLine(stopReason, error, errorKind, SessionId, soFar));

        private Task WriteAsync(object record) => Stdout.WriteLineAsync(RunOutcome.Line(record));
    }

    private sealed class TextOutput(TextWriter stdout, TextWriter stderr, OneShotSettings settings) : OneShotOutput(stdout, settings.ShowThinking)
    {
        private bool _wroteText;
        private bool _wroteThinking;

        // The last thing written to stdout did not end its line.
        private bool _midLine;

        public override async Task AddAsync(AgentResponseChunk chunk)
        {
            if (settings.NoStream)
            {
                return;
            }

            if (ShowThinking && !string.IsNullOrEmpty(chunk.ThinkingDelta))
            {
                if (!_wroteThinking)
                {
                    _wroteThinking = true;
                    await Stdout.WriteLineAsync("[Thinking]");
                }

                await WriteAsync(chunk.ThinkingDelta);
            }

            if (!string.IsNullOrEmpty(chunk.TextDelta))
            {
                if (_wroteThinking && !_wroteText)
                {
                    await EndLineAsync();
                    await Stdout.WriteLineAsync();
                }

                _wroteText = true;
                await WriteAsync(chunk.TextDelta);
            }

            // A turn observer's note follows the model's text, set apart by a blank line. A turn that streamed no text prints
            // its final record, which carries the note.
            if (_wroteText && !string.IsNullOrEmpty(chunk.Addendum))
            {
                await EndLineAsync();
                await Stdout.WriteLineAsync();
                await WriteAsync(chunk.Addendum);
            }

            if (chunk.ToolCallDelta is { IsComplete: true } call && !string.IsNullOrEmpty(call.NameDelta))
            {
                await EndLineAsync();
                await stderr.WriteLineAsync($"-> Calling tool: {call.NameDelta}");
            }
        }

        public override async Task EndAsync(RunReport report, long durationMs)
        {
            if (ShowThinking && !_wroteThinking && report.ThinkingContent?.Content is { Length: > 0 } thinking)
            {
                await EndLineAsync();
                await Stdout.WriteLineAsync("[Thinking]");
                await Stdout.WriteLineAsync(thinking);
                await Stdout.WriteLineAsync();
            }

            // Not streamed, or a turn whose text only came with its final record.
            if (!_wroteText)
            {
                await EndLineAsync();
                await WriteAsync(report.Content);
            }

            await EndLineAsync();

            if (settings.ShowTokens && report.Usage is { } usage)
            {
                await Stdout.WriteLineAsync();
                await Stdout.WriteLineAsync($"Tokens: {usage.InputTokens} in / {usage.OutputTokens} out / {usage.TotalTokens} total");
            }

            if (report.StopReason is { } reason and not TurnStopReason.Completed)
            {
                await stderr.WriteLineAsync($"Stopped: {RunOutcome.ReasonOf(reason)}");
            }
        }

        public override async Task FailAsync(string stopReason, string error, string? errorKind, RunReport soFar, long durationMs)
        {
            await EndLineAsync();
            await stderr.WriteLineAsync(stopReason == RunOutcome.ErrorReason ? $"Error: {error}" : error);
        }

        private async Task WriteAsync(string text)
        {
            if (text.Length > 0)
            {
                await Stdout.WriteAsync(text);
                _midLine = !text.EndsWith('\n');
            }
        }

        private async Task EndLineAsync()
        {
            if (_midLine)
            {
                await Stdout.WriteLineAsync();
                _midLine = false;
            }
        }
    }
}
