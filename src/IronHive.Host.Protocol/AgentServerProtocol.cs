using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronHive.Host.Protocol;

// ── Requests (stdin → agent) ────────────────────────────────────────

/// <summary>The base of every message a client sends to the agent server (a user turn, an answer to an approval or elicitation, a cancel, a context update, a session listing or read, a shutdown). The concrete type is chosen by a type discriminator in the JSON.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(UserMessageRequest), "user_message")]
[JsonDerivedType(typeof(HitlResponseRequest), "hitl_response")]
[JsonDerivedType(typeof(ShutdownRequest), "shutdown")]
[JsonDerivedType(typeof(ContextUpdateRequest), "context_update")]
[JsonDerivedType(typeof(CancelRequest), "cancel")]
[JsonDerivedType(typeof(ElicitationResponseRequest), "elicitation_response")]
[JsonDerivedType(typeof(ListSessionsRequest), "list_sessions")]
[JsonDerivedType(typeof(ReadSessionRequest), "read_session")]
[JsonDerivedType(typeof(ToolResultRequest), "tool_result")]
[JsonDerivedType(typeof(ListApprovalsRequest), "list_approvals")]
[JsonDerivedType(typeof(ForgetApprovalsRequest), "forget_approvals")]
public abstract record ServerRequest;

/// <summary>
/// A user turn. <paramref name="Options"/> narrows or tunes this turn only; a request without it runs
/// the agent exactly as configured.
/// </summary>
public record UserMessageRequest(
    string Content,
    string? Model = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TurnOptions? Options = null) : ServerRequest
{
    /// <summary>
    /// The client's own name for this message. With it the server says on its stream what becomes of the message: a
    /// <see cref="UserMessageAcceptedEvent"/> when it is taken from the input, a <see cref="TurnStartedEvent"/> when its turn
    /// begins, and the same id on every <see cref="ErrorEvent"/> of that turn. Without it none of these is written. The server does not compare ids: keep them distinct.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }
}

/// <summary>
/// Per-turn override a client sends with a <see cref="UserMessageRequest"/>. Every field is optional
/// and the merge is field by field: a set field replaces the agent's configured value for this turn
/// only, an unset (<c>null</c>) field keeps the agent's value, and the next request without options
/// is back on the agent's configuration. Nothing here is remembered across turns.
/// </summary>
/// <param name="ToolNames">Names of the tools this turn may use — a subset of the tools registered on
/// the agent. An empty array means no tools this turn. A name that is not registered is rejected with
/// an <see cref="ErrorEvent"/> rather than dropped, so a client cannot believe a turn was restricted
/// when it was not.</param>
/// <param name="ToolMode"><c>auto</c> (the model decides), <c>none</c> (no tool call this turn),
/// <c>require_any</c> (the model must call some tool) or <c>require:&lt;tool name&gt;</c> (it must
/// call that registered tool).</param>
/// <param name="ReasoningEffort"><c>none</c>, <c>low</c>, <c>medium</c>, <c>high</c> or
/// <c>extra_high</c>, for models that expose a reasoning effort.</param>
/// <param name="Temperature">Sampling temperature for this turn.</param>
/// <param name="MaxOutputTokens">Output token cap for this turn.</param>
/// <param name="Instructions">System instructions for this turn, kept apart from the user's text: the client's own
/// directives (an operator's standing instructions, rules it compiled) beside <see cref="UserMessageRequest.Content"/>
/// that may come from someone untrusted. They reach the model as Microsoft.Extensions.AI's
/// <c>ChatOptions.Instructions</c> — the providers send them as system text alongside the agent's system prompt — and
/// are never added to the conversation history, so a later turn without them does not carry them and a guard that reads
/// the user's text does not read them. Send them again with every turn that should have them.</param>
/// <param name="MaxIterations">Cap on the tool rounds (model calls with tools) this turn may use, at least 1. At the cap the
/// turn gets one more model call without tools and ends on its text answer, with <c>stop_reason: step_limit</c>. The agent's
/// configured cap (<c>chatBehavior.maximumIterationsPerRequest</c>, <c>--max-iterations</c>) stays the ceiling: a larger value
/// here does not raise it. A value below 1 is rejected with an <see cref="ErrorEvent"/>.</param>
public record TurnOptions(
    string[]? ToolNames = null,
    string? ToolMode = null,
    string? ReasoningEffort = null,
    float? Temperature = null,
    int? MaxOutputTokens = null,
    string? Instructions = null,
    int? MaxIterations = null)
{
    /// <summary>
    /// Tools this client runs itself, offered to the model for this turn only - a browser page reading its own state, an
    /// IDE applying an edit. The server has no implementation: when the model calls one, the turn ends with
    /// <see cref="StopReasons.AwaitingHostTools"/> (the call arrived as a <see cref="ToolStartEvent"/> with
    /// <see cref="ToolStartEvent.HostRun"/> set) and the client answers with a <see cref="ToolResultRequest"/>. The
    /// declarations belong to the turn and to the continuations its <c>tool_result</c> opens; nothing is remembered for the
    /// next <see cref="UserMessageRequest"/>, so send them again with every turn that should offer them. A name that is
    /// already a tool of the agent, a name the provider cannot carry, or a declaration past the server's bounds is rejected
    /// with an <see cref="ErrorEvent"/> coded <see cref="ErrorCodes.InvalidHostTools"/>, never dropped.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HostToolDeclaration[]? HostTools { get; init; }
}

/// <summary>A tool the client runs itself, as the model should see it (<see cref="TurnOptions.HostTools"/>).</summary>
/// <param name="Name">The tool's name - letters, digits, <c>_</c> and <c>-</c>, as the providers carry them.</param>
/// <param name="Description">What the tool does, for the model.</param>
/// <param name="InputSchema">A JSON Schema object describing the tool's arguments.</param>
public record HostToolDeclaration(string Name, string Description, JsonElement InputSchema);

/// <summary>
/// The client's answer to a turn that ended with <see cref="StopReasons.AwaitingHostTools"/>: one result for <b>every</b>
/// call the turn left pending, in one request (the loop continues only when each call has an answer). It is valid only
/// while such a turn is waiting; otherwise it is refused with <see cref="ErrorCodes.NoPendingHostTools"/>, and a request
/// that misses a pending call or names one that is not pending is refused with <see cref="ErrorCodes.HostResultsMismatch"/>
/// - in both cases the wait stays open. The turn then continues on the same stream and ends with its own
/// <see cref="TurnEndEvent"/>.
/// </summary>
/// <param name="Results">One entry per pending call.</param>
public record ToolResultRequest(IReadOnlyList<HostToolResult> Results) : ServerRequest;

