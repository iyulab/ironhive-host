using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using IronHive.Abstractions.Exceptions;
using IronHive.Agent.Loop;

namespace IronHive.Cli.Commands;

/// <summary>
/// What a one-shot run (<c>ironhive run</c>, <c>ironhive -p</c>) reports about one run, for a caller that is not a person: the <c>--json</c> document and the
/// exit code. Both say whether the turn completed and, if not, why — so a script, a scheduler or a benchmark harness
/// never has to read the model's prose to tell "done" from "gave up at the step limit".
/// </summary>
/// <remarks>
/// Exit codes: <see cref="Completed"/> 0 · <see cref="Error"/> 1 · <see cref="Incomplete"/> 2 (a step, output or time
/// limit, or a guard that ended the turn) · <see cref="Filtered"/> 3 (the provider's content filter) ·
/// <see cref="Cancelled"/> 130 (the caller cancelled the run).
/// </remarks>
internal static class RunOutcome
{
    public const int Completed = 0;
    public const int Error = 1;
    public const int Incomplete = 2;
    public const int Filtered = 3;

    /// <summary>The exit code of a run the caller cancelled — the conventional code for an interrupt.</summary>
    public const int Cancelled = 130;

    /// <summary>The <c>stop_reason</c> value of a run that hit <c>--timeout</c>.</summary>
    public const string Timeout = "timeout";

    /// <summary>The <c>stop_reason</c> value of a run the caller cancelled.</summary>
    public const string CancelledReason = "cancelled";

    /// <summary>The <c>stop_reason</c> value of a run that failed with an error.</summary>
    public const string ErrorReason = "error";

    /// <summary>
    /// The <c>error_kind</c> of an error the model provider caused: no response (connection, TLS, a body cut short), a server
    /// error status (5xx, 408), a rate limit or billing refusal, or an error the server sent inside the stream. Running the
    /// same prompt again later can succeed — a harness counts such a run as the environment's failure, not the agent's.
    /// </summary>
    public const string ProviderErrorKind = "provider";

    /// <summary>
    /// The <c>error_kind</c> of every other error: the run itself failed (configuration, a request the provider refused for
    /// what it asked — other 4xx — a context overflow, a defect).
    /// </summary>
    public const string RunErrorKind = "run";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly JsonSerializerOptions LineOptions = new();

    /// <summary>How much of a call's arguments, and of a refusal's message, the <c>calls</c> list keeps.</summary>
    internal const int CallTextLimit = 300;

    /// <summary>The <c>stop_reason</c> text of a turn: the loop's reason in snake case (<c>step_limit</c>).</summary>
    public static string ReasonOf(TurnStopReason reason) => JsonNamingPolicy.SnakeCaseLower.ConvertName(reason.ToString());

    /// <summary>The exit code for a turn that ended for <paramref name="reason"/>.</summary>
    public static int ExitCodeFor(TurnStopReason reason) => reason switch
    {
        TurnStopReason.Completed => Completed,
        TurnStopReason.ContentFilter => Filtered,
        _ => Incomplete,
    };

    /// <summary>The <c>--json</c> document of a turn that ended.</summary>
    public static string Json(RunReport report, long durationMs, bool showThinking, string? sessionId)
        => Document(error: null, errorKind: null, ReasonOf(report.StopReason ?? TurnStopReason.Completed), report, durationMs, showThinking, sessionId);

    /// <summary>
    /// <see cref="ProviderErrorKind"/> when <paramref name="error"/> (or an exception it wraps) is the provider's failure,
    /// otherwise <see cref="RunErrorKind"/>.
    /// </summary>
    public static string ErrorKindOf(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case AggregateException aggregate:
                    return aggregate.InnerExceptions.Any(e => ErrorKindOf(e) == ProviderErrorKind) ? ProviderErrorKind : RunErrorKind;
                case ContextOverflowException:
                    return RunErrorKind;
                case RateLimitException or BillingException or ProviderResponseException or HttpIOException:
                    return ProviderErrorKind;
                case HttpRequestException http:
                    // No status = no response (connection, TLS); a 4xx other than 408/429 refused what the run asked.
                    return http.StatusCode is not { } status || (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                        ? ProviderErrorKind
                        : RunErrorKind;
            }
        }

