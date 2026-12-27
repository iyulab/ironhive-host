using System.Text.Json.Serialization;

namespace IronHive.Host.Session;

/// <summary>
/// Base class for JSONL transcript entries.
/// Compatible with Claude Code transcript format.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionStartEntry), "session_start")]
[JsonDerivedType(typeof(SessionEndEntry), "session_end")]
[JsonDerivedType(typeof(SessionResumeEntry), "session_resume")]
[JsonDerivedType(typeof(UserMessageEntry), "user_message")]
[JsonDerivedType(typeof(MessageAcceptedEntry), "message_accepted")]
[JsonDerivedType(typeof(MessageStartedEntry), "message_started")]
[JsonDerivedType(typeof(AssistantMessageEntry), "assistant_message")]
[JsonDerivedType(typeof(ToolUseEntry), "tool_use")]
[JsonDerivedType(typeof(ToolResultEntry), "tool_result")]
[JsonDerivedType(typeof(ApprovalWaitEntry), "approval_wait")]
[JsonDerivedType(typeof(ApprovalClosedEntry), "approval_closed")]
[JsonDerivedType(typeof(AwaitingInputEntry), "awaiting_input")]
public abstract record TranscriptEntry
{
    /// <summary>
    /// When this entry was recorded.
    /// </summary>
    [JsonPropertyName("timestamp")]
    public required DateTimeOffset Timestamp { get; init; }
}

/// <summary>
/// Session start entry.
/// </summary>
public record SessionStartEntry : TranscriptEntry
{
    /// <summary>
    /// The session ID.
    /// </summary>
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    /// <summary>
    /// The model being used.
    /// </summary>
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    /// <summary>
    /// The project path.
    /// </summary>
    [JsonPropertyName("project_path")]
    public required string ProjectPath { get; init; }

    /// <summary>
    /// The current working directory.
    /// </summary>
    [JsonPropertyName("cwd")]
    public string? Cwd { get; init; }

    /// <summary>
    /// CLI version.
    /// </summary>
    [JsonPropertyName("version")]
    public string? Version { get; init; }
}

/// <summary>
/// Session end entry.
/// </summary>
public record SessionEndEntry : TranscriptEntry
{
    /// <summary>
    /// Reason for session end.
    /// </summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>
/// Session resume entry (when continuing a previous session).
/// </summary>
public record SessionResumeEntry : TranscriptEntry
{
    /// <summary>
    /// The session ID being resumed.
    /// </summary>
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    /// <summary>
    /// Previous session ID if this is a fork.
    /// </summary>
    [JsonPropertyName("forked_from")]
    public string? ForkedFrom { get; init; }
}

/// <summary>
/// User message entry.
/// </summary>
public record UserMessageEntry : TranscriptEntry
{
    /// <summary>
    /// The message content.
    /// </summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>
    /// Set when the engine wrote the message, not the person: the note that tells the model what became of a released or
    /// deferred call. The model reads it as a user message either way.
    /// </summary>
    [JsonPropertyName("outcome")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallOutcome? Outcome { get; init; }

    /// <summary>The id the client gave the message (<see cref="MessageAcceptedEntry.Id"/>); null when it gave none.</summary>
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }
}

/// <summary>
/// A server took a message with an id from its input. It is not part of the conversation: the turn, once it begins, writes a
/// <see cref="MessageStartedEntry"/> and its own <see cref="UserMessageEntry"/> with the same id. Without a
/// <see cref="MessageStartedEntry"/> the message still waits, or the process ended before its turn.
/// </summary>
public record MessageAcceptedEntry : TranscriptEntry
{
    /// <summary>The message's id, as the client sent it.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>The message's text, as the client sent it.</summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }
}

/// <summary>The turn of a <see cref="MessageAcceptedEntry"/> began.</summary>
public record MessageStartedEntry : TranscriptEntry
{
    /// <summary>The message's id, as the client sent it.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

/// <summary>
/// What became of a tool call whose turn went on without it.
/// </summary>
public record CallOutcome
{
    /// <summary>The call (its <see cref="ToolUseEntry.ToolUseId"/>).</summary>
    [JsonPropertyName("call_id")]
    public required string CallId { get; init; }

    /// <summary>The tool name.</summary>
    [JsonPropertyName("tool")]
    public required string Tool { get; init; }