/// <summary>What a client's tool returned for one call.</summary>
/// <param name="CallId">The <see cref="ToolStartEvent.CallId"/> being answered.</param>
/// <param name="Output">The tool's output as text; the model reads it.</param>
/// <param name="IsError">The tool failed; <paramref name="Output"/> says why and the model reads it as a failure.</param>
public record HostToolResult(
    string CallId,
    string Output,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsError = false);

/// <summary>
/// One message of a conversation the client holds and sends with every turn, for a server that keeps no history of its own.
/// The server treats it as untrusted input: it reads text, calls and results only, takes no system content from it, and runs
/// none of the calls it names - a call there is something the model already asked for, answered or answered by this request.
/// </summary>
/// <param name="Role">One of <see cref="HistoryRoles"/>.</param>
/// <param name="Text">What the person wrote (<see cref="HistoryRoles.User"/>) or the model answered
/// (<see cref="HistoryRoles.Assistant"/>).</param>
/// <param name="Calls">The tools the model called in this message (<see cref="HistoryRoles.Assistant"/> only).</param>
/// <param name="Results">The results of the previous assistant message's calls (<see cref="HistoryRoles.Tool"/> only), the
/// same records a <see cref="ToolResultRequest"/> carries.</param>
/// <remarks>The model's reasoning is not carried: a turn read back from a client starts without it.</remarks>
public record HistoryMessage(
    string Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<HistoryCall>? Calls = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<HostToolResult>? Results = null);

/// <summary>A tool call the model made, as a client-held conversation carries it (<see cref="HistoryMessage.Calls"/>).</summary>
/// <param name="CallId">The call's id; a <see cref="HostToolResult"/> answers it by this id.</param>
/// <param name="Tool">The tool's name.</param>
/// <param name="Input">The arguments, a JSON object; omitted when the call took none.</param>
public record HistoryCall(
    string CallId,
    string Tool,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Input = null);

/// <summary>The roles a <see cref="HistoryMessage"/> may take. There is no system role: the server supplies its own.</summary>
public static class HistoryRoles
{
    /// <summary>A message from the person.</summary>
    public const string User = "user";

    /// <summary>A message from the model: its text, its tool calls, or both.</summary>
    public const string Assistant = "assistant";

    /// <summary>The results of the previous assistant message's calls.</summary>
    public const string Tool = "tool";
}

/// <summary>
/// A client's answer to a <see cref="HitlRequestEvent"/>.
/// </summary>
/// <param name="Approved">Run the call.</param>
/// <param name="Reason">Why it was declined; the model reads it.</param>
/// <param name="Id">The <see cref="HitlRequestEvent.Id"/> being answered. Without it the answer resolves the request only
/// when exactly one is waiting.</param>
/// <param name="ModifiedArguments">Arguments to run the call with instead of the model's, when the person edited them.</param>
/// <param name="AlwaysApprove">The person asked to approve this kind of call from now on: what the request's
/// <see cref="HitlRequestEvent.AlwaysCovers"/> named. Without that field nothing is remembered.</param>
/// <param name="ThisCallOnly">The approval covers this one call and nothing else: an approver that decides one act at a time
/// (a classifier or judge model answering for a person) sets it so that a policy wrapped around the approval service does not
/// widen the yes to the calls that follow. Default <see langword="false"/>: what an approval covers is the approver's own
/// policy, as before. Meaningless on a refusal; set together with <paramref name="AlwaysApprove"/> the stricter reading
/// holds.</param>
public record HitlResponseRequest(
    bool Approved,
    string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, JsonElement>? ModifiedArguments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AlwaysApprove = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ThisCallOnly = false) : ServerRequest;

/// <summary>
/// A client's answer to an <see cref="ElicitationRequestEvent"/>.
/// </summary>
/// <param name="Action"><c>accept</c> (the person finished at the URL — the tool call is sent again and completes),
/// <c>decline</c> (the person refused) or <c>cancel</c> (dismissed without a choice). <see cref="ElicitationActions"/>.</param>
/// <param name="Id">The <see cref="ElicitationRequestEvent.Id"/> being answered. Without it the answer resolves the request
/// only when exactly one is waiting.</param>
public record ElicitationResponseRequest(
    string Action,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null) : ServerRequest
{
    /// <summary>
    /// The values the person gave, by field name, for a <see cref="ElicitationRequestEvent.Mode"/> <c>form</c> request answered
    /// with <c>accept</c> - what <see cref="ElicitationRequestEvent.RequestedSchema"/> asked for (strings, numbers, booleans,
    /// arrays of strings for a multi-select), the defaults included. The host checks it against the schema before it reaches the
    /// server: an answer that breaks the schema is refused with an <see cref="ErrorEvent"/> coded
    /// <see cref="ErrorCodes.InvalidElicitationContent"/> and the request keeps waiting, so the person can correct it. Ignored
    /// for a URL-mode request and for <c>decline</c> / <c>cancel</c>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, JsonElement>? Content { get; init; }
}

/// <summary>The <see cref="ElicitationResponseRequest.Action"/> values (MCP elicitation result actions).</summary>
public static class ElicitationActions
{
    /// <summary>The person finished what the URL asked; the server is asked again and the tool call completes.</summary>
    public const string Accept = "accept";

    /// <summary>The person refused; the server hears a decline and the model reads a refusal.</summary>
    public const string Decline = "decline";

    /// <summary>Dismissed without a choice (or not answered in time); the server hears a cancel.</summary>
    public const string Cancel = "cancel";
}

/// <summary>Asks the server to stop reading requests and end the run.</summary>
public record ShutdownRequest() : ServerRequest;

/// <summary>The client's current context: its working path and the items the user has selected. The server keeps the latest one and can put it in front of the next user message.</summary>
public record ContextUpdateRequest(string? WorkingPath, string[]? SelectedItems = null) : ServerRequest;

/// <summary>
/// Requests cancellation of the currently processing message.
/// The session remains alive; subsequent messages are accepted normally.
/// </summary>
public record CancelRequest() : ServerRequest;

// ── Events (agent → stdout) ─────────────────────────────────────────

