using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronHive.Host.Protocol;

// What `ironhive run --output jsonl` and `--output json` write. The CLI writes these types and a program that starts it
// reads the same ones, so a key or a value has one definition.

/// <summary>
/// One line of <c>ironhive run --output jsonl</c>. Read it with <see cref="RunOutput.ReadLine"/>: a run ends with a
/// <see cref="RunDoneRecord"/> or a <see cref="RunErrorRecord"/>, and a kind this version does not know arrives as a
/// <see cref="RunUnknownRecord"/>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RunStartRecord), RunStartRecord.TypeName)]
[JsonDerivedType(typeof(RunThinkingRecord), RunThinkingRecord.TypeName)]
[JsonDerivedType(typeof(RunTextRecord), RunTextRecord.TypeName)]
[JsonDerivedType(typeof(RunAddendumRecord), RunAddendumRecord.TypeName)]
[JsonDerivedType(typeof(RunToolCallRecord), RunToolCallRecord.TypeName)]
[JsonDerivedType(typeof(RunToolResultRecord), RunToolResultRecord.TypeName)]
[JsonDerivedType(typeof(RunDoneRecord), RunDoneRecord.TypeName)]
[JsonDerivedType(typeof(RunErrorRecord), RunErrorRecord.TypeName)]
public abstract record RunRecord;

/// <summary>The run is about to send its prompt. Missing when the run could not start.</summary>
/// <param name="SessionId">The session the turn is recorded in, or null when none is.</param>
public sealed record RunStartRecord(
    [property: JsonPropertyName("session_id")] string? SessionId) : RunRecord
{
    internal const string TypeName = "start";
}

/// <summary>A piece of the model's thinking. Only with <c>--show-thinking</c>.</summary>
/// <param name="Content">The piece.</param>
public sealed record RunThinkingRecord(
    [property: JsonPropertyName("content")] string Content) : RunRecord
{
    internal const string TypeName = "thinking";
}

/// <summary>A piece of the model's answer.</summary>
/// <param name="Content">The piece; the answer is all of them joined.</param>
public sealed record RunTextRecord(
    [property: JsonPropertyName("content")] string Content) : RunRecord
{
    internal const string TypeName = "text";
}

/// <summary>A host observer's note on the turn, apart from the model's text.</summary>
/// <param name="Content">The note.</param>
public sealed record RunAddendumRecord(
    [property: JsonPropertyName("content")] string Content) : RunRecord
{
    internal const string TypeName = "addendum";
}

/// <summary>The model called a tool.</summary>
/// <param name="Id">The call's id; its <see cref="RunToolResultRecord"/> carries the same.</param>
/// <param name="Name">The tool.</param>
/// <param name="Arguments">The arguments as JSON text.</param>
public sealed record RunToolCallRecord(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] string? Arguments) : RunRecord
{
    internal const string TypeName = "tool_call";
}

/// <summary>A tool call ended, or was refused.</summary>
/// <param name="Id">The id of its <see cref="RunToolCallRecord"/>.</param>
/// <param name="Name">The tool.</param>
/// <param name="Success">Whether it succeeded; null when that is not known.</param>
/// <param name="RefusalKind">Why the call was refused, one of the <see cref="ToolRefusalCodes"/>; null for a call that ran.</param>
/// <param name="Result">What the model read as the result.</param>
public sealed record RunToolResultRecord(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("success")] bool? Success,
    [property: JsonPropertyName("refusal_kind")] string? RefusalKind,
    [property: JsonPropertyName("result")] string? Result) : RunRecord
{
    internal const string TypeName = "tool_result";
}

/// <summary>The turn ended, also one that stopped short: read <see cref="StopReason"/>.</summary>
/// <param name="SessionId">The session the turn is recorded in, or null when none is.</param>
/// <param name="StopReason">Why it ended, one of the <see cref="StopReasons"/>; only <see cref="StopReasons.Completed"/> is a finished answer.</param>
/// <param name="DurationMs">How long the run took.</param>
/// <param name="ToolCalls">Calls the model made.</param>
/// <param name="RefusedToolCalls">Of those, the refused ones.</param>
/// <param name="FailedToolCalls">Of those, the ones that ran and failed.</param>
/// <param name="Usage">Tokens used; null when the provider reported none.</param>
public sealed record RunDoneRecord(
    [property: JsonPropertyName("session_id")] string? SessionId,
    [property: JsonPropertyName("stop_reason")] string StopReason,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("tool_calls")] int ToolCalls,
    [property: JsonPropertyName("refused_tool_calls")] int RefusedToolCalls,
    [property: JsonPropertyName("failed_tool_calls")] int FailedToolCalls,
    [property: JsonPropertyName("usage")] RunUsage? Usage) : RunRecord
{
    internal const string TypeName = "done";
}

