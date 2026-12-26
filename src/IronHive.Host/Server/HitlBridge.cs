using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using IronHive.Agent.Mcp;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using IronHive.Host.Session;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace IronHive.Host.Server;

/// <summary>
/// The approver for a host whose human is on the other end of a wire: each <c>Ask</c> verdict becomes a
/// <see cref="HitlRequestEvent"/> sent to the client, and the call waits for the matching <see cref="HitlResponseRequest"/>.
/// <see cref="AgentServerRunner"/> (stdio) and <see cref="AgentHttpRunner"/> (HTTP) attach to it while they run and route
/// every <c>hitl_response</c> they receive to <see cref="Resolve"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Fail-closed: with no runner attached, or when no answer arrives within <see cref="Timeout"/>, the call is rejected
/// with a reason the model reads. Cancelling the turn cancels the wait (<see cref="OperationCanceledException"/>).</item>
/// <item>Several requests may wait at once; each has its own id, and a response is matched to its request by
/// <see cref="HitlResponseRequest.Id"/>. A response without an id resolves the request only when exactly one is waiting.</item>
/// <item>The wait is registered before the request is published, so an answer can never arrive before anything waits for
/// it.</item>
/// <item>A wait need not hold its turn: with <see cref="DeferAfter"/> set and a runner attached that can open a turn for the
/// answer, a request not answered within that time is deferred - the call does not run, the model is told it waits for
/// approval (<see cref="ApprovalResult.Defer"/>), and the turn goes on. The answer (or <see cref="Timeout"/>, counted from
/// the first send) reaches the runner as a <see cref="DeferredApproval"/>, which opens a turn that runs the call
/// (<see cref="DeferredApprovalTurn"/>).</item>
/// <item>A wait can outlive the process: with a <see cref="WaitLog"/> each request is logged before it is sent and settled
/// when answered, and a restarted host offers a logged wait again with <see cref="ReofferAsync"/> (a wait inside a turn) or
/// <see cref="RestoreDeferred"/> (a deferred one). A call whose answer is already known (<see cref="Preanswer"/>) is
/// answered without asking.</item>
/// </list>
/// Session rules a host keeps of its own (trust lists, "already denied in this session") fit as an
/// <see cref="IHumanApprovalService"/> that decorates this one.
/// <para>
/// The bridge also carries an MCP server's URL-mode elicitation (<see cref="IMcpElicitationHandler"/>): an
/// <see cref="ElicitationRequestEvent"/> goes to the client and the call waits for the matching
/// <see cref="ElicitationResponseRequest"/> (<see cref="ResolveElicitation(ElicitationResponseRequest)"/>). That wait always stays inside its turn — the
/// MCP client holds the retry in-process — and ends as <c>cancel</c> after <see cref="Timeout"/>, when no runner is attached,
/// when the runner detaches, or when the server stops. With <see cref="ElicitationDeferAfter"/> set
/// (<c>mcp.elicitation.deferAfterSeconds</c>, <c>run --server</c> only) that wait may be released instead (see
/// <see cref="Observe"/>): the call goes on without its answer, the question stays open to the client until its answer or
/// <see cref="Timeout"/>, and the answer sends the call again.
/// </para>
/// <para>
/// Form-mode elicitation (a few non-sensitive values with a flat schema) is off until <see cref="SupportsForms"/> is set; the
/// event then carries the schema (<see cref="ElicitationRequestEvent.RequestedSchema"/>) and the answer carries
/// <see cref="ElicitationResponseRequest.Content"/>, checked against that schema before the server hears it.
/// </para>
/// </remarks>
public sealed partial class HitlBridge : IHumanApprovalService, IMcpElicitationHandler, IDisposable
{
    /// <summary>The default time a request waits for an answer before it is rejected.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, TaskCompletionSource<HitlResponseRequest>> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HitlResponseRequest> _preanswered = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DeferredWait> _deferred = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ElicitationWait> _elicitations = new(StringComparer.Ordinal);
    private readonly Func<ApprovalRequest, string, HitlRequestEvent> _format;
    private Func<ServerEvent, CancellationToken, Task>? _publish;
    private Action<DeferredApproval>? _onDeferredAnswer;