/// <summary>The base of every event the agent server sends to a client while it handles a request. The concrete type is chosen by a type discriminator in the JSON.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionStartedEvent), "session_started")]
[JsonDerivedType(typeof(TextDeltaEvent), "text_delta")]
[JsonDerivedType(typeof(AddendumEvent), "addendum")]
[JsonDerivedType(typeof(ToolStartEvent), "tool_start")]
[JsonDerivedType(typeof(ToolEndEvent), "tool_end")]
[JsonDerivedType(typeof(HitlRequestEvent), "hitl_request")]
[JsonDerivedType(typeof(TurnEndEvent), "turn_end")]
[JsonDerivedType(typeof(AgentSelectedEvent), "agent_selected")]
[JsonDerivedType(typeof(ErrorEvent), "error")]
[JsonDerivedType(typeof(ThinkingDeltaEvent), "thinking_delta")]
[JsonDerivedType(typeof(PlanCreatedServerEvent), "plan_created")]
[JsonDerivedType(typeof(PlanStepStartedServerEvent), "plan_step_started")]
[JsonDerivedType(typeof(PlanStepCompletedServerEvent), "plan_step_completed")]
[JsonDerivedType(typeof(PlanCompletedServerEvent), "plan_completed")]
[JsonDerivedType(typeof(FallbackServerEvent), "fallback")]
[JsonDerivedType(typeof(ElicitationRequestEvent), "elicitation_request")]
[JsonDerivedType(typeof(SessionListEvent), "session_list")]
[JsonDerivedType(typeof(SessionPageEvent), "session_page")]
[JsonDerivedType(typeof(UserMessageAcceptedEvent), "user_message_accepted")]
[JsonDerivedType(typeof(TurnStartedEvent), "turn_started")]
[JsonDerivedType(typeof(ApprovalListEvent), "approval_list")]
public abstract record ServerEvent;

/// <summary>Announces the id of the session the events that follow belong to.</summary>
public record SessionStartedEvent(string SessionId) : ServerEvent;

/// <summary>
/// A <see cref="UserMessageRequest"/> that carries an id was taken from the input and will get a turn. Written in the order of
/// the input, also while another turn runs, and before any event of its own turn. A message is waiting from this event until
/// its <see cref="TurnStartedEvent"/>, or an <see cref="ErrorEvent"/> coded <see cref="ErrorCodes.NotProcessed"/> with its id.
/// </summary>
/// <param name="Id">The request's <see cref="UserMessageRequest.Id"/>, as sent.</param>
/// <param name="Content">The request's text, as sent (without the context the server puts in front of it).</param>
/// <param name="AcceptedAt">When the server took it.</param>
public record UserMessageAcceptedEvent(string Id, string Content, DateTimeOffset AcceptedAt) : ServerEvent;

/// <summary>
/// The turn of a <see cref="UserMessageRequest"/> that carries an id begins: the events up to the next
/// <see cref="TurnEndEvent"/> belong to it. A turn that is not started by such a message has no such event.
/// </summary>
/// <param name="Id">The request's <see cref="UserMessageRequest.Id"/>, as sent.</param>
public record TurnStartedEvent(string Id) : ServerEvent;

/// <summary>A fragment of the model's reply text; the fragments of a turn are in order.</summary>
public record TextDeltaEvent(string Content) : ServerEvent;

/// <summary>
/// Text a turn observer appended after the turn's output — a note about the turn, not the model's
/// words. Emitted at most once per turn, after the last <see cref="TextDeltaEvent"/> and before
/// <see cref="TurnEndEvent"/>, and only when an observer appended something. It is never part of
/// the conversation history; a client renders it apart from the assistant text (and may leave it
/// out of what it aggregates or persists as the model's answer).
/// </summary>
public record AddendumEvent(string Content) : ServerEvent;

/// <summary>
/// Thinking/reasoning content delta from extended-thinking models.
/// </summary>
public record ThinkingDeltaEvent(string Content) : ServerEvent;

/// <summary>A tool call began: the tool's name, its input when known, and the call id that pairs it with the event that reports its completion.</summary>
public record ToolStartEvent(string Tool, JsonElement? Input = null, string? CallId = null) : ServerEvent
{
    /// <summary>
    /// The call names a tool the client declared (<see cref="TurnOptions.HostTools"/>): the server does not run it, the turn
    /// ends <see cref="StopReasons.AwaitingHostTools"/> and the client answers with a <see cref="ToolResultRequest"/>. Omitted
    /// for a tool the server runs.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HostRun { get; init; }
}

/// <summary>
/// Signals completion of a tool call.
/// <see cref="Output"/> carries the stringified return value (capped at 8 KB); null when the tool returned null/empty.
/// On failure, <see cref="Output"/> carries "{ExceptionType}: {message}".
/// <see cref="CallId"/> matches the corresponding <see cref="ToolStartEvent.CallId"/> for start/end pairing.
/// </summary>
public record ToolEndEvent(string Tool, bool Success, string? Output = null, string? CallId = null) : ServerEvent
{
    /// <summary>
    /// Why the call was refused instead of run (or why its result was withheld), as one of the
    /// <see cref="ToolRefusalCodes"/>; null when the tool ran. <see cref="Success"/> is false whenever this is set, so a
    /// client tells «refused» from «ran and failed» — and a permission denial from a time limit — without reading
    /// <see cref="Output"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Refusal { get; init; }

    /// <summary>
    /// What the tool reported about its own work during this call — items visited, bytes read, why it stopped — keyed by
    /// the tool's own names; null (omitted) when it reported nothing. Values are numbers, booleans or short strings. This
    /// is for the client only: it is never part of <see cref="Output"/> and never sent to the model. Bounded by the agent
    /// (at most 16 keys of at most 64 characters, string values of at most 256 characters; what exceeds a bound is dropped).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, JsonElement>? Stats { get; init; }
}

/// <summary>The values of <see cref="ToolEndEvent.Refusal"/>.</summary>
public static class ToolRefusalCodes
{
    /// <summary>A permission rule denied the call.</summary>
    public const string Denied = "denied";

    /// <summary>The call needed approval and nothing could ask for it.</summary>
    public const string ApprovalUnavailable = "approval_unavailable";

    /// <summary>The approver said no.</summary>
    public const string Rejected = "rejected";

    /// <summary>The tool ran, and a result guard withheld its result from the model.</summary>
    public const string ResultWithheld = "result_withheld";