/// <summary>The run failed, was cut short, or did not start.</summary>
/// <param name="Error">What happened, for a person.</param>
/// <param name="ErrorKind">Whose failure it was, one of the <see cref="RunErrorKinds"/>; null when <see cref="StopReason"/> is not <see cref="StopReasons.Error"/>.</param>
/// <param name="StopReason"><see cref="StopReasons.Error"/>, <see cref="StopReasons.Timeout"/> or <see cref="StopReasons.Cancelled"/>.</param>
/// <param name="SessionId">The session the turn is recorded in, or null when none is.</param>
/// <param name="Usage">Tokens the requests made before the end used; null when none reported any.</param>
public sealed record RunErrorRecord(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("error_kind")] string? ErrorKind,
    [property: JsonPropertyName("stop_reason")] string StopReason,
    [property: JsonPropertyName("session_id")] string? SessionId,
    [property: JsonPropertyName("usage")] RunUsage? Usage) : RunRecord
{
    internal const string TypeName = "error";
}

/// <summary>A record of a kind this version does not know, written by a newer <c>ironhive</c>. Skip it, or read <see cref="Json"/>.</summary>
/// <param name="Type">The record's <c>type</c>.</param>
/// <param name="Json">The whole record.</param>
public sealed record RunUnknownRecord(string Type, JsonElement Json) : RunRecord;

/// <summary>
/// The document <c>ironhive run --output json</c> writes. A run that did not start writes only the error, its kind, the stop
/// reason, the duration and the session id; the rest then reads as empty.
/// </summary>
public sealed record RunDocument
{
    // The getters supply the empty values: the generated reader sets every property, a missing one to null.

    /// <summary>What went wrong, for a person; null when the turn ended.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; init; }

    /// <summary>Whose failure it was, one of the <see cref="RunErrorKinds"/>; null when <see cref="StopReason"/> is not <see cref="StopReasons.Error"/>.</summary>
    [JsonPropertyName("error_kind")]
    public string? ErrorKind { get; init; }

    /// <summary>The answer; for a run cut short, the text so far.</summary>
    [JsonPropertyName("content")]
    public string Content { get => field ?? string.Empty; init; }

    /// <summary>Why the run ended, one of the <see cref="StopReasons"/>; only <see cref="StopReasons.Completed"/> is a finished answer.</summary>
    [JsonPropertyName("stop_reason")]
    public string StopReason { get => field ?? string.Empty; init; }

    /// <summary>How long the run took.</summary>
    [JsonPropertyName("duration_ms")]
    public long DurationMs { get; init; }

    /// <summary>Calls the model made.</summary>
    [JsonPropertyName("tool_calls")]
    public int ToolCalls { get; init; }

    /// <summary>Of <see cref="ToolCalls"/>, the refused ones.</summary>
    [JsonPropertyName("refused_tool_calls")]
    public int RefusedToolCalls { get; init; }

    /// <summary>Of <see cref="ToolCalls"/>, the ones that ran and failed.</summary>
    [JsonPropertyName("failed_tool_calls")]
    public int FailedToolCalls { get; init; }

    /// <summary>The calls in order.</summary>
    [JsonPropertyName("calls")]
    public IReadOnlyList<RunCall> Calls { get => field ?? []; init; }

    /// <summary>The model's thinking; null without <c>--show-thinking</c> or when there was none.</summary>
    [JsonPropertyName("thinking")]
    public RunThinking? Thinking { get; init; }

    /// <summary>Tokens used; null when the provider reported none.</summary>
    [JsonPropertyName("usage")]
    public RunUsage? Usage { get; init; }

    /// <summary>The session the turn is recorded in, or null when none is.</summary>
    [JsonPropertyName("session_id")]
    public string? SessionId { get; init; }
}

/// <summary>One call of a <see cref="RunDocument"/>.</summary>
/// <param name="Tool">The tool.</param>
/// <param name="Outcome">How it ended, one of the <see cref="RunCallOutcomes"/>.</param>
/// <param name="RefusalKind">Why it was refused, one of the <see cref="ToolRefusalCodes"/>; null for a call that ran.</param>
/// <param name="Arguments">The arguments as JSON text, cut when long.</param>
/// <param name="Refusal">What the model read instead of a result, cut when long; null for a call that ran.</param>
public sealed record RunCall(
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("refusal_kind")] string? RefusalKind,
    [property: JsonPropertyName("arguments")] string Arguments,
    [property: JsonPropertyName("refusal")] string? Refusal);

/// <summary>The thinking of a <see cref="RunDocument"/>.</summary>
/// <param name="Content">Its text.</param>
/// <param name="TokenCount">Its tokens; null when not known.</param>
public sealed record RunThinking(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("token_count")] int? TokenCount);

