using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using Microsoft.Extensions.Logging;

namespace IronHive.Host.Server;

/// <summary>
/// HTTP/SSE-based counterpart to <see cref="AgentServerRunner"/>.
/// Connects to a host's agent inbox via Server-Sent Events to receive commands
/// and posts <see cref="ServerEvent"/> batches back via REST.
/// </summary>
/// <remarks>
/// <para>
/// Expected host endpoints:
/// <list type="bullet">
///   <item><description>POST /api/agent/{sessionId}/ready — signals that the agent process is up</description></item>
///   <item><description>GET  /api/agent/{sessionId}/inbox — SSE stream of <see cref="ServerRequest"/> commands</description></item>
///   <item><description>POST /api/agent/{sessionId}/events — delivers <see cref="ServerEvent"/> batches to the host</description></item>
/// </list>
/// </para>
/// <para>
/// The same <c>processor</c> delegate signature as <see cref="AgentServerRunner"/> is used so a single
/// agent pipeline can serve either transport.
/// </para>
/// </remarks>
public sealed partial class AgentHttpRunner : IDisposable
{
    [LoggerMessage(Level = LogLevel.Error, Message = "A user message could not be written to the session record")]
    private partial void LogMessageNotRecorded(Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent processing error")]
    private partial void LogAgentProcessingError(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A turn completed without a turn_end event; sent one without usage, cost or stop reason. Yield TurnEndBuilder.Build() at the end of the turn")]
    private partial void LogTurnEndedWithoutTurnEnd();

    [LoggerMessage(Level = LogLevel.Information, Message = "SSE connection closed by host")]
    private partial void LogSseConnectionClosed();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent inbox unavailable ({Cause}); reconnect attempt {Attempt} in {DelayMs} ms")]
    private partial void LogReconnecting(string cause, int attempt, long delayMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unreadable inbox message skipped ({ErrorType})")]
    private partial void LogUnreadableRequest(string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Posted ready signal for session {SessionId}")]
    private partial void LogReadyPosted(string sessionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Received request type {RequestType}")]
    private partial void LogRequestReceived(string requestType);

    private readonly Func<UserMessageRequest, ContextUpdateRequest?, CancellationToken, IAsyncEnumerable<ServerEvent>> _processMessage;
    private readonly HttpClient _http;
    private readonly string _sessionId;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger<AgentHttpRunner> _logger;

    private TurnQueue? _turns;
    private ContextUpdateRequest? _context;
    private string? _lastEventId;
    private bool _receivedSinceConnect;
    private readonly HitlBridge? _hitl;

    /// <summary>
    /// Optional callback invoked when a context update is received.
    /// </summary>
    public Action<ContextUpdateRequest>? OnContextUpdate { get; set; }

    /// <summary><inheritdoc cref="AgentServerRunner.Approvals" path="/summary/node()"/></summary>
    public ApprovalMemory? Approvals { get; set; }

    /// <summary>
    /// A turn to run before any inbox message - the turn a previous process left waiting for approval
    /// (<see cref="Session.SuspendedTurnResumer"/>). It runs once the approval bridge is attached and the inbox is read;
    /// messages that arrive meanwhile queue behind it. It runs once: the property is cleared when a run takes it.
    /// </summary>
    public Func<CancellationToken, IAsyncEnumerable<ServerEvent>>? ResumeTurn { get; set; }

    /// <summary>
    /// Opens the turn a deferred approval's answer (or expiry) asks for (<see cref="HitlBridge.DeferAfter"/>) - typically
    /// <see cref="Session.DeferredApprovalTurn.RunAsync"/>. The turn queues behind the others. Without it the bridge never
    /// defers: a request waits inside its turn.
    /// </summary>
    public Func<DeferredApproval, CancellationToken, IAsyncEnumerable<ServerEvent>>? DeferredAnswerTurn { get; set; }

    /// <summary>
    /// Opens the turn the answer to a released MCP call's question (or its expiry) asks for
    /// (<see cref="HitlBridge.ElicitationDeferAfter"/>) - typically <see cref="Session.AwaitingInputTurn.RunAsync"/>. The turn
    /// queues behind the others. Without it a released call cannot be completed: leave
    /// <see cref="HitlBridge.ElicitationDeferAfter"/> unset.
    /// </summary>
    public Func<AwaitingInputAnswer, CancellationToken, IAsyncEnumerable<ServerEvent>>? AwaitingInputTurn { get; set; }

    /// <summary>
    /// Hears each <see cref="UserMessageRequest"/> with an id when it is taken and when its turn begins - typically the session's
    /// <see cref="Session.SessionTurnRecorder"/>, so a message that waits is on record even if the process is killed.
    /// </summary>
    public IUserMessageLog? MessageLog { get; set; }

    /// <summary>
    /// Continues the turn a <see cref="ToolResultRequest"/> answers - the one that ended
    /// <see cref="StopReasons.AwaitingHostTools"/>. The continuation queues behind the other turns and writes its own
    /// events; a request that does not fit the waiting turn (nothing waits, a missing or unknown call) is answered by the
    /// handler with an <see cref="ErrorEvent"/> and no turn. Without it the runner has no host tools to wait for, and the
    /// request is answered <see cref="ErrorCodes.NotSupported"/>.
    /// </summary>
    public Func<ToolResultRequest, CancellationToken, IAsyncEnumerable<ServerEvent>>? HostToolResultTurn { get; set; }

    /// <summary>
    /// Closes the calls a turn left waiting for the client's tools when the client sends a <see cref="CancelRequest"/> - there
    /// is no running turn for the cancel to stop, and an unanswered call would leave the conversation invalid. It runs behind
    /// the queued turns and writes its events (a failed <see cref="ToolEndEvent"/> per call); with nothing waiting it writes
    /// none. Typically <see cref="HostToolTurns.CancelAsync"/>.
    /// </summary>
    public Func<CancellationToken, IAsyncEnumerable<ServerEvent>>? HostToolCancelTurn { get; set; }

    // Set when the runner stops while a turn waits for an approval the session keeps: that turn ends as suspended
    private volatile bool _suspending;

    /// <summary>
    /// Delay before the first reconnect after the inbox stream ends without a shutdown request or cannot be reached.
    /// Each further consecutive attempt doubles it, up to <see cref="MaxReconnectDelay"/>. Default: 1 second.
    /// </summary>
    public TimeSpan InitialReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Upper bound of the reconnect delay. Default: 30 seconds.
    /// </summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Consecutive reconnect attempts before <see cref="RunAsync"/> fails with <see cref="HttpRequestException"/>.
    /// Default 10 (about three minutes with the default delays), so an agent whose host is gone exits instead of
    /// waiting forever; null keeps reconnecting until a shutdown request or cancellation. The count resets once a
    /// reconnected stream delivers a message.
    /// </summary>
    public int? MaxReconnectAttempts { get; set; } = 10;

    /// <summary>
    /// Classifies a failed turn for <see cref="ErrorEvent.Code"/>. Defaults to an <see cref="ErrorRecoveryService"/> with its
    /// built-in HTTP status reader; pass the application's own (with the provider gateways' failure readers) so the wire
    /// and error recovery read a failure the same way.
    /// </summary>
    public IErrorRecoveryService ErrorClassifier
    {
        get => _errorClassifier;
        set => _errorClassifier = value ?? throw new ArgumentNullException(nameof(value));
    }

    private IErrorRecoveryService _errorClassifier = new ErrorRecoveryService();

    /// <param name="hostUrl">Base URL of the host, e.g. "http://localhost:5100".</param>
    /// <param name="sessionId">Session ID to connect to.</param>
    /// <param name="processMessage">Processes a user message and yields server events. The message arrives with the last
    /// <see cref="ContextUpdateRequest"/> in front of its content (<see cref="ContextEnrichment"/>); to receive the user's
    /// text and the context apart, use the constructor whose handler takes the context.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="jsonOptions">Custom JSON options. Defaults to snake_case.</param>
    /// <param name="typeInfoModifiers">
    /// Optional modifiers applied to <see cref="DefaultJsonTypeInfoResolver"/> to extend or override
    /// polymorphic type registrations. Applied in order; each modifier is appended to the resolver chain.
    /// </param>
    /// <param name="hitlBridge">The approver the agent's gate asks: while the runner runs, its approval requests are posted
    /// as <see cref="HitlRequestEvent"/>s and each <see cref="HitlResponseRequest"/> from the inbox answers one. Without
    /// it, a <c>hitl_response</c> is ignored.</param>
    /// <param name="httpHandler">Message handler for the connection to the host (proxy, TLS, testing). Null uses the
    /// default handler. The runner disposes it.</param>
    public AgentHttpRunner(
        string hostUrl,
        string sessionId,
        Func<UserMessageRequest, CancellationToken, IAsyncEnumerable<ServerEvent>> processMessage,
        ILogger<AgentHttpRunner> logger,
        JsonSerializerOptions? jsonOptions = null,
        Action<JsonTypeInfo>[]? typeInfoModifiers = null,
        HitlBridge? hitlBridge = null,
        HttpMessageHandler? httpHandler = null)
        : this(hostUrl, sessionId, AgentServerRunner.Enriching(processMessage), logger, jsonOptions, typeInfoModifiers,
            hitlBridge, httpHandler)
    {
    }

    /// <param name="hostUrl">Base URL of the host, e.g. "http://localhost:5100".</param>
    /// <param name="sessionId">Session ID to connect to.</param>
    /// <param name="processMessage">Processes a user message and yields server events. It receives the message as sent
    /// and the last <see cref="ContextUpdateRequest"/> read before it (null before any), and the runner puts nothing in
    /// front of the content: the handler can check the user's own text, then apply the context with
    /// <see cref="ContextEnrichment.Apply(ContextUpdateRequest?, string)"/> or not at all.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="jsonOptions">Custom JSON options. Defaults to snake_case.</param>
    /// <param name="typeInfoModifiers">Optional modifiers applied to the polymorphic type resolver (see the other
    /// constructor).</param>
    /// <param name="hitlBridge">The approver the agent's gate asks (see the other constructor).</param>
    /// <param name="httpHandler">Message handler for the connection to the host. Null uses the default handler. The
    /// runner disposes it.</param>
    public AgentHttpRunner(
        string hostUrl,
        string sessionId,
        Func<UserMessageRequest, ContextUpdateRequest?, CancellationToken, IAsyncEnumerable<ServerEvent>> processMessage,
        ILogger<AgentHttpRunner> logger,
        JsonSerializerOptions? jsonOptions = null,
        Action<JsonTypeInfo>[]? typeInfoModifiers = null,
        HitlBridge? hitlBridge = null,
        HttpMessageHandler? httpHandler = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(processMessage);
        ArgumentNullException.ThrowIfNull(logger);

        _hitl = hitlBridge;
        _processMessage = processMessage;
        _sessionId = sessionId;
        _logger = logger;
        _jsonOptions = AgentServerRunner.ApplyModifiers(
            jsonOptions ?? AgentServerRunner.DefaultJsonOpts, typeInfoModifiers);
        _http = new HttpClient(httpHandler ?? new HttpClientHandler(), disposeHandler: true)
        {
            BaseAddress = new Uri(hostUrl.TrimEnd('/')),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>
    /// Runs the agent loop: signals readiness, subscribes to the SSE inbox, and processes commands
    /// until a shutdown request or cancellation. When the inbox stream ends or cannot be reached it reconnects with
    /// backoff (sending <c>Last-Event-ID</c> when the host numbers its events); a turn in progress keeps running.
    /// </summary>
    /// <exception cref="HttpRequestException">The host refused the inbox (a 4xx other than 408/429), or
    /// <see cref="MaxReconnectAttempts"/> consecutive reconnects failed.</exception>
    public async Task RunAsync(CancellationToken ct = default)
    {
        _suspending = false;
        var deferredTurn = DeferredAnswerTurn;
        var inputTurn = AwaitingInputTurn;
        using var hitlAttachment = _hitl?.Attach(
            PostEventAsync,
            deferredTurn is null ? null : answer => _turns?.Enqueue(token => HandleTurnAsync(t => deferredTurn(answer, t), token, deliverToolEnds: true)),
            inputTurn is null ? null : answer => _turns?.Enqueue(token => HandleTurnAsync(t => inputTurn(answer, t), token, deliverToolEnds: true)));
        await PostReadyAsync(ct);
        await ProcessInboxAsync(ct);
    }

    /// <summary>
    /// Best-effort fire-and-forget event publish for out-of-band notices
    /// (e.g. a <see cref="FallbackServerEvent"/> emitted while the streaming pipeline is mid-flight).
    /// Failures are swallowed so callers can use a synchronous sink.
    /// </summary>
    public void PublishEvent(ServerEvent evt)
    {
        _ = Task.Run(() => PostEventAsync(evt, CancellationToken.None));
    }

    private async Task PostReadyAsync(CancellationToken ct)
    {
        var url = $"/api/agent/{_sessionId}/ready";
        var payload = new { session_id = _sessionId };
        var response = await _http.PostAsJsonAsync(url, payload, _jsonOptions, ct);
        response.EnsureSuccessStatusCode();
        LogReadyPosted(_sessionId);
    }

    private async Task ProcessInboxAsync(CancellationToken ct)
    {
        var attempt = 0;
        // Turns run on their own task so the inbox keeps being read — a turn waiting for approval gets its
        // hitl_response even when another message arrived first.
        _turns = new TurnQueue(ct);
        // Runs once: the waits it resumes are settled by then
        if (ResumeTurn is { } resume)
        {
            ResumeTurn = null;
            _turns.Enqueue(token => HandleTurnAsync(resume, token));
        }

        // Deferred requests a previous process left (HitlBridge.RestoreDeferred) are sent again; they hold no turn
        if (_hitl is not null)
        {
            await _hitl.ReofferDeferredAsync(ct);
        }

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                string reason;
                try
                {
                    if (await ReadInboxAsync(ct))
                    {
                        return; // shutdown request
                    }

                    reason = "stream closed";
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && IsTransient(ex))
                {
                    reason = ex.Message;
                }

                if (_receivedSinceConnect)
                {
                    attempt = 0;
                }

                attempt++;
                if (MaxReconnectAttempts is { } max && attempt > max)
                {
                    throw new HttpRequestException(
                        $"The agent inbox for session '{_sessionId}' was lost and {max} reconnect attempt(s) failed ({reason}).");
                }

                var delay = ReconnectDelay(attempt);
                LogReconnecting(reason, attempt, (long)delay.TotalMilliseconds);
                await Task.Delay(delay, ct);
            }
        }
        finally
        {
            // A turn waiting for an approval the session keeps is suspended, not denied (see AgentServerRunner)
            AgentServerRunner.StopWaits(_hitl, _turns, () => _suspending = true);

            await _turns.DisposeAsync();
            if (_hitl is not null)
            {
                _hitl.WaitStarted = null;
            }
            _turns = null;
        }
    }

    private TimeSpan ReconnectDelay(int attempt)
    {
        var factor = Math.Pow(2, Math.Min(attempt - 1, 16));
        var delay = TimeSpan.FromTicks((long)Math.Min(InitialReconnectDelay.Ticks * factor, MaxReconnectDelay.Ticks));
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    // A dropped connection or a host that is briefly down or overloaded is worth retrying; a host that refuses the
    // session (404, 401, ...) is not.
    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } code } => (int)code >= 500
            || code is System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests,
        IOException => true,
        _ => false,
    };

    /// <summary>
    /// Reads one inbox connection to its end. Returns true when a shutdown request arrived.
    /// </summary>
    private async Task<bool> ReadInboxAsync(CancellationToken ct)
    {
        var url = $"/api/agent/{_sessionId}/inbox";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(
            new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_lastEventId is not null)
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", _lastEventId);
        }

        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        _receivedSinceConnect = false;

        await foreach (var serverRequest in ReadSseRequestsAsync(reader, ct))
        {
            _receivedSinceConnect = true;
            LogRequestReceived(serverRequest.GetType().Name);

            if (serverRequest is ShutdownRequest)
            {
                return true;
            }

            if (serverRequest is ListApprovalsRequest or ForgetApprovalsRequest)
            {
                await PostEventAsync(ApprovalRequests.Answer(serverRequest, Approvals), CancellationToken.None);
                continue;
            }

            if (serverRequest is CancelRequest)
            {
                _turns?.CancelCurrent();

                // A turn waiting for the client's tools has no running turn to cancel: its calls are closed as failed right
                // here (no turn is running, so nothing interleaves) and the client gets no turn_end for it - the turn
                // already ended. Nothing is written when nothing waits.
                if (HostToolCancelTurn is { } closeHostTools)
                {
                    try
                    {
                        await foreach (var closed in closeHostTools(ct))
                        {
                            await PostEventAsync(closed, CancellationToken.None);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // The runner is stopping
                    }
                    catch (Exception ex)
                    {
                        // A failure here must not end the inbox loop: the client hears about it and the session goes on
                        LogAgentProcessingError(ex);
                        await PostEventAsync(TurnFailures.ToErrorEvent(ex, _errorClassifier), CancellationToken.None);
                    }
                }

                continue;
            }

            if (serverRequest is ContextUpdateRequest ctx)
            {
                _context = ctx;
                OnContextUpdate?.Invoke(ctx);
                continue;
            }

            if (serverRequest is HitlResponseRequest hitl)
            {
                _hitl?.Resolve(hitl);
                continue;
            }

            if (serverRequest is ElicitationResponseRequest elicitation)
            {
                // A form answer that breaks the schema is refused with its reason; the question stays open.
                if (_hitl is not null && !_hitl.ResolveElicitation(elicitation, out var refusal) && refusal is not null)
                {
                    await PostEventAsync(new ErrorEvent(refusal.Problem) { Code = ErrorCodes.InvalidElicitationContent, Id = refusal.Id }, CancellationToken.None);
                }

                continue;
            }

            if (serverRequest is ToolResultRequest toolResult)
            {
                var hostToolTurn = HostToolResultTurn;
                if (hostToolTurn is null)
                {
                    await PostEventAsync(
                        new ErrorEvent("This server does not run turns with tools the client runs, so a tool_result has nothing to answer.")
                        {
                            Code = ErrorCodes.NotSupported,
                        },
                        CancellationToken.None);
                    continue;
                }

                _turns?.Enqueue(token => HandleTurnAsync(t => hostToolTurn(toolResult, t), token), () => PostNotProcessedAsync());
                continue;
            }

            if (serverRequest is UserMessageRequest msg)
            {
                // The context in effect when the message arrived, not when its turn starts.
                var context = _context;
                if (msg.Id is { } id)
                {
                    // Before the turn is queued, so no event of the turn can come first
                    var at = DateTimeOffset.UtcNow;
                    await LogMessageAsync(log => log.AcceptedAsync(id, msg.Content, at, CancellationToken.None));
                    await PostDeliveryAsync(new UserMessageAcceptedEvent(id, msg.Content, at));
                }

                _turns?.Enqueue(
                    token => HandleTurnAsync(t => _processMessage(msg, context, t), token, messageId: msg.Id),
                    () => PostNotProcessedAsync(msg.Id));
            }
        }

        return false;
    }

    private async IAsyncEnumerable<ServerRequest> ReadSseRequestsAsync(
        StreamReader reader,
        [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            // A cancel between two lines throws, as one during a read does: ending the stream would read as a closed
            // connection and the caller would log a reconnect (or report the inbox lost) before seeing the cancel.
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                LogSseConnectionClosed();
                yield break;
            }

            if (line.StartsWith("id:", StringComparison.Ordinal))
            {
                _lastEventId = line[3..].Trim();
                continue;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue; // blank separators, "event:", comments
            }

            var json = line[5..].TrimStart();
            ServerRequest? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<ServerRequest>(json, _jsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                parsed = null;
                LogUnreadableRequest(ex.GetType().Name);
                await PostEventAsync(new ErrorEvent($"Unreadable request skipped: {ex.Message}") { Code = ErrorCodes.UnreadableRequest }, CancellationToken.None);
            }

            if (parsed is not null)
            {
                yield return parsed;
            }
        }
    }

    private async Task LogMessageAsync(Func<IUserMessageLog, Task> write)
    {
        if (MessageLog is not { } log)
        {
            return;
        }

        try
        {
            await write(log);
        }
        catch (Exception ex)
        {
            LogMessageNotRecorded(ex);
        }
    }

    // deliverToolEnds: the turn's tool_end reports a call that was already sent (a released call sent again), so a cancel that
    // arrives meanwhile must not keep the client from hearing what became of it
    private async Task HandleTurnAsync(
        Func<CancellationToken, IAsyncEnumerable<ServerEvent>> turn, CancellationToken ct, bool deliverToolEnds = false, string? messageId = null)
    {
        var turnEndSent = false;
        var failed = false;
        var completed = false;
        try
        {
            if (messageId is not null)
            {
                await LogMessageAsync(log => log.StartedAsync(messageId, CancellationToken.None));
                await PostDeliveryAsync(new TurnStartedEvent(messageId));
            }

            await foreach (var evt in turn(ct))
            {
                if (evt is TurnEndEvent)
                {
                    // A cancel that arrives during this post must neither lose the end nor have it sent twice
                    turnEndSent = true;
                    await PostDeliveryAsync(evt);
                }
                else if (deliverToolEnds && evt is ToolEndEvent)
                {
                    await PostDeliveryAsync(evt);
                }
                else
                {
                    await PostEventAsync(AgentServerRunner.ForMessage(evt, messageId), ct);
                }
            }

            completed = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Intentional cancellation via CancelRequest — fallback TurnEndEvent (StopReason "cancelled") posted in finally.
        }
        catch (Exception ex)
        {
            // Includes a cancellation the client did not ask for — an HTTP or stream timeout is a failure, not a cancel.
            failed = true;
            LogAgentProcessingError(ex);
            await PostEventAsync(AgentServerRunner.ForMessage(TurnFailures.ToErrorEvent(ex, _errorClassifier), messageId), CancellationToken.None);
        }
        finally
        {
            // A processor built on AgentResponseMapper.ToServerEvents (or TurnEndBuilder) yields a usage-populated
            // TurnEndEvent as its last event on normal completion — this is a fallback for the exception/cancellation
            // paths above that abandon the stream before it gets there. On a normal completion it means the processor
            // never ends its turns: the client gets no tokens, cost or stop reason, so say so.
            if (!turnEndSent)
            {
                if (completed)
                {
                    LogTurnEndedWithoutTurnEnd();
                }

                var stopReason = failed || !ct.IsCancellationRequested ? null
                    : _suspending ? StopReasons.Suspended
                    : StopReasons.Cancelled;
                await PostDeliveryAsync(new TurnEndEvent { StopReason = stopReason });
            }
        }
    }

    // How long a post that no cancel may interrupt waits for the host: a stalled host must not hold the turn for ever
    internal TimeSpan DeliveryTimeout { get; init; } = TimeSpan.FromSeconds(30);

    private async Task PostDeliveryAsync(ServerEvent evt)
    {
        using var limit = new CancellationTokenSource(DeliveryTimeout);
        try
        {
            await PostEventAsync(evt, limit.Token);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync(
                $"[AgentHttpRunner] Failed to post event: the host did not answer within {DeliveryTimeout.TotalSeconds:0.###} s");
        }
    }

    private async Task PostNotProcessedAsync(string? messageId = null)
    {
        foreach (var evt in AgentServerRunner.NotProcessedEvents(messageId))
        {
            await PostEventAsync(evt, CancellationToken.None);
        }
    }

    private async Task PostEventAsync(ServerEvent evt, CancellationToken ct)
    {
        var url = $"/api/agent/{_sessionId}/events";
        try
        {
            var response = await _http.PostAsJsonAsync(url, evt, _jsonOptions, ct);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync(
                $"[AgentHttpRunner] Failed to post event: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