    /// <summary>The call's arguments could not be parsed, or left out a required parameter, so the tool did not run.</summary>
    public const string InvalidArguments = "invalid_arguments";

    /// <summary>The same call already succeeded several times in a row, so it was not run again.</summary>
    public const string RepeatedCall = "repeated_call";

    /// <summary>The tool failed with the same error several times in a row, and the request was ended.</summary>
    public const string RepeatedError = "repeated_error";

    /// <summary>The call returned a result the model had already received several times, and the request was ended.</summary>
    public const string RepeatedResult = "repeated_result";

    /// <summary>The tool ran past its time limit and was stopped; it produced no result.</summary>
    public const string TimedOut = "timed_out";

    /// <summary>
    /// The call waits for an approval that did not come in time, so the turn went on without it: the tool has not run, its
    /// <see cref="HitlRequestEvent"/> is still open, and when it is answered (or expires) a later turn opens with another
    /// <see cref="ToolEndEvent"/> for the same <see cref="ToolEndEvent.CallId"/> carrying the outcome.
    /// </summary>
    public const string AwaitingApproval = "awaiting_approval";

    /// <summary>
    /// The call waits for a person's answer to an MCP server's question (<see cref="ElicitationRequestEvent"/>) that did not
    /// come in time, so the turn went on without it: the tool has not finished, the question is still open, and when it is
    /// answered (<see cref="ElicitationResponseRequest"/>) - or expires - a later turn opens with another
    /// <see cref="ToolEndEvent"/> for the same <see cref="ToolEndEvent.CallId"/> carrying the outcome. Only with
    /// <c>mcp.elicitation.deferAfterSeconds</c> set.
    /// </summary>
    public const string AwaitingInput = "awaiting_input";

    /// <summary>
    /// The call named a tool the turn did not offer; the model read «not found». A model that keeps calling it is stopped
    /// by the repeated-error guard (<see cref="RepeatedError"/>).
    /// </summary>
    public const string UnknownTool = "unknown_tool";

    /// <summary>
    /// One model round called both a tool the server runs and a tool the client declared
    /// (<see cref="TurnOptions.HostTools"/>), so none of its calls was run - the agent returns such a round whole. The
    /// server closes it with this result for every call of the round and the turn goes on, so the model calls them in
    /// separate rounds.
    /// </summary>
    public const string MixedRound = "mixed_round";
}

/// <summary>
/// A tool call that needs a person's approval before it runs. The call waits; answer with a
/// <see cref="HitlResponseRequest"/> carrying this <see cref="Id"/>. Several requests can wait at once.
/// </summary>
/// <param name="Id">Identifies this request; echo it in the answer.</param>
/// <param name="Action">What the call would do (the verdict's reason, or the tool name).</param>
/// <param name="Target">The call's primary argument (a path, command, url or query), or empty.</param>
/// <param name="Description">The question to show the person.</param>
/// <param name="ToolName">The tool being called.</param>
/// <param name="Arguments">The call's arguments.</param>
/// <param name="CallId">The call's id — the same as the <see cref="ToolStartEvent.CallId"/> of the call it is about.</param>
/// <param name="Level">Risk level: <c>low</c>, <c>medium</c>, <c>high</c> or <c>critical</c>.</param>
/// <param name="DelegatedBy">The delegated agent that asked for the call, when it comes from a delegated run (the session's
/// <c>delegation:</c> agents call their tools through the same approval path); absent for the session's own calls.</param>
public record HitlRequestEvent(
    string Id,
    string Action,
    string Target,
    string Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ToolName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Arguments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CallId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Level = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DelegatedBy = null) : ServerEvent
{
    /// <summary>
    /// What the <b>model</b> proposed for this call - the alternatives it weighed and the one it recommends, or the one question
    /// it would ask - when the model made a proposal in the same step as the call; absent otherwise (a call without one is
    /// byte-for-byte what it was before this property existed). <b>Unlike every other field of this event, nothing verified
    /// it</b>: <see cref="ToolName"/>, <see cref="Arguments"/> and <see cref="Level"/> are what the host checked, this is the
    /// model's own claim, which text planted in a tool result or a fetched document can steer. Show it apart from them and as
    /// <b>plain text</b> - never as markup, never as a link, whatever it contains - and never let it stand in for the answer:
    /// it is information only, it changes no verdict and approves nothing. It is bounded (see <see cref="ModelProposalInfo"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelProposalInfo? ModelProposal { get; init; }

    /// <summary>
    /// What an answer with <see cref="HitlResponseRequest.AlwaysApprove"/> would cover, as the end of "always approve ..." -
    /// for example "this tool for files in /work/notes". Later calls it covers run without a request until the server ends or
    /// a <see cref="ForgetApprovalsRequest"/> takes it back. Absent when such an answer would not be remembered: do not offer
    /// it then.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AlwaysCovers { get; init; }

    /// <summary>
    /// What the tool's MCP server says the tool does; absent for a tool that is not an MCP server's or whose server says
    /// nothing. The server's own claim: a reason to look twice, never a reason to allow.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeclaredHintsInfo? DeclaredHints { get; init; }
}

/// <summary>
/// What an MCP server declares about one of its tools (<see cref="HitlRequestEvent.DeclaredHints"/>). A value it did not declare
/// is absent, not the protocol's default.
/// </summary>
/// <param name="ReadOnly">The tool only reads.</param>
/// <param name="Destructive">The tool may delete or overwrite.</param>
/// <param name="Idempotent">Calling it again with the same arguments changes nothing more.</param>
/// <param name="OpenWorld">The tool reaches things outside the server, such as the web.</param>
public record DeclaredHintsInfo(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ReadOnly = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Destructive = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Idempotent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? OpenWorld = null);

/// <summary>
/// What the model proposed for a call that needs approval (<see cref="HitlRequestEvent.ModelProposal"/>): the alternatives it
/// weighed, the one it recommends, or - when it could not recommend - the one question it would put to the person. The
/// model's own claim, not a verified fact; render every string as plain text. The shape is closed: at most 5 options, an
/// option id up to 32 characters, a label up to 80, a rationale up to 400, the question up to 200 (control and formatting
/// characters are already removed).
/// </summary>
/// <param name="Options">The alternatives the model weighed; may be empty when there is only a question.</param>
/// <param name="RecommendedOptionId">The <see cref="ModelProposalOptionInfo.Id"/> of the option the model recommends; absent
/// when it makes no recommendation.</param>
/// <param name="CriterionQuestion">The one question the model would put to the person when it cannot recommend; absent
/// otherwise.</param>
public record ModelProposalInfo(
    IReadOnlyList<ModelProposalOptionInfo> Options,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecommendedOptionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CriterionQuestion = null);