        return RunErrorKind;
    }

    /// <summary>
    /// The <c>--json</c> document of a run that failed or was cut short - by <c>--timeout</c>, the caller or an error - with
    /// the work it did before: the text streamed so far and every call that started, a call that never reported back as
    /// <c>unfinished</c>. Without it a timed-out run is only "it did not finish", and nothing it did can be read.
    /// </summary>
    public static string FailedJson(
        string stopReason, string error, string? errorKind, RunReport soFar, long durationMs, bool showThinking, string? sessionId)
        => Document(error, errorKind, stopReason, soFar, durationMs, showThinking, sessionId);

    /// <summary>One record of the <c>--output jsonl</c> stream.</summary>
    public static string Line(object record) => JsonSerializer.Serialize(record, LineOptions);

    /// <summary>The last <c>jsonl</c> record of a turn that ended - the document's verdict and counts, without what was streamed.</summary>
    public static string DoneLine(RunReport report, long durationMs, string? sessionId)
    {
        var (calls, refused, failed) = CountsOf(report);
        return Line(new
        {
            type = "done",
            session_id = sessionId,
            stop_reason = ReasonOf(report.StopReason ?? TurnStopReason.Completed),
            duration_ms = durationMs,
            tool_calls = calls,
            refused_tool_calls = refused,
            failed_tool_calls = failed,
            usage = UsageOf(report),
        });
    }

    /// <summary>
    /// The last <c>jsonl</c> record of a run that failed, was cut short, or did not start - with what the model requests it
    /// made had used, when it made any that reported it.
    /// </summary>
    public static string ErrorLine(string stopReason, string error, string? errorKind, string? sessionId, RunReport? soFar = null)
        => Line(new { type = "error", error, error_kind = errorKind, stop_reason = stopReason, session_id = sessionId, usage = soFar is null ? null : UsageOf(soFar) });

    private static (int Calls, int Refused, int Failed) CountsOf(RunReport report) => (
        report.ToolCalls.Count,
        report.ToolCalls.Count(c => c.RefusalKind is not null),
        report.ToolCalls.Count(c => c.Success == false && c.RefusalKind is null));

    private static UsageRecord? UsageOf(RunReport report) => report.Usage is { } usage
        ? new UsageRecord(usage.InputTokens, usage.OutputTokens, usage.TotalTokens, usage.CachedInputTokens, usage.CacheWriteInputTokens)
        : null;

    // The two parts of the input are absent, not zero, when the provider does not report them.
    private sealed record UsageRecord(
        [property: JsonPropertyName("input_tokens")] long InputTokens,
        [property: JsonPropertyName("output_tokens")] long OutputTokens,
        [property: JsonPropertyName("total_tokens")] long TotalTokens,
        [property: JsonPropertyName("cached_input_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CachedInputTokens,
        [property: JsonPropertyName("cache_write_input_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CacheWriteInputTokens);

    private static string Document(string? error, string? errorKind, string stopReason, RunReport report, long durationMs, bool showThinking, string? sessionId)
    {
        var (total, refused, failed) = CountsOf(report);
        var unfinished = report.Unfinished ?? [];
        var calls = report.ToolCalls;
        return JsonSerializer.Serialize(new
        {
            error,
            error_kind = errorKind,
            content = report.Content,
            stop_reason = stopReason,
            duration_ms = durationMs,
            tool_calls = total,
            refused_tool_calls = refused,
            failed_tool_calls = failed,
            // In call order, so a reader can see which call a guard refused and what it said — a `tool_terminated` run is
            // otherwise only a count. Arguments are cut to CallTextLimit (a write's content can be the whole file); a tool's
            // own result is left out, a refusal's message kept.
            calls = calls.Select(c => new
            {
                tool = c.ToolName,
                outcome = c.CallId is { } id && unfinished.Contains(id) ? "unfinished" : OutcomeOf(c),
                refusal_kind = RefusalKindOf(c),
                arguments = Cut(c.Arguments),
                refusal = c.RefusalKind is not null ? Cut(c.Result) : null,
            }),
            thinking = showThinking && report.ThinkingContent is not null ? new
            {
                content = report.ThinkingContent.Content,
                token_count = report.ThinkingContent.TokenCount
            } : null,
            usage = UsageOf(report),
            session_id = sessionId,
        }, JsonOptions);
    }

    /// <summary><c>ok</c>, <c>failed</c>, <c>refused</c>, or <c>unknown</c> when the invoker did not report one.</summary>
    private static string OutcomeOf(ToolCallResult call) =>
        call.RefusalKind is not null ? "refused" : call.Success switch { true => "ok", false => "failed", null => "unknown" };

    /// <summary>The <c>refusal_kind</c> of a call that was refused, <c>null</c> for one that ran.</summary>
    public static string? RefusalKindOf(ToolCallResult call) =>
        call.RefusalKind is { } kind ? JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()) : null;

    private static string Cut(string text) => text.Length <= CallTextLimit ? text : string.Concat(text.AsSpan(0, CallTextLimit), "…");

    /// <summary>The <c>--json</c> document of a run that did not produce a turn (an error, or the timeout).</summary>
    public static string FailureJson(string stopReason, string error, long durationMs, string? sessionId = null, string? errorKind = null) => JsonSerializer.Serialize(new
    {
        error,
        error_kind = errorKind ?? (stopReason == ErrorReason ? RunErrorKind : null),
        stop_reason = stopReason,
        duration_ms = durationMs,
        session_id = sessionId,
    }, JsonOptions);
}
