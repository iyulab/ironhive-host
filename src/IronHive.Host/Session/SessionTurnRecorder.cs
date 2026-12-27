using System.Runtime.CompilerServices;
using System.Text;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using IronHive.Host.Server;

namespace IronHive.Host.Session;

/// <summary>
/// Writes each turn of an agent loop to a session transcript as it happens, so a restarted process that opens the same
/// session (<see cref="ISessionManager.OpenSessionAsync"/>) continues the conversation. The user message is written when
/// the turn starts, each tool call when its result arrives, and the assistant's text where it was written: what came before
/// a call as an entry of its own before that call, the rest when the turn ends. A turn that
/// ends by an error or cancellation keeps what it wrote and is marked as interrupted, so the model that resumes it
/// knows the turn did not finish.
/// </summary>
/// <remarks>
/// As the <see cref="HitlBridge.WaitLog"/> of the session's approval bridge it also writes each call that waits for a
/// human answer, before the request is sent: the call (<see cref="ToolUseEntry"/>) and the request
/// (<see cref="ApprovalWaitEntry"/>). A turn that stops while such a wait is open is suspended, not interrupted - nothing
/// more is written, and a restarted host offers the wait again (<see cref="SuspendedTurnResumer"/>) and finishes the turn.
/// As the <see cref="HitlBridge.AwaitingLog"/> it also writes each MCP call released while its server's question was
/// unanswered (<see cref="AwaitingInputEntry"/>) and closes it with an <see cref="ApprovalClosedEntry"/> when settled.
/// </remarks>
public sealed class SessionTurnRecorder : ITurnRecorder, IApprovalWaitLog, IAwaitingInputLog, IUserMessageLog
{
    /// <summary>
    /// Appended to the assistant text of a turn that did not finish.
    /// </summary>
    public const string InterruptedMarker = "[turn interrupted before it finished]";

    private readonly ISessionManager _sessions;

    // Guards the in-memory state below; the transcript writes themselves are appends
    private readonly Lock _state = new();
    private readonly StringBuilder _turnText = new();