/// <summary>One alternative in a <see cref="ModelProposalInfo"/>.</summary>
/// <param name="Id">A short identifier, unique within the proposal.</param>
/// <param name="Label">A short name for the alternative.</param>
/// <param name="Rationale">Why the model weighed it; may be empty.</param>
public record ModelProposalOptionInfo(string Id, string Label, string Rationale);

/// <summary>
/// An MCP server needs a person before a tool call can finish (the server answered the call with <c>input_required</c>, or sent
/// <c>elicitation/create</c>): in URL mode show <see cref="Message"/> and <see cref="Url"/> to the person; in form mode (only
/// when the host enables it, <c>chatBehavior.elicitationForms</c>) show <see cref="Message"/> and a form built from
/// <see cref="RequestedSchema"/>, with the defaults filled in and the answer open to review before it is sent. Answer with an
/// <see cref="ElicitationResponseRequest"/> carrying this <see cref="Id"/>. The call waits inside its turn; without an answer
/// within the approval timeout it ends as <c>cancel</c>. With <c>mcp.elicitation.deferAfterSeconds</c> set the call is released
/// after that time instead - its <see cref="ToolEndEvent"/> reads <c>awaiting_input</c>, this request stays open past the turn's
/// <see cref="TurnEndEvent"/>, and its answer (a form answer checked against the schema as for a live one) sends the call again
/// and relays a second <see cref="ToolEndEvent"/> for the same call id. A form is never a place for secrets - a server asks for
/// those in URL mode.
/// </summary>
/// <param name="Id">The host's id for this request — echo it in the answer.</param>
/// <param name="Plugin">The MCP server asking (its name in the configuration).</param>
/// <param name="Mode"><c>url</c>, or <c>form</c> when the host has form mode enabled (<see cref="RequestedSchema"/> is then set).</param>
/// <param name="Message">The server's message for the person.</param>
/// <param name="Url">Where the person completes the step (approve, pay, sign in).</param>
/// <param name="ElicitationId">The server's own id for the request, when it gave one.</param>
/// <param name="CallId">The model's id for the tool call this request is about — the <see cref="ToolStartEvent.CallId"/> of its
/// <c>tool_start</c> — when the plugin was running exactly one call; absent when it was running none or several, so a client
/// never has to guess which call a question belongs to.</param>
/// <param name="Tool">The tool of that call, present with <paramref name="CallId"/> (and when the call had no id).</param>
public record ElicitationRequestEvent(
    string Id,
    string Plugin,
    string Mode,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ElicitationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CallId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tool = null) : ServerEvent
{
    /// <summary>
    /// For a <see cref="Mode"/> <c>form</c> request, what the person is asked for: the MCP form schema as the server sent it - a
    /// flat object (<c>type</c>, <c>properties</c>, <c>required</c>) whose properties are strings (with an optional
    /// <c>format</c> of <c>email</c>, <c>uri</c>, <c>date</c> or <c>date-time</c>, <c>minLength</c> / <c>maxLength</c>), numbers
    /// or integers (<c>minimum</c> / <c>maximum</c>), booleans, or single- and multi-select enums (<c>enum</c> or
    /// <c>oneOf</c> / <c>anyOf</c> with <c>const</c> and <c>title</c>), each with an optional <c>title</c>, <c>description</c> and
    /// <c>default</c>. Absent for a URL-mode request.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? RequestedSchema { get; init; }

    /// <summary>
    /// What the <b>model</b> proposed for the call this request holds up (<see cref="CallId"/> / <see cref="Tool"/>) - the same
    /// shape, bounds and rule as <see cref="HitlRequestEvent.ModelProposal"/>: the alternatives it weighed and the one it
    /// recommends, or the one question it would ask, when it made a proposal in the same step as the call. Absent otherwise,
    /// and absent whenever the request cannot be tied to one call. <b>Nothing verified it</b>: the plugin's own
    /// <see cref="Message"/> and <see cref="Url"/> are what the server said, this is the model's claim - show it apart from them
    /// as <b>plain text</b>, never as markup or a link, and never let it stand in for the answer; it approves nothing.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelProposalInfo? ModelProposal { get; init; }
}

/// <summary>The agent chosen for the turn, with how confident the choice was.</summary>
public record AgentSelectedEvent(string AgentName, double Confidence) : ServerEvent;

/// <summary>
/// Signals completion of a turn. <see cref="InputTokens"/>/<see cref="OutputTokens"/>, when
/// present, are summed across every model round-trip within the turn (a single turn commonly
/// makes several via tool-calling) — null when the underlying provider reported no usage data
/// for any round-trip in the turn.
/// </summary>
public record TurnEndEvent(long? InputTokens = null, long? OutputTokens = null) : ServerEvent
{
    /// <summary>
    /// <see cref="InputTokens"/> + <see cref="OutputTokens"/>; null when both are null.
    /// </summary>
    public long? TotalTokens => InputTokens is null && OutputTokens is null
        ? null
        : (InputTokens ?? 0) + (OutputTokens ?? 0);

    /// <summary>
    /// How many of <see cref="InputTokens"/> the provider read from its prompt cache; null when it reported none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CachedInputTokens { get; init; }

    /// <summary>
    /// How many of <see cref="InputTokens"/> the provider wrote to its prompt cache; null when it reported none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CacheWriteInputTokens { get; init; }

    /// <summary>
    /// Why the turn ended, when it ended without an error — one of the <see cref="StopReasons"/>: <c>completed</c>,
    /// <c>output_limit</c>, <c>content_filter</c>, <c>tool_terminated</c>, <c>awaiting_host_tools</c>, <c>step_limit</c>, or
    /// <c>cancelled</c> when the client cancelled it (<see cref="CancelRequest"/>). Null when the turn failed (an
    /// <see cref="ErrorEvent"/> before this event says why — a timeout is a failure, not a cancellation), or the turn produced
    /// no record.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StopReason { get; init; }

    /// <summary>Wall-clock time of the turn in milliseconds, from its first event to this one; null when unknown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? DurationMs { get; init; }