/// <summary>The tokens a run used. The two cache counts are parts of the input, and absent when the provider does not report them.</summary>
/// <param name="InputTokens">Input tokens.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="TotalTokens">Both together.</param>
/// <param name="CachedInputTokens">Of the input, what was read from the prompt cache.</param>
/// <param name="CacheWriteInputTokens">Of the input, what was written to the prompt cache.</param>
public sealed record RunUsage(
    [property: JsonPropertyName("input_tokens")] long InputTokens,
    [property: JsonPropertyName("output_tokens")] long OutputTokens,
    [property: JsonPropertyName("total_tokens")] long TotalTokens,
    [property: JsonPropertyName("cached_input_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CachedInputTokens,
    [property: JsonPropertyName("cache_write_input_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CacheWriteInputTokens);

/// <summary>The values of <see cref="RunErrorRecord.ErrorKind"/> and <see cref="RunDocument.ErrorKind"/>.</summary>
public static class RunErrorKinds
{
    /// <summary>
    /// The model provider failed: no response, a server error, a rate limit or a billing refusal. The same run can succeed later.
    /// </summary>
    public const string Provider = "provider";

    /// <summary>The run itself failed: its configuration, a request the provider refused for what it asked, a defect. Running it again gives the same.</summary>
    public const string Run = "run";
}

/// <summary>The values of <see cref="RunCall.Outcome"/>.</summary>
public static class RunCallOutcomes
{
    /// <summary>The call ran and succeeded.</summary>
    public const string Ok = "ok";

    /// <summary>The call ran and failed.</summary>
    public const string Failed = "failed";

    /// <summary>The call was refused; <see cref="RunCall.RefusalKind"/> says why.</summary>
    public const string Refused = "refused";

    /// <summary>The call ended and did not say how.</summary>
    public const string Unknown = "unknown";

    /// <summary>The call started and the run ended before it did.</summary>
    public const string Unfinished = "unfinished";
}

/// <summary>Reads and writes what <c>ironhive run</c> prints for a program.</summary>
public static class RunOutput
{
    /// <summary>
    /// Reads one line of <c>--output jsonl</c>. A kind this version does not know is a <see cref="RunUnknownRecord"/>, and a key
    /// it does not know is ignored, so a reader keeps working with a newer <c>ironhive</c>.
    /// </summary>
    /// <param name="line">One line of standard output.</param>
    /// <returns>The record, or null for an empty line.</returns>
    /// <exception cref="JsonException">The line is not a JSON object with a <c>type</c>.</exception>
    public static RunRecord? ReadLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var json = JsonElement.Parse(line);
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A run record is a JSON object with a 'type'.");
        }

        var context = RunJsonContext.Default;
        return type.GetString() switch
        {
            RunStartRecord.TypeName => json.Deserialize(context.RunStartRecord),
            RunThinkingRecord.TypeName => json.Deserialize(context.RunThinkingRecord),
            RunTextRecord.TypeName => json.Deserialize(context.RunTextRecord),
            RunAddendumRecord.TypeName => json.Deserialize(context.RunAddendumRecord),
            RunToolCallRecord.TypeName => json.Deserialize(context.RunToolCallRecord),
            RunToolResultRecord.TypeName => json.Deserialize(context.RunToolResultRecord),
            RunDoneRecord.TypeName => json.Deserialize(context.RunDoneRecord),
            RunErrorRecord.TypeName => json.Deserialize(context.RunErrorRecord),
            var other => new RunUnknownRecord(other!, json),
        };
    }

    /// <summary>Reads the document of <c>--output json</c>, also the short one of a run that did not start.</summary>
    /// <param name="json">All of standard output.</param>
    /// <exception cref="JsonException">The text is not that document.</exception>
    public static RunDocument ReadDocument(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, RunJsonContext.Default.RunDocument)
            ?? throw new JsonException("A run document is a JSON object.");
    }

    /// <summary>One line of <c>--output jsonl</c>, without its line end.</summary>
    /// <param name="record">The record to write.</param>
    public static string WriteLine(RunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record is RunUnknownRecord unknown
            ? JsonSerializer.Serialize(unknown.Json, RunJsonContext.Default.JsonElement)
            : JsonSerializer.Serialize(record, RunJsonContext.Default.RunRecord);
    }

    /// <summary>The document of <c>--output json</c>, indented.</summary>
    /// <param name="document">The document to write.</param>
    public static string WriteDocument(RunDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, RunJsonContext.Indented.RunDocument);
    }
}

[JsonSerializable(typeof(RunRecord))]
[JsonSerializable(typeof(RunDocument))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class RunJsonContext : JsonSerializerContext
{
    public static RunJsonContext Indented { get; } = new(new JsonSerializerOptions { WriteIndented = true });
}