    // Calls whose tool use was written when their approval request was sent; their result is written alone
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);

    // Approval requests sent and not settled yet
    private readonly HashSet<string> _openWaits = new(StringComparer.Ordinal);

    /// <param name="sessions">The session store.</param>
    /// <param name="session">The session the turns belong to.</param>
    public SessionTurnRecorder(ISessionManager sessions, Session session)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        Session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>
    /// The session the turns are written to.
    /// </summary>
    public Session Session { get; }

    /// <summary>
    /// The client's id of the message whose turn is recorded next: it is written with that turn's user message, once. The host
    /// sets it before the turn; null when the message has none.
    /// </summary>
    public string? MessageId { get; set; }

    /// <inheritdoc />
    public Task AcceptedAsync(string id, string content, DateTimeOffset acceptedAt, CancellationToken cancellationToken) =>
        _sessions.SaveMessageAcceptedAsync(
            Session, new MessageAcceptedEntry { Timestamp = acceptedAt, Id = id, Content = content }, cancellationToken);

    /// <inheritdoc />
    public Task StartedAsync(string id, CancellationToken cancellationToken) =>
        _sessions.SaveMessageStartedAsync(Session, id, cancellationToken);

    private Task WriteUserMessageAsync(string userPrompt, CancellationToken cancellationToken)
    {
        var id = MessageId;
        MessageId = null;
        return id is null
            ? _sessions.SaveUserMessageAsync(Session, userPrompt, cancellationToken)
            : _sessions.SaveUserMessageAsync(Session, userPrompt, id, cancellationToken);
    }

    /// <summary>
    /// Passes a streaming turn through unchanged while writing it to the session.
    /// </summary>
    /// <param name="userPrompt">The message the turn answers, as the model received it.</param>
    /// <param name="chunks">The turn's stream.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async IAsyncEnumerable<AgentResponseChunk> RecordAsync(
        string userPrompt,
        IAsyncEnumerable<AgentResponseChunk> chunks,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userPrompt);
        ArgumentNullException.ThrowIfNull(chunks);

        await WriteUserMessageAsync(userPrompt, cancellationToken);
        await foreach (var chunk in RecordTurnAsync(chunks, cancellationToken))
        {
            yield return chunk;
        }
    }

    /// <summary>
    /// Passes the rest of a turn through while writing it: a continuation
    /// (<see cref="IAgentLoop.ContinueStreamingAsync(CancellationToken)"/>) that answers tool results already written, with
    /// no new user message.
    /// </summary>
    /// <param name="chunks">The continuation's stream.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public IAsyncEnumerable<AgentResponseChunk> RecordContinuationAsync(
        IAsyncEnumerable<AgentResponseChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return RecordTurnAsync(chunks, cancellationToken);
    }

    /// <summary>
    /// Writes a turn that already completed (the non-streaming path): its calls, then its text - a completed response does not
    /// say where among the calls a text was written.
    /// </summary>
    public async Task RecordAsync(string userPrompt, AgentResponse response, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userPrompt);
        ArgumentNullException.ThrowIfNull(response);

        await WriteUserMessageAsync(userPrompt, cancellationToken);
        foreach (var call in response.ToolCalls)
        {
            await WriteToolCallAsync(call, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(response.Content))
        {
            await _sessions.SaveAssistantMessageAsync(Session, response.Content, cancellationToken);
        }
    }

    // The message that tells the model what became of a released call, written before the turn that carries it to the model:
    // not cancellable, since the call's wait is already closed on record
    internal Task WriteOutcomeNoteAsync(string note, CallOutcome outcome) =>
        _sessions.SaveCallOutcomeAsync(Session, note, outcome, CancellationToken.None);

    /// <summary>
    /// The tools the client declared for the turn being recorded (<see cref="HostToolTurns"/> sets it before each turn). A call to
    /// one of them that ends the turn without an outcome is written as a tool use only; its result follows through
    /// <see cref="WriteHostResultAsync"/>.
    /// </summary>
    public IReadOnlySet<string> HostToolNames { get; set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Writes the result a client gave for a call it runs itself (<see cref="HostToolTurns"/>), or the failure the host
    /// closed the call with, before the turn continues - so the stored conversation has an answer for every call.
    /// </summary>
    public Task WriteHostResultAsync(
        string callId, string output, bool isError, string? refusal = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);
        return _sessions.SaveToolResultAsync(Session, callId, output, isError, refusal, cancellationToken);
    }

    /// <summary>
    /// Writes the result of a call a previous process left waiting for approval and settles its request - what a resumed
    /// turn writes before it continues.
    /// </summary>
    public async Task WriteResumedResultAsync(
        ApprovalWaitEntry wait, string output, bool isError, string? refusal = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wait);
        await _sessions.SaveToolResultAsync(Session, wait.ToolUseId, output, isError, refusal, cancellationToken);
        await _sessions.SaveApprovalClosedAsync(Session, wait.RequestId, CancellationToken.None);
        lock (_state)
        {
            _openWaits.Remove(wait.RequestId);
        }
    }

    /// <summary>
    /// Writes the "awaiting approval" result of a resumed wait that was deferred instead of answered, without settling its
    /// request: the answer opens a later turn.
    /// </summary>
    public Task WriteDeferredResultAsync(ApprovalWaitEntry wait, string output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wait);
        return _sessions.SaveToolResultAsync(
            Session, wait.ToolUseId, output, isError: true, ToolRefusalCodes.AwaitingApproval, cancellationToken);
    }

    /// <inheritdoc />
    async Task IApprovalWaitLog.WaitingAsync(ApprovalRequest request, HitlRequestEvent sent, CancellationToken cancellationToken)
    {
        var toolUseId = string.IsNullOrEmpty(request.CallId) ? sent.Id : request.CallId;
        lock (_state)
        {
            // The result of a delegated agent's call stays inside the delegation: this recorder never sees it
            if (request.DelegatedBy is null)
            {
                _announced.Add(toolUseId);
            }

            _openWaits.Add(sent.Id);
        }

        // The text before the call belongs before it in the transcript; written now, since the turn may not end here
        await FlushTurnTextAsync(cancellationToken);
        await _sessions.SaveToolUseAsync(
            Session, request.ToolName, (object?)request.Arguments ?? new Dictionary<string, object?>(), toolUseId, cancellationToken);
        await _sessions.SaveApprovalWaitAsync(Session, new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = sent.Id,
            ToolUseId = toolUseId,
            Tool = request.ToolName,
            Arguments = sent.Arguments,
            Action = sent.Action,
            Target = sent.Target,
            Description = sent.Description,
            Level = sent.Level,
        }, cancellationToken);
    }

    // Request id -> model call id of the released calls that wait: the result written for such a call is its placeholder, which
    // is not a finished tool (the wire says awaiting_input; the transcript records an error result, not a success)
    private readonly Dictionary<string, string> _awaitingCalls = new(StringComparer.Ordinal);

    /// <inheritdoc />
    Task IAwaitingInputLog.AwaitingAsync(AwaitingInputWait wait, CancellationToken cancellationToken)
    {
        if (wait.Entry.CallId is { } callId)
        {
            lock (_state)
            {
                _awaitingCalls[wait.RequestId] = callId;
            }
        }

        return _sessions.SaveAwaitingInputAsync(Session, wait.ToTranscript(), cancellationToken);
    }

    /// <inheritdoc />
    Task IAwaitingInputLog.SettledAsync(string requestId, CancellationToken cancellationToken)
    {
        lock (_state)
        {
            _awaitingCalls.Remove(requestId);
        }

        return _sessions.SaveApprovalClosedAsync(Session, requestId, cancellationToken);
    }

    /// <inheritdoc />
    async Task IApprovalWaitLog.SettledAsync(string requestId, CancellationToken cancellationToken)
    {
        lock (_state)
        {
            _openWaits.Remove(requestId);
        }

        // Written whether or not this recorder wrote the wait: a request restored from a previous process was not, and one
        // left open on record is offered - and, if approved, run - again by the next one
        await _sessions.SaveApprovalClosedAsync(Session, requestId, cancellationToken);
    }

    private async IAsyncEnumerable<AgentResponseChunk> RecordTurnAsync(
        IAsyncEnumerable<AgentResponseChunk> chunks,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        lock (_state)
        {
            _turnText.Clear();
            // A call an earlier turn was cancelled on gets no result any more
            _announced.Clear();
        }

        // A call is reported as its result arrives and again in the turn's final record, as a different object: the call id
        // is the identity (by reference only when a call has none)
        var writtenIds = new HashSet<string>(StringComparer.Ordinal);
        var writtenWithoutId = new HashSet<ToolCallResult>(ReferenceEqualityComparer.Instance);
        bool FirstTime(ToolCallResult call) =>
            string.IsNullOrEmpty(call.CallId) ? writtenWithoutId.Add(call) : writtenIds.Add(call.CallId);
        var finished = false;
        try
        {
            await foreach (var chunk in chunks.WithCancellation(cancellationToken))
            {
                if (chunk.TextDelta is not null)
                {
                    lock (_state)
                    {
                        _turnText.Append(chunk.TextDelta);
                    }
                }

                if (chunk.ToolResult is { } arrived && FirstTime(arrived))
                {
                    // What the model wrote before the call stands before it, so a reader can show the turn as it happened.
                    // Not while a call already written waits for its result: nothing may come between the two.
                    bool betweenCalls;
                    lock (_state)
                    {
                        betweenCalls = _announced.Count == 0;
                    }

                    if (betweenCalls)
                    {
                        await FlushTurnTextAsync(cancellationToken);
                    }

                    await WriteToolCallAsync(arrived, cancellationToken);
                }

                if (chunk.Turn is not null)
                {
                    // The text the model wrote beside a call the client holds belongs BEFORE that call: the call stays open
                    // until the client answers, and its result must be the next message after it - text written after the
                    // tool use (as the turn's text normally is) would come between them.
                    // When one of the round's calls is held for the client, every call that has no outcome stays open with it:
                    // the server-run calls of a MIXED round were not run either (the agent returns such a round whole), and the
                    // host answers all of them together when it closes the round.
                    var holdOpen = chunk.Turn.ToolCalls.Any(c => c.Success is null && HostToolNames.Contains(c.ToolName));
                    if (holdOpen)
                    {
                        await FlushTurnTextAsync(cancellationToken);
                    }

                    foreach (var call in chunk.Turn.ToolCalls)
                    {
                        if (FirstTime(call))
                        {
                            await WriteToolCallAsync(call, cancellationToken, leaveOpen: holdOpen && call.Success is null);
                        }
                    }
                }

                yield return chunk;
            }

            finished = true;
        }
        finally
        {
            // A turn stopped while a call waits for approval is suspended: the wait is on record and a restarted host
            // finishes the turn, so nothing marks it interrupted. Otherwise the record of what happened is written even
            // when the caller cancelled - it must not depend on how the turn ended.
            string? text;
            lock (_state)
            {
                var suspended = !finished && _openWaits.Count > 0;
                if (!finished && !suspended)
                {
                    _turnText.Append(_turnText.Length > 0 ? "\n\n" : string.Empty).Append(InterruptedMarker);
                }

                text = suspended ? null : _turnText.ToString();
                _turnText.Clear();
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                await _sessions.SaveAssistantMessageAsync(Session, text, CancellationToken.None);
            }
        }
    }

    // Writes the text the turn has produced so far as an assistant message of its own. Text that is only white space (some
    // models write line breaks between calls) is dropped: a provider refuses a message that holds nothing else
    private async Task FlushTurnTextAsync(CancellationToken cancellationToken)
    {
        string text;
        lock (_state)
        {
            text = _turnText.ToString();
            _turnText.Clear();
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            await _sessions.SaveAssistantMessageAsync(Session, text, cancellationToken);
        }
    }

    private async Task WriteToolCallAsync(ToolCallResult call, CancellationToken cancellationToken, bool leaveOpen = false)
    {
        var toolUseId = string.IsNullOrEmpty(call.CallId) ? Guid.NewGuid().ToString("N")[..12] : call.CallId;
        bool announced;
        lock (_state)
        {
            announced = _announced.Remove(toolUseId);
        }

        // A call announced with its approval request already has its tool use written
        if (!announced)
        {
            await _sessions.SaveToolUseAsync(Session, call.ToolName, call.Arguments, toolUseId, cancellationToken);
        }

        // A call held for the client is still open when its turn ends: its result is written when the client answers or the host
        // closes it (WriteHostResultAsync), not as an empty one now - that would answer the call twice.
        if (leaveOpen)
        {
            return;
        }

        // Success is null when the outcome is unknown (no function-invocation middleware) — only an explicit false is an error;
        // the placeholder of a released call is not a finished tool either
        bool waitingForInput;
        lock (_state)
        {
            waitingForInput = _awaitingCalls.ContainsValue(toolUseId);
        }

        var refusal = waitingForInput
            ? ToolRefusalCodes.AwaitingInput
            : call.RefusalKind is { } kind ? TurnWireNames.Of(kind) : null;
        await _sessions.SaveToolResultAsync(
            Session, toolUseId, call.Result, call.Success == false || waitingForInput, refusal, cancellationToken);
    }
}