    /// <summary>
    /// The turn's cost in US dollars, each model round-trip priced at the model's catalog rates (cached input at the
    /// cache-read rate); null when the model has no price in the catalog or the provider reported no usage.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? CostUsd { get; init; }
}

/// <summary>
/// The values of <see cref="TurnEndEvent.StopReason"/>, and of <c>stop_reason</c> in what <c>ironhive run</c> writes
/// (<see cref="RunDoneRecord.StopReason"/>, <see cref="RunErrorRecord.StopReason"/>, <see cref="RunDocument.StopReason"/>).
/// </summary>
public static class StopReasons
{
    /// <summary>The model finished its answer.</summary>
    public const string Completed = "completed";

    /// <summary>The answer was cut off at the output token limit.</summary>
    public const string OutputLimit = "output_limit";

    /// <summary>The provider's content filter stopped the answer.</summary>
    public const string ContentFilter = "content_filter";

    /// <summary>A tool ended the turn.</summary>
    public const string ToolTerminated = "tool_terminated";

    /// <summary>The model called tools the client runs; the turn waits for their results.</summary>
    public const string AwaitingHostTools = "awaiting_host_tools";

    /// <summary>The turn reached its step limit.</summary>
    public const string StepLimit = "step_limit";

    /// <summary>
    /// The turn reached its step limit and was closed by a wrap-up request (the agent's <c>WrapUpAtStepLimit</c>): the
    /// model answered once more with only the finishing tools offered.
    /// </summary>
    public const string WrappedUp = "wrapped_up";

    /// <summary>The client cancelled the turn (<see cref="CancelRequest"/>).</summary>
    public const string Cancelled = "cancelled";

    /// <summary>
    /// The server stopped (a <see cref="ShutdownRequest"/> or the end of the input) while the turn waited for an approval:
    /// the wait is kept in the session, and a server started again with the same session offers it again and finishes the
    /// turn.
    /// </summary>
    public const string Suspended = "suspended";

    /// <summary><c>ironhive run</c> passed its <c>--timeout</c>. A server's turn does not end with it.</summary>
    public const string Timeout = "timeout";

    /// <summary>
    /// <c>ironhive run</c> failed or did not start; <see cref="RunErrorKinds"/> says whose failure it was. A server's turn does
    /// not end with it: it sends an <see cref="ErrorEvent"/>.
    /// </summary>
    public const string Error = "error";
}

/// <summary>
/// A turn failed, or a request could not be read. <see cref="Message"/> is for people and may be reworded at any release;
/// <see cref="Code"/> is for code to branch on. An error that answers a request carrying an <c>id</c> (a
/// <see cref="ListSessionsRequest"/> or <see cref="ReadSessionRequest"/>) echoes it in <see cref="Id"/>, as the successful
/// answer does, and so does an error of the turn a <see cref="UserMessageRequest"/> with an id started. A failure of any other
/// turn, or of a line that could not be read, has none.
/// </summary>
public record ErrorEvent(string Message) : ServerEvent
{
    /// <summary>The <c>id</c> of the request this error answers; null for an error that answers no request with an id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    /// <summary>
    /// The class of the failure, as one of the <see cref="ErrorCodes"/> — or a value of the producer's own when it is not one
    /// of them. Null when the producer did not classify it (an older producer, or a host-written event without a code).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }
}

/// <summary>
/// The values of <see cref="ErrorEvent.Code"/>. A turn's ending that is not a failure — a step limit, an output limit, a
/// client's cancel — is a <see cref="TurnEndEvent.StopReason"/>, not an error code.
/// </summary>
public static class ErrorCodes
{
    /// <summary>The request did not fit the model's context window. A smaller request can succeed.</summary>
    public const string ContextLimit = "context_limit";

    /// <summary>The provider asked the caller to slow down. Waiting clears it.</summary>
    public const string RateLimit = "rate_limit";

    /// <summary>The account behind the credential cannot pay for the request. Waiting does not clear it.</summary>
    public const string Billing = "billing";

    /// <summary>The provider refused the credential.</summary>
    public const string Auth = "auth";

    /// <summary>The provider could not be reached, or failed in a way a retry can clear.</summary>
    public const string Network = "network";

    /// <summary>A time limit passed — the turn's own, or a provider call's or stream's — before the turn finished.</summary>
    public const string Timeout = "timeout";

    /// <summary>
    /// The request was refused as invalid, and sending it again fails the same way (for example an unknown model, or an
    /// argument the provider does not accept).
    /// </summary>
    public const string RequestRejected = "request_rejected";

    /// <summary>A tool failed in a way that ended the turn.</summary>
    public const string ToolExecution = "tool_execution";

    /// <summary>A file-system operation failed.</summary>
    public const string FileSystem = "file_system";

    /// <summary>The producer failed internally.</summary>
    public const string Internal = "internal";

    /// <summary>
    /// The server could not start its loop (no provider configured, a provider that fails to initialise, a model that cannot be
    /// listed), so it ends. It is the only event such a process writes, and the process exits with a non-zero code; starting it
    /// again fails the same way until the configuration changes.
    /// </summary>
    public const string StartFailed = "start_failed";

    /// <summary>The producer could not classify the failure.</summary>
    public const string Unknown = "unknown";

    /// <summary>A request line could not be read; it was skipped and the server kept running.</summary>
    public const string UnreadableRequest = "unreadable_request";

    /// <summary>
    /// An <see cref="ElicitationResponseRequest"/> accepted a form with <see cref="ElicitationResponseRequest.Content"/> that
    /// does not satisfy the request's schema (a required field missing, a value of the wrong type, outside its list or range).
    /// The answer was dropped and the question is still open: correct it and answer again.
    /// </summary>
    public const string InvalidElicitationContent = "invalid_elicitation_content";

    /// <summary>
    /// The server stopped before this message's turn started, while an earlier turn was suspended
    /// (<see cref="StopReasons.Suspended"/>); nothing of the message was recorded. Send it again once the server runs.
    /// </summary>
    public const string NotProcessed = "not_processed";

    /// <summary>
    /// A <see cref="ReadSessionRequest"/> named a session the server has no record of. Asking again with the same id fails
    /// the same way; list the sessions to see which exist.
    /// </summary>
    public const string SessionNotFound = "session_not_found";

    /// <summary>
    /// The request is valid but this server cannot serve it (for example a session read when no session store is attached).
    /// </summary>
    public const string NotSupported = "not_supported";