    /// <summary>Creates the bridge.</summary>
    /// <param name="timeout">How long a request waits for an answer; <see cref="DefaultTimeout"/> when null.</param>
    /// <param name="format">Builds the event sent for a request (given the request and the id it must carry); the default
    /// sends the tool name, arguments, call id, risk level, the verdict's reason as the action, the primary argument (path,
    /// command, url, query) as the target and the approval prompt as the description.</param>
    /// <param name="deferAfter">How long a request holds its turn before it is deferred (<see cref="DeferAfter"/>); null
    /// (the default) never defers.</param>
    public HitlBridge(
        TimeSpan? timeout = null,
        Func<ApprovalRequest, string, HitlRequestEvent>? format = null,
        TimeSpan? deferAfter = null)
    {
        if (timeout is { } t && t <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The approval timeout must be positive.");
        }

        if (deferAfter is { } d && d < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(deferAfter), "The approval defer time cannot be negative.");
        }

        Timeout = timeout ?? DefaultTimeout;
        DeferAfter = deferAfter;
        _format = format ?? DefaultFormat;
    }

    /// <summary>How long a request waits for an answer before it is rejected.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>
    /// Whether a client of this host can show a form-mode elicitation (<c>chatBehavior.elicitationForms</c>): when true the host
    /// advertises form mode to MCP servers and relays their form requests as <see cref="ElicitationRequestEvent"/>s with a
    /// schema; when false (the default) a form request is answered <c>decline</c> and nothing is sent, as before.
    /// </summary>
    public bool SupportsForms { get; init; }

    /// <summary>
    /// How long a request holds its turn before it is deferred; null never defers. Deferring needs a runner that opens a turn
    /// for the answer (<see cref="AgentServerRunner.DeferredAnswerTurn"/>); without one the request waits in its turn as if
    /// this were null. A value at or above <see cref="Timeout"/> never defers.
    /// </summary>
    public TimeSpan? DeferAfter { get; }

    /// <summary>
    /// Hears each request when it starts waiting and when it is settled; null keeps waits in memory only. A server mode
    /// that records its session sets this to the session's <see cref="Session.SessionTurnRecorder"/>.
    /// </summary>
    public IApprovalWaitLog? WaitLog { get; set; }

    /// <summary>True while a runner is attached — requests can reach a client.</summary>
    public bool IsAttached => Volatile.Read(ref _publish) is not null;

    /// <summary>True while a call waits for its answer inside its turn (not deferred).</summary>
    internal bool HasWaitInTurn => !_pending.IsEmpty;

    /// <summary>
    /// Ends every open elicitation as <c>cancel</c>. An elicitation waits in process (the MCP client retries in its call), so it
    /// cannot be suspended or resumed the way an approval can: a server that stops cancels it.
    /// </summary>
    internal void CancelElicitations()
    {
        foreach (var id in _elicitations.Keys)
        {
            if (_elicitations.TryRemove(id, out var elicitation))
            {
                elicitation.Source.TrySetResult(new ElicitResult { Action = ElicitationActions.Cancel });
            }
        }
    }

    /// <summary>Rejects the requests waiting inside their turns now - a server that stops cannot hear their answers.</summary>
    internal void RejectWaitsInTurn(string reason) => RejectAllPending(reason);

    /// <summary>
    /// Called each time a request starts waiting inside its turn (after it is sent) - how a stopping runner hears about a
    /// wait that begins after it stopped reading, and suspends or denies it like the ones already waiting.
    /// </summary>
    internal Action? WaitStarted
    {
        get => Volatile.Read(ref _waitStarted);
        set => Volatile.Write(ref _waitStarted, value);
    }

    private Action? _waitStarted;

    /// <summary>
    /// Attaches the transport that sends events to the client. Returns a handle that detaches it; requests still waiting
    /// when it is detached are rejected.
    /// </summary>
    public IDisposable Attach(Func<ServerEvent, CancellationToken, Task> publish) => Attach(publish, onDeferredAnswer: null);

    /// <summary>
    /// Attaches the transport that sends events to the client, and the runner's way to open a turn for a deferred request's
    /// answer: <paramref name="onDeferredAnswer"/> is called once per deferred request, when it is answered or expires, and
    /// must not block (it queues the turn). Without it requests are never deferred. Returns a handle that detaches both;
    /// requests still waiting in their turn are then rejected, and deferred ones are dropped (with a <see cref="WaitLog"/>
    /// they stay on record for a restarted host).
    /// </summary>
    public IDisposable Attach(Func<ServerEvent, CancellationToken, Task> publish, Action<DeferredApproval>? onDeferredAnswer) =>
        Attach(publish, onDeferredAnswer, onAwaitingInputAnswer: null);

    /// <summary>
    /// <see cref="Attach(Func{ServerEvent, CancellationToken, Task}, Action{DeferredApproval}?)"/> with the runner's way to open
    /// a turn for the answer to a released call's question (<paramref name="onAwaitingInputAnswer"/>): called once per released
    /// call, when its question is answered or expires, and must not block (it queues the turn). Without it a released call
    /// cannot be completed - set <see cref="ElicitationDeferAfter"/> only for a runner that gives it.
    /// </summary>
    public IDisposable Attach(
        Func<ServerEvent, CancellationToken, Task> publish,
        Action<DeferredApproval>? onDeferredAnswer,
        Action<AwaitingInputAnswer>? onAwaitingInputAnswer)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (Interlocked.CompareExchange(ref _publish, publish, null) is not null)
        {
            throw new InvalidOperationException("A runner is already attached to this approval bridge.");
        }

        Volatile.Write(ref _onDeferredAnswer, onDeferredAnswer);
        Volatile.Write(ref _onAwaitingInputAnswer, onAwaitingInputAnswer);
        return new Detacher(this, publish);
    }

    /// <summary>
    /// Delivers a client's answer. Returns false when it matches no waiting request (an unknown id, or no id while several
    /// requests wait) — the answer is then dropped and the request keeps waiting. A deferred request's answer is handed to
    /// the runner, which opens a turn for it.
    /// </summary>
    public bool Resolve(HitlResponseRequest response)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (response.Id is { Length: > 0 } id)
        {
            if (_pending.TryRemove(id, out var waiter))
            {
                return waiter.TrySetResult(response);
            }

            return _deferred.TryRemove(id, out var deferred) && Complete(deferred, response, expired: false);
        }

        var waiting = _pending.ToArray();
        var deferredWaits = _deferred.ToArray();
        if (waiting.Length + deferredWaits.Length != 1)
        {
            return false;
        }

        if (waiting.Length == 1)
        {
            return _pending.TryRemove(waiting[0].Key, out var only) && only.TrySetResult(response);
        }

        return _deferred.TryRemove(deferredWaits[0].Key, out var onlyDeferred)
            && Complete(onlyDeferred, response with { Id = onlyDeferred.Wait.RequestId }, expired: false);
    }

    /// <summary>
    /// Delivers a client's answer to an <see cref="ElicitationRequestEvent"/>. Returns false when it matches no waiting request
    /// (an unknown id, or no id while several wait), its action is not one of <see cref="ElicitationActions"/>, or it accepts a
    /// form with content that breaks the request's schema (<see cref="ResolveElicitation(ElicitationResponseRequest, out ElicitationRefusal?)"/>
    /// says why) — the answer is then dropped and the request keeps waiting.
    /// </summary>
    public bool ResolveElicitation(ElicitationResponseRequest response) => ResolveElicitation(response, out _);

    /// <summary>
    /// As the one-argument form, and says why an <c>accept</c> was refused: <paramref name="refusal"/> names the question and the
    /// first field of the answer that breaks the form's schema, and is null when the answer was taken or was dropped for another
    /// reason. A runner sends it to the client as an <see cref="ErrorEvent"/> coded
    /// <see cref="ErrorCodes.InvalidElicitationContent"/> - with the question's id even when the answer carried none.
    /// </summary>
    public bool ResolveElicitation(ElicitationResponseRequest response, out ElicitationRefusal? refusal)
    {
        ArgumentNullException.ThrowIfNull(response);
        refusal = null;
        if (response.Action is not (ElicitationActions.Accept or ElicitationActions.Decline or ElicitationActions.Cancel))
        {
            return false;
        }

        string? key = null;
        if (response.Id is { Length: > 0 } id)
        {
            key = id;
        }
        else
        {
            var waiting = _elicitations.ToArray();
            if (waiting.Length == 1 && !HasAwaitingInput)
            {
                key = waiting[0].Key;
            }
            else if (waiting.Length == 0)
            {
                return ResolveOnlyAwaitingInput(response, out refusal);
            }
        }

        if (key is null)
        {
            return false;
        }

        if (!_elicitations.TryGetValue(key, out var wait))
        {
            // Not a question waiting inside a turn: the question of a released call (mcp.elicitation.deferAfterSeconds)
            return ResolveAwaitingInput(key, response, out refusal);
        }

        // The question stays open for a correction: nothing is removed until the answer is one the server can read.
        // The mode the question was asked in decides, not whether the request happens to carry a schema.
        var isForm = wait.IsForm;
        if (response.Action == ElicitationActions.Accept && isForm
            && ElicitationFormContent.Validate(wait.Request, response.Content) is { } invalid)
        {
            refusal = new ElicitationRefusal(key, invalid);
            return false;
        }

        var result = response.Action == ElicitationActions.Accept && isForm
            ? new ElicitResult { Action = response.Action, Content = response.Content }
            : new ElicitResult { Action = response.Action };

        if (_elicitations.TryRemove(key, out var taken) && taken.Source.TrySetResult(result))
        {
            return true;
        }

        // The wait was cancelled under this answer - the call is being released - so it answers the released call's question
        return ResolveAwaitingInput(key, response, out refusal);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Sends an <see cref="ElicitationRequestEvent"/> and waits inside the turn for its <see cref="ElicitationResponseRequest"/>.
    /// Answers <c>cancel</c> without asking when no runner is attached, and after <see cref="Timeout"/>; a form request is
    /// answered <c>decline</c> unless <see cref="SupportsForms"/> is set (only URL mode is advertised then). Cancelling the turn
    /// cancels the wait.
    /// </remarks>
    public ValueTask<ElicitResult> ElicitAsync(string pluginName, ElicitRequestParams request, CancellationToken cancellationToken)
        => ElicitAsync(pluginName, null, request, cancellationToken);

    /// <inheritdoc />
    /// <remarks>As above, with the tool call the plugin is running (when exactly one) named on the event, so a client can tie the
    /// question to the <c>tool_start</c> of the call it holds up - and, when the model made a proposal for that call, the proposal
    /// as its own <c>model_proposal</c> field.</remarks>
    public async ValueTask<ElicitResult> ElicitAsync(string pluginName, McpCallInfo? call, ElicitRequestParams request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var url = string.Equals(request.Mode, "url", StringComparison.Ordinal);
        var form = !url && request.RequestedSchema is not null && SupportsForms;
        if (!url && !form)
        {
            return new ElicitResult { Action = ElicitationActions.Decline };
        }

        var publish = Volatile.Read(ref _publish);
        if (publish is null)
        {
            return new ElicitResult { Action = ElicitationActions.Cancel };
        }

        var id = Guid.NewGuid().ToString("N");
        var waiter = new TaskCompletionSource<ElicitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _elicitations[id] = new ElicitationWait(request, waiter, form);
        var released = false;
        // Bookkeeping for a released call exists only when releasing is on: with the option unset nothing here changes
        var tracked = ElicitationDeferAfter is not null;
        try
        {
            using var timeoutCts = new CancellationTokenSource(Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            await using var registration = linked.Token.Register(() => waiter.TrySetCanceled(linked.Token));

            // Registered above, published here: an answer cannot outrun its wait (the call below tells a stopping runner about it).
            // What was asked is remembered too: a call the plugin manager releases (the token is cancelled) is tied to this request
            // by it.
            if (tracked)
            {
                TrackSent(id, pluginName, call, request);
            }

            await publish(
                new ElicitationRequestEvent(
                    id, pluginName, form ? "form" : "url", request.Message ?? string.Empty, request.Url, request.ElicitationId, call?.CallId, call?.ToolName)
                {
                    RequestedSchema = form ? JsonSerializer.SerializeToElement(request.RequestedSchema, McpJsonUtilities.DefaultOptions) : null,
                    ModelProposal = call?.ModelProposal is { } proposal ? ToWire(proposal) : null,
                },
                cancellationToken);
            WaitStarted?.Invoke();

            try
            {
                return await waiter.Task;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ElicitResult { Action = ElicitationActions.Cancel };
            }
        }
        catch (OperationCanceledException) when (tracked && cancellationToken.IsCancellationRequested)
        {
            // The wait was cancelled from outside: the call was released (or the turn ended). The question stays open to the
            // client until the plugin manager says which call it held up (CallAwaitingInput); when it never does (the turn
            // ended instead) the record is dropped after a short grace, so a late answer is not parked for ever.
            released = true;

            // An answer can be taken while the question is still being published: this handler will not return it, so it goes
            // to the released call
            if (waiter.Task.IsCompletedSuccessfully)
            {
                var taken = waiter.Task.Result;
                var content = taken.Content is null ? null : new Dictionary<string, JsonElement>(taken.Content);
                ResolveAwaitingInput(id, new ElicitationResponseRequest(taken.Action, id) { Content = content }, out _);
            }

            ReleaseUnclaimedSent(id);
            throw;
        }
        finally
        {
            _elicitations.TryRemove(id, out _);
            if (!released)
            {
                ForgetSent(id);
            }
        }
    }

    /// <summary>
    /// Records the answer to the call <paramref name="callId"/> before it is asked: the next request for that call is
    /// answered with it at once, without sending anything. A host resuming a wait that a previous process logged runs the
    /// call through its tool pipeline after this, so the gate hears the answer the client gave.
    /// </summary>
    /// <returns>Withdraws the answer if no request used it (a gate that no longer asks about the call).</returns>
    public IDisposable Preanswer(string callId, HitlResponseRequest answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callId);
        ArgumentNullException.ThrowIfNull(answer);
        _preanswered[callId] = answer;
        return new Withdrawal(this, callId, answer);
    }

    private sealed class Withdrawal(HitlBridge bridge, string callId, HitlResponseRequest answer) : IDisposable
    {
        public void Dispose() =>
            bridge._preanswered.TryRemove(new KeyValuePair<string, HitlResponseRequest>(callId, answer));
    }

    /// <summary>
    /// Offers a wait logged by a previous process to the client again, with the same request id, and waits for the answer.
    /// The wait's time counts from when it was first sent: past <see cref="Timeout"/> it is a rejection without asking.
    /// The wait is not settled here - the caller settles it once the call's result is written.
    /// </summary>
    /// <param name="wait">The logged wait.</param>
    /// <param name="cancellationToken">Cancels the wait; it stays unsettled.</param>
    public async Task<HitlResponseRequest> ReofferAsync(ApprovalWaitEntry wait, CancellationToken cancellationToken = default) =>
        (await ReofferCoreAsync(wait, defer: false, cancellationToken))!;

    /// <summary>
    /// Like <see cref="ReofferAsync"/>, but a wait not answered within <see cref="DeferAfter"/> is deferred instead of held:
    /// it returns null, and the answer later reaches the runner as a <see cref="DeferredApproval"/>. Without
    /// <see cref="DeferAfter"/> or a runner that takes deferred answers it never returns null.
    /// </summary>
    /// <param name="wait">The logged wait.</param>
    /// <param name="cancellationToken">Cancels the wait; it stays unsettled.</param>
    public Task<HitlResponseRequest?> ReofferOrDeferAsync(ApprovalWaitEntry wait, CancellationToken cancellationToken = default) =>
        ReofferCoreAsync(wait, defer: true, cancellationToken);

    private async Task<HitlResponseRequest?> ReofferCoreAsync(ApprovalWaitEntry wait, bool defer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wait);

        var remaining = Timeout - (DateTimeOffset.UtcNow - wait.Timestamp);
        if (remaining <= TimeSpan.Zero)
        {
            return new HitlResponseRequest(false, TimedOutReason(), wait.RequestId);
        }

        var publish = Volatile.Read(ref _publish);
        if (publish is null)
        {
            return new HitlResponseRequest(false, NoClientReason, wait.RequestId);
        }

        var waiter = new TaskCompletionSource<HitlResponseRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[wait.RequestId] = waiter;
        try
        {
            using var timeoutCts = new CancellationTokenSource(remaining);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            await using var registration = linked.Token.Register(() => waiter.TrySetCanceled(linked.Token));

            await publish(ToEvent(wait), cancellationToken);
            WaitStarted?.Invoke();

            try
            {
                if (defer && await DeferredAsync(wait, waiter, cancellationToken))
                {
                    return null;
                }

                return await waiter.Task;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new HitlResponseRequest(false, TimedOutReason(), wait.RequestId);
            }
        }
        finally
        {
            _pending.TryRemove(wait.RequestId, out _);
        }
    }

    /// <summary>
    /// Registers a deferred wait a previous process logged (<see cref="ApprovalWaitEntry.Deferred"/>): its answer, or its
    /// <see cref="Timeout"/> counted from the first send, reaches the attached runner as a <see cref="DeferredApproval"/>.
    /// Call it before attaching; the attached runner sends the request again (<see cref="ReofferDeferredAsync"/>).
    /// </summary>
    public void RestoreDeferred(ApprovalWaitEntry wait)
    {
        ArgumentNullException.ThrowIfNull(wait);
        Defer(wait, unsent: true);
    }

    // A deferred request whose answer was taken but not used (the call did not run): it waits again and is sent again so the
    // client knows to answer it, with a whole new window: what is left of the first one may be a moment or nothing, and an
    // answered request must not end as unanswered. In this process only - the answer is not on record, so a restarted host
    // counts from the first send
    internal void ReopenDeferred(ApprovalWaitEntry wait)
    {
        if (Volatile.Read(ref _publish) is not { } publish)
        {
            Defer(wait, unsent: true);
            return;
        }

        var deferred = new DeferredWait(wait, unsent: false);
        _deferred[wait.RequestId] = deferred;

        // Started before the send: a send that fails must not leave a wait that never runs out
        deferred.StartExpiry(Timeout, () => Expire(wait.RequestId));
        _ = ResendAsync(publish, ToEvent(wait));
    }

    private static async Task ResendAsync(Func<ServerEvent, CancellationToken, Task> publish, ServerEvent evt)
    {
        try
        {
            await publish(evt, CancellationToken.None);
        }
        catch (Exception)
        {
            // The client is gone; the wait stays on record for a restarted host
        }
    }

    /// <summary>
    /// Sends again, with their original ids, the deferred requests registered with <see cref="RestoreDeferred"/> and the
    /// questions of released calls registered with <see cref="RestoreAwaitingInput"/> - what a runner does right after it
    /// attaches, so the client sees what still waits for an answer.
    /// </summary>
    public async Task ReofferDeferredAsync(CancellationToken cancellationToken = default)
    {
        var publish = Volatile.Read(ref _publish);
        if (publish is null)
        {
            return;
        }

        foreach (var deferred in _deferred.Values)
        {
            if (!deferred.TakeUnsent())
            {
                continue;
            }

            // Its time counts from the first send, by a previous process: it may have run out while nothing was running
            var remaining = Timeout - (DateTimeOffset.UtcNow - deferred.Wait.Timestamp);
            if (remaining <= TimeSpan.Zero)
            {
                Expire(deferred.Wait.RequestId);
                continue;
            }

            await publish(ToEvent(deferred.Wait), cancellationToken);
            deferred.StartExpiry(remaining, () => Expire(deferred.Wait.RequestId));
        }

        await ReofferAwaitingInputAsync(publish, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApprovalResult> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.CallId is { Length: > 0 } callId && _preanswered.TryRemove(callId, out var known))
        {
            return ToResult(known);
        }

        var publish = Volatile.Read(ref _publish);
        if (publish is null)
        {
            return ApprovalResult.NobodyToAsk(NoClientReason);
        }

        var id = Guid.NewGuid().ToString("N");
        var waiter = new TaskCompletionSource<HitlResponseRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            using var timeoutCts = new CancellationTokenSource(Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            await using var registration = linked.Token.Register(() => waiter.TrySetCanceled(linked.Token));

            // Registered above, logged and published here: an answer cannot outrun its wait, and a wait the client can
            // see is already on record.
            var sent = _format(request, id);
            var sentAt = DateTimeOffset.UtcNow;
            if (WaitLog is { } log)
            {
                await log.WaitingAsync(request, sent, cancellationToken);
            }

            await publish(sent, cancellationToken);
            WaitStarted?.Invoke();

            HitlResponseRequest response;
            try
            {
                if (await DeferredAsync(ToEntry(request, sent, sentAt), waiter, cancellationToken))
                {
                    // Not settled: the wait goes on outside the turn, and its answer opens a later one
                    return ApprovalResult.Defer($"request {id}");
                }

                response = await waiter.Task;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The turn was cancelled: the wait stays on record, unsettled, for a restarted host to offer again
                throw;
            }
            catch (OperationCanceledException)
            {
                response = new HitlResponseRequest(false, TimedOutReason(), id);
            }

            if (WaitLog is { } settledLog)
            {
                await settledLog.SettledAsync(id, CancellationToken.None);
            }

            return ToResult(response);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Rejects every waiting request and drops the deferred ones; nothing is attached afterwards.</summary>
    public void Dispose()
    {
        Volatile.Write(ref _publish, null);
        Volatile.Write(ref _onDeferredAnswer, null);
        Volatile.Write(ref _onAwaitingInputAnswer, null);
        RejectAllPending("the approval bridge was shut down");
        DropDeferred();
        DropAwaitingInput();
    }

    // Waits for the answer until DeferAfter; when none came and deferring is possible, moves the wait out of the turn.
    // Returns true when it was deferred. An answer that wins the race is left on the waiter for the caller to read.
    private async Task<bool> DeferredAsync(
        ApprovalWaitEntry wait, TaskCompletionSource<HitlResponseRequest> waiter, CancellationToken cancellationToken)
    {
        if (DeferAfter is not { } deferAfter || deferAfter >= Timeout - (DateTimeOffset.UtcNow - wait.Timestamp)
            || Volatile.Read(ref _onDeferredAnswer) is null)
        {
            return false;
        }

        var settled = await Task.WhenAny(waiter.Task, Task.Delay(deferAfter, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        if (settled == waiter.Task || !_pending.TryRemove(wait.RequestId, out _))
        {
            // Answered (or being answered) in time
            return false;
        }

        Defer(wait, unsent: false);
        return true;
    }

    private void Defer(ApprovalWaitEntry wait, bool unsent)
    {
        var deferred = new DeferredWait(wait, unsent);
        _deferred[wait.RequestId] = deferred;

        // A restored wait starts its clock when it is sent again (ReofferDeferredAsync), once a runner can take its expiry
        if (!unsent)
        {
            var remaining = Timeout - (DateTimeOffset.UtcNow - wait.Timestamp);
            deferred.StartExpiry(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, () => Expire(wait.RequestId));
        }
    }

    private void Expire(string requestId)
    {
        if (_deferred.TryRemove(requestId, out var deferred))
        {
            Complete(deferred, new HitlResponseRequest(false, TimedOutReason(), requestId), expired: true);
        }
    }

    private bool Complete(DeferredWait deferred, HitlResponseRequest answer, bool expired)
    {
        deferred.StopExpiry();
        if (Volatile.Read(ref _onDeferredAnswer) is not { } onAnswer)
        {
            // No runner to open the turn: with a wait log the wait stays unsettled on record, for a restarted host
            return false;
        }

        onAnswer(new DeferredApproval(deferred.Wait, answer, expired));
        return true;
    }

    private void DropDeferred()
    {
        foreach (var id in _deferred.Keys)
        {
            if (_deferred.TryRemove(id, out var deferred))
            {
                deferred.StopExpiry();
            }
        }
    }

    private void RejectAllPending(string reason)
    {
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var waiter))
            {
                waiter.TrySetResult(new HitlResponseRequest(false, reason, id));
            }
        }

        // An elicitation cannot outlive the wait that holds it (the MCP client retries in-process): it ends as cancel.
        foreach (var id in _elicitations.Keys)
        {
            if (_elicitations.TryRemove(id, out var elicitation))
            {
                elicitation.Source.TrySetResult(new ElicitResult { Action = ElicitationActions.Cancel });
            }
        }
    }

    private const string NoClientReason = "no client is attached to answer approval requests";

    // The question as asked (its schema is what an answer is checked against) and what completes the wait.
    private sealed record ElicitationWait(ElicitRequestParams Request, TaskCompletionSource<ElicitResult> Source, bool IsForm);

    private string TimedOutReason() =>
        string.Create(CultureInfo.InvariantCulture, $"no answer to the approval request within {Timeout.TotalSeconds:F0}s");

    private static HitlRequestEvent ToEvent(ApprovalWaitEntry wait) =>
        new(wait.RequestId, wait.Action, wait.Target, wait.Description, wait.Tool, wait.Arguments, wait.ToolUseId, wait.Level);

    private static ApprovalWaitEntry ToEntry(ApprovalRequest request, HitlRequestEvent sent, DateTimeOffset sentAt) => new()
    {
        Timestamp = sentAt,
        RequestId = sent.Id,
        ToolUseId = string.IsNullOrEmpty(request.CallId) ? sent.Id : request.CallId,
        Tool = request.ToolName,
        Arguments = sent.Arguments,
        Action = sent.Action,
        Target = sent.Target,
        Description = sent.Description,
        Level = sent.Level,
    };

    private static ApprovalResult ToResult(HitlResponseRequest response)
    {
        if (!response.Approved)
        {
            return ApprovalResult.Reject(response.Reason);
        }

        return new ApprovalResult
        {
            Approved = true,
            AlwaysApprove = response.AlwaysApprove,
            ThisCallOnly = response.ThisCallOnly,
            ModifiedArguments = response.ModifiedArguments?.ToDictionary(
                kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal)
        };
    }

    private static HitlRequestEvent DefaultFormat(ApprovalRequest request, string id)
    {
        var args = request.Arguments;
        var target = FirstArgument(args, "path", "command", "url", "query") ?? string.Empty;
        return new HitlRequestEvent(
            Id: id,
            Action: request.RiskAssessment.Reason ?? request.ToolName,
            Target: target,
            Description: request.Description ?? request.RiskAssessment.ApprovalPrompt ?? string.Empty,
            ToolName: request.ToolName,
            Arguments: args is null ? null : JsonSerializer.SerializeToElement(args),
            CallId: request.CallId,
            Level: request.RiskAssessment.Level.ToString().ToLowerInvariant(),
            DelegatedBy: request.DelegatedBy)
        {
            AlwaysCovers = request.AlwaysCovers?.Description,
            ModelProposal = request.ModelProposal is { } proposal ? ToWire(proposal) : null,
            DeclaredHints = request.DeclaredHints is { } hints
                ? new DeclaredHintsInfo(hints.ReadOnly, hints.Destructive, hints.Idempotent, hints.OpenWorld)
                : null,
        };
    }

    /// <summary>The model's proposal as the wire carries it - the same bounded text, as its own field.</summary>
    private static ModelProposalInfo ToWire(ModelAuthoredProposal proposal) => new(
        [.. proposal.Options.Select(o => new ModelProposalOptionInfo(o.Id, o.Label, o.Rationale))],
        proposal.RecommendedOptionId,
        proposal.CriterionQuestion);

    private static string? FirstArgument(IDictionary<string, object?>? args, params string[] keys)
    {
        if (args is null)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (args.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private sealed class DeferredWait(ApprovalWaitEntry wait, bool unsent)
    {
        private int _unsent = unsent ? 1 : 0;
        private Timer? _expiry;

        public ApprovalWaitEntry Wait { get; } = wait;

        public bool TakeUnsent() => Interlocked.Exchange(ref _unsent, 0) == 1;

        public void StartExpiry(TimeSpan after, Action expire) =>
            Interlocked.Exchange(ref _expiry, new Timer(_ => expire(), null, after, System.Threading.Timeout.InfiniteTimeSpan))?.Dispose();

        public void StopExpiry() => Interlocked.Exchange(ref _expiry, null)?.Dispose();
    }

    private sealed class Detacher(HitlBridge bridge, Func<ServerEvent, CancellationToken, Task> publish) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref bridge._publish, null, publish) == publish)
            {
                Volatile.Write(ref bridge._onDeferredAnswer, null);
                Volatile.Write(ref bridge._onAwaitingInputAnswer, null);
                bridge.RejectAllPending("the client connection closed before answering");
                bridge.DropDeferred();
                bridge.DropAwaitingInput();
            }
        }
    }
}

/// <summary>
/// The answer to a deferred approval request (<see cref="HitlBridge.DeferAfter"/>) - or its expiry - handed to the runner,
/// which opens a turn that runs the call (<see cref="DeferredApprovalTurn"/>).
/// </summary>
/// <param name="Wait">The request as sent: its id, the call it is about and the call's arguments.</param>
/// <param name="Answer">The client's answer; a rejection when <paramref name="Expired"/>.</param>
/// <param name="Expired">No answer arrived within <see cref="HitlBridge.Timeout"/>, counted from the first send.</param>
public sealed record DeferredApproval(ApprovalWaitEntry Wait, HitlResponseRequest Answer, bool Expired);