    /// <summary>One of <see cref="IronHive.Host.Protocol.CallOutcomeCodes"/>.</summary>
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    /// <summary>The <see cref="IronHive.Host.Protocol.ToolRefusalCodes"/> value the outcome's live <c>tool_end</c> carried.</summary>
    [JsonPropertyName("refusal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Refusal { get; init; }
}

/// <summary>
/// Assistant message entry.
/// </summary>
public record AssistantMessageEntry : TranscriptEntry
{
    /// <summary>
    /// The message content.
    /// </summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }
}

/// <summary>
/// Tool use entry.
/// </summary>
public record ToolUseEntry : TranscriptEntry
{
    /// <summary>
    /// The tool name.
    /// </summary>
    [JsonPropertyName("tool")]
    public required string Tool { get; init; }

    /// <summary>
    /// The tool input/arguments.
    /// </summary>
    [JsonPropertyName("input")]
    public required object Input { get; init; }

    /// <summary>
    /// Unique ID for this tool use.
    /// </summary>
    [JsonPropertyName("tool_use_id")]
    public required string ToolUseId { get; init; }
}

/// <summary>
/// Tool result entry.
/// </summary>
public record ToolResultEntry : TranscriptEntry
{
    /// <summary>
    /// The tool use ID this result corresponds to.
    /// </summary>
    [JsonPropertyName("tool_use_id")]
    public required string ToolUseId { get; init; }

    /// <summary>
    /// The output from the tool.
    /// </summary>
    [JsonPropertyName("output")]
    public required string Output { get; init; }

    /// <summary>
    /// Whether this is an error result.
    /// </summary>
    [JsonPropertyName("is_error")]
    public bool IsError { get; init; }

    /// <summary>
    /// The refusal the live <c>tool_end</c> carried (<see cref="IronHive.Host.Protocol.ToolRefusalCodes"/>), null for an
    /// ordinary result. Some are given after the tool ran (<c>result_withheld</c>, <c>timed_out</c>, <c>repeated_error</c>,
    /// <c>repeated_result</c>).
    /// </summary>
    [JsonPropertyName("refusal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Refusal { get; init; }
}

/// <summary>
/// A tool call waiting for a human answer: the approval request as it was sent to the client. Written when the request
/// is published, so a process that restarts before the answer can offer it again. Closed by
/// <see cref="ApprovalClosedEntry"/> when the answer (or its timeout) settles the call.
/// </summary>
public record ApprovalWaitEntry : TranscriptEntry
{
    /// <summary>The request id the client answers with.</summary>
    [JsonPropertyName("request_id")]
    public required string RequestId { get; init; }

    /// <summary>The tool call the request is about (its <see cref="ToolUseEntry.ToolUseId"/>).</summary>
    [JsonPropertyName("tool_use_id")]
    public required string ToolUseId { get; init; }

    /// <summary>The tool name.</summary>
    [JsonPropertyName("tool")]
    public required string Tool { get; init; }

    /// <summary>The call's arguments, as sent.</summary>
    [JsonPropertyName("arguments")]
    public System.Text.Json.JsonElement? Arguments { get; init; }

    /// <summary>What the request asks to allow.</summary>
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    /// <summary>The call's primary target (a path, a command, a URL).</summary>
    [JsonPropertyName("target")]
    public string Target { get; init; } = string.Empty;

    /// <summary>The prompt shown to the human.</summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    /// <summary>The risk level, lower case.</summary>
    [JsonPropertyName("level")]
    public string? Level { get; init; }

    /// <summary>
    /// The wait was deferred: the turn went on without the call (its result in the transcript says it awaits approval), and
    /// its answer opens a later turn (<see cref="DeferredApprovalTurn"/>). Not written: <see cref="ISessionManager.GetPendingApprovalsAsync"/>
    /// sets it for an unsettled wait whose call already has a result.
    /// </summary>
    [JsonIgnore]
    public bool Deferred { get; init; }
}

/// <summary>
/// The approval request <see cref="RequestId"/> was settled: answered, rejected or timed out. Its call's result follows
/// as a <see cref="ToolResultEntry"/>.
/// </summary>
public record ApprovalClosedEntry : TranscriptEntry
{
    /// <summary>The request id of the settled <see cref="ApprovalWaitEntry"/>.</summary>
    [JsonPropertyName("request_id")]
    public required string RequestId { get; init; }
}

/// <summary>
/// An MCP tool call that did not finish because a server asked the person something and the person had not answered when the
/// turn went on (<c>mcp.elicitation.deferAfterSeconds</c>): everything needed to send the call again with the answer. Written
/// when the call is released, so a process that restarts before the answer can offer the question again; closed by an
/// <see cref="ApprovalClosedEntry"/> carrying the same <see cref="RequestId"/> when the answer (or its expiry) settles it. The
/// call's own placeholder result is an ordinary <see cref="ToolResultEntry"/>.
/// </summary>
public record AwaitingInputEntry : TranscriptEntry
{
    /// <summary>The id of the <c>elicitation_request</c> the client answers with. <see cref="TranscriptEntry.Timestamp"/> is when it was first sent.</summary>
    [JsonPropertyName("request_id")]
    public required string RequestId { get; init; }

    /// <summary>The tool call the question holds up (its <see cref="ToolUseEntry.ToolUseId"/>).</summary>
    [JsonPropertyName("tool_use_id")]
    public required string ToolUseId { get; init; }

    /// <summary>The MCP plugin (server) the call went to.</summary>
    [JsonPropertyName("plugin")]
    public required string Plugin { get; init; }

    /// <summary>The tool the call runs.</summary>
    [JsonPropertyName("tool")]
    public required string Tool { get; init; }

    /// <summary>The call's arguments exactly as they were sent.</summary>
    [JsonPropertyName("arguments")]
    public System.Text.Json.JsonElement? Arguments { get; init; }

    /// <summary>The server's opaque state to send back with the answer; null when it sent none.</summary>
    [JsonPropertyName("request_state")]
    public string? RequestState { get; init; }

    /// <summary>What the server asked, by the key an answer must carry (each value is the MCP request as JSON).</summary>
    [JsonPropertyName("requests")]
    public required Dictionary<string, System.Text.Json.JsonElement> Requests { get; init; }

    /// <summary>The key of the request the client was asked (the others are answered <c>cancel</c>); null when it could not be told.</summary>
    [JsonPropertyName("asked_key")]
    public string? AskedKey { get; init; }
}