    /// <summary>
    /// A <see cref="ToolResultRequest"/> arrived while no turn waits for host tools (none ended
    /// <see cref="StopReasons.AwaitingHostTools"/>, or its results were already given). Nothing changed.
    /// </summary>
    public const string NoPendingHostTools = "no_pending_host_tools";

    /// <summary>
    /// A <see cref="ToolResultRequest"/> did not answer exactly the calls the waiting turn left pending: one is missing, one
    /// is repeated, or one names a call that is not pending. The message lists the ids; the wait is still open, so answer
    /// again with every pending call.
    /// </summary>
    public const string HostResultsMismatch = "host_results_mismatch";

    /// <summary>
    /// A <see cref="UserMessageRequest"/> arrived while a turn waits for host tools: the conversation ends on calls nobody
    /// answered, and a model request would be refused by the provider. Answer them with a <see cref="ToolResultRequest"/> (or
    /// send a <see cref="CancelRequest"/>, which closes them as failed) and send the message again.
    /// </summary>
    public const string HostToolsPending = "host_tools_pending";

    /// <summary>
    /// <see cref="TurnOptions.HostTools"/> was refused: a name that is already a tool of the agent, a name the providers cannot
    /// carry, a repeated name, or a declaration past the server's bounds. The turn did not start.
    /// </summary>
    public const string InvalidHostTools = "invalid_host_tools";

    /// <summary>
    /// A conversation the client holds (<see cref="HistoryMessage"/>) was refused: a role other than user, assistant and tool;
    /// a call without exactly one result, or a result without its call; calls left open that the request does not answer
    /// exactly; or a bound passed. The turn did not start, and nothing in the history ran.
    /// </summary>
    public const string InvalidHistory = "invalid_history";
}

/// <summary>
/// LLM provider retry / fallback / exhaustion notice.
/// Kind: "retry" | "fallback" | "exhausted".
/// Category: "transient" | "rate_limit" | "auth" | "fatal".
/// </summary>
public sealed record FallbackServerEvent(
    string Kind,
    int ProviderIndex,
    int TotalProviders,
    string Category,
    string Message,
    int Attempt = 0,
    int MaxAttempts = 0) : ServerEvent;

/// <summary>A plan was made for the turn. <paramref name="StepDescriptions"/> lists its steps in order.</summary>
/// <param name="PlanId">Identifies the plan in the step events that follow.</param>
/// <param name="StepCount">The number of steps.</param>
/// <param name="StepDescriptions">Each step's description, in plan order; step <c>n</c> is at position <c>n - 1</c>.</param>
public record PlanCreatedServerEvent(string PlanId, int StepCount, string[] StepDescriptions) : ServerEvent;

/// <summary>A plan step started.</summary>
/// <param name="PlanId">The plan, as in <see cref="PlanCreatedServerEvent"/>.</param>
/// <param name="StepIndex">The step's 1-based number (<c>PlanStep.Index</c>): its position in the last
/// <see cref="PlanCreatedServerEvent.StepDescriptions"/> plus one. Unique within the plan.</param>
/// <param name="Description">The step's description.</param>
public record PlanStepStartedServerEvent(string PlanId, int StepIndex, string Description) : ServerEvent;

/// <summary>A plan step finished.</summary>
/// <param name="PlanId">The plan, as in <see cref="PlanCreatedServerEvent"/>.</param>
/// <param name="StepIndex">The step's 1-based number, as in <see cref="PlanStepStartedServerEvent.StepIndex"/>.</param>
/// <param name="Success">Whether the step succeeded.</param>
/// <param name="Summary">A short account of the step's result, when there is one.</param>
public record PlanStepCompletedServerEvent(string PlanId, int StepIndex, bool Success, string? Summary) : ServerEvent;

/// <summary>The plan finished.</summary>
/// <param name="PlanId">The plan, as in <see cref="PlanCreatedServerEvent"/>.</param>
/// <param name="Success">Whether the plan succeeded.</param>
/// <param name="Summary">A short account of the run.</param>
public record PlanCompletedServerEvent(string PlanId, bool Success, string Summary) : ServerEvent;

// ── What is always approved (answered while a turn runs) ──

/// <summary>Asks what is always approved now. Answered with an <see cref="ApprovalListEvent"/>.</summary>
/// <param name="Id">Echoed in the answer. Optional.</param>
public record ListApprovalsRequest([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null) : ServerRequest;

/// <summary>
/// Takes back what an "always approve" answer allowed; the next call that needs it sends a <see cref="HitlRequestEvent"/>
/// again. Answered with an <see cref="ApprovalListEvent"/> of what is left. A key that is not there changes nothing.
/// </summary>
/// <param name="Keys">The <see cref="RememberedApprovalItem.Key"/>s to take back, or null for all of them.</param>
/// <param name="Id">Echoed in the answer. Optional.</param>
public record ForgetApprovalsRequest(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Keys = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null) : ServerRequest;

/// <summary>What is always approved now, oldest first.</summary>
/// <param name="Id">The request's id, as sent.</param>
/// <param name="Approvals">Empty when every call that needs approval is asked about.</param>
public record ApprovalListEvent(string? Id, IReadOnlyList<RememberedApprovalItem> Approvals) : ServerEvent;

/// <summary>One thing that is always approved.</summary>
/// <param name="Key">What <see cref="ForgetApprovalsRequest.Keys"/> takes; not for display.</param>
/// <param name="Label">What it is, for a person. It can hold text the model wrote (a command): show it as plain text.</param>
/// <param name="AllowedAt">When it was allowed.</param>
public record RememberedApprovalItem(string Key, string Label, DateTimeOffset AllowedAt);

// ── Reading stored sessions (read-only; answered while a turn runs) ──

/// <summary>
/// Asks for the stored sessions, newest first — what a client shows as «earlier conversations». Read-only: it changes
/// nothing and does not wait for or disturb a running turn. Answered with a <see cref="SessionListEvent"/> carrying the same
/// <paramref name="Id"/>.
/// </summary>
/// <param name="Id">Echoed in the answer, so a client with several requests in flight pairs them. Optional.</param>
/// <param name="ProjectPath">The project whose sessions to list; null lists the server's own project.</param>
/// <param name="Limit">At most this many sessions in the page (1–100); null is 20.</param>
/// <param name="Cursor">The <see cref="SessionListEvent.NextCursor"/> of the previous page; null starts at the newest.</param>
public record ListSessionsRequest(string? Id = null, string? ProjectPath = null, int? Limit = null, string? Cursor = null) : ServerRequest;

/// <summary>
/// Asks for one stored session's conversation, oldest entry first. Read-only, like <see cref="ListSessionsRequest"/>.
/// Answered with a <see cref="SessionPageEvent"/>, or an <see cref="ErrorEvent"/> coded
/// <see cref="ErrorCodes.SessionNotFound"/> when the session does not exist.
/// </summary>
/// <param name="SessionId">The <see cref="SessionSummaryItem.Id"/> to read.</param>
/// <param name="Id">Echoed in the answer. Optional.</param>
/// <param name="Cursor">The <see cref="SessionPageEvent.NextCursor"/> of the previous page; null starts at the first entry.</param>
/// <param name="Limit">At most this many entries in the page (1–500); null is 100.</param>
public record ReadSessionRequest(string SessionId, string? Id = null, string? Cursor = null, int? Limit = null) : ServerRequest;

/// <summary>One page of stored sessions.</summary>
/// <param name="Id">The request's <see cref="ListSessionsRequest.Id"/>, as sent.</param>
/// <param name="Sessions">Newest first.</param>
/// <param name="NextCursor">Pass it as <see cref="ListSessionsRequest.Cursor"/> for the next page; null when this was the last.</param>
public record SessionListEvent(string? Id, IReadOnlyList<SessionSummaryItem> Sessions, string? NextCursor) : ServerEvent;

/// <summary>A stored session, as a list shows it.</summary>
/// <param name="Id">The session id (what <c>--session-id</c> takes to continue it).</param>
/// <param name="StartedAt">When the session was created.</param>
/// <param name="LastActiveAt">When it last had activity.</param>
/// <param name="Status"><c>active</c>, <c>ended</c>, <c>error</c> or <c>forked</c>.</param>
/// <param name="Model">The model the session ran with.</param>
/// <param name="MessageCount">How many conversation messages it holds.</param>
/// <param name="Preview">A short text to show in place of a title — the opening of the first user message; null when none.</param>
public record SessionSummaryItem(
    string Id, DateTimeOffset StartedAt, DateTimeOffset LastActiveAt, string Status, string Model, int MessageCount, string? Preview);

/// <summary>One page of a stored session's conversation.</summary>
/// <param name="Id">The request's <see cref="ReadSessionRequest.Id"/>, as sent.</param>
/// <param name="SessionId">The session read.</param>
/// <param name="Entries">In the order they happened.</param>
/// <param name="NextCursor">Pass it as <see cref="ReadSessionRequest.Cursor"/> for the next page; null when this was the last.
/// A session that is still being written can have more entries by then.</param>
public record SessionPageEvent(string? Id, string SessionId, IReadOnlyList<SessionEntryItem> Entries, string? NextCursor) : ServerEvent;

/// <summary>
/// One thing in a stored conversation. <paramref name="Kind"/> is <c>user</c> or <c>assistant</c> (<paramref name="Text"/>),
/// <c>tool_use</c> (<paramref name="Tool"/>, <paramref name="Input"/>, <paramref name="CallId"/>), <c>tool_result</c>
/// (<paramref name="CallId"/>, <paramref name="Text"/>, <paramref name="IsError"/>, <paramref name="Refusal"/>) or
/// <c>call_outcome</c> (<paramref name="CallId"/>, <paramref name="Tool"/>, <paramref name="Outcome"/>,
/// <paramref name="Refusal"/>, <paramref name="Text"/>), or <c>accepted</c> (<c>Id</c>, <paramref name="Text"/>, <c>Started</c>). The shape is this protocol's own; the stored transcript format behind it can change without
/// changing it.
/// <para><c>Refusal</c> is the <see cref="ToolRefusalCodes"/> value the live <c>tool_end</c> carried, null for an ordinary
/// result; some are given after the tool ran (<c>result_withheld</c>, <c>timed_out</c>). A released call (<c>awaiting_input</c>, <c>awaiting_approval</c>) has not failed: its
/// <c>call_outcome</c> follows once the person answers or the wait expires.</para>
/// <para>A <c>call_outcome</c> is the engine's note to the model about a call its turn went on without - nobody typed it -
/// and <c>Outcome</c> is one of <see cref="CallOutcomeCodes"/>.</para>
/// <para><c>accepted</c> is not part of the conversation: the server took a <see cref="UserMessageRequest"/> with an id. Its turn,
/// once it begins, has its own <c>user</c> entry with the same <c>Id</c>. While <c>Started</c> is false the message waits - or, when
/// no server runs the session, it was never processed; starting the session again does not process it.</para>
/// <para>A turn can hold several <c>assistant</c> entries: each text stands where the model wrote it among its calls. A turn
/// stored by an older server has one, after the calls.</para>
/// </summary>
public record SessionEntryItem(
    string Kind, string? Text = null, string? Tool = null, JsonElement? Input = null, string? CallId = null, bool? IsError = null,
    string? Refusal = null, string? Outcome = null)
{
    /// <summary>
    /// When the server recorded the entry; null from a server that does not say. A call is recorded when its result arrives (or
    /// when its approval is asked for), and a text when the call after it is recorded or the turn ends.
    /// </summary>
    public DateTimeOffset? RecordedAt { get; init; }

    /// <summary>On <c>user</c> and <c>accepted</c>: the <see cref="UserMessageRequest.Id"/> of the message; null when it had none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    /// <summary>On <c>accepted</c>: whether the message's turn has begun. A turn that was refused before it reached the model has
    /// begun and has no <c>user</c> entry.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Started { get; init; }
}

/// <summary>The values of <see cref="SessionEntryItem.Outcome"/>.</summary>
public static class CallOutcomeCodes
{
    /// <summary>The call ran to its end.</summary>
    public const string Finished = "finished";

    /// <summary>The call ran and reported a failure.</summary>
    public const string Failed = "failed";

    /// <summary>The call did not run: refused, rejected, its approval expired, or its tool was not there.</summary>
    public const string NotRun = "not_run";

    /// <summary>
    /// Whether the call did anything is not known: it was cancelled, lost on the way or stopped at a time limit, or its server
    /// asked the person something and never reported completing it.
    /// </summary>
    public const string Unconfirmed = "unconfirmed";

    /// <summary>The approved call started and now waits for the person's answer to a server's question.</summary>
    public const string AwaitingInput = "awaiting_input";
}
