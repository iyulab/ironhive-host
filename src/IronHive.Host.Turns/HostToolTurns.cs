using System.Runtime.CompilerServices;
using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Server;

/// <summary>
/// Turns that offer the model tools the client runs (<see cref="TurnOptions.HostTools"/>): the turn ends
/// <see cref="StopReasons.AwaitingHostTools"/> with the calls pending, the client answers every one of them in a single
/// <see cref="ToolResultRequest"/>, and the turn goes on - on the same agent loop, history and recorder as any other turn.
/// </summary>
/// <remarks>
/// <para>One instance serves one session. Turns run one at a time (the runners queue them), so the state needs no lock.</para>
/// <para>
/// What it adds on top of a plain turn, all at the event level so the runners and the event mapper stay as they are:
/// it marks the calls of declared tools (<see cref="ToolStartEvent.HostRun"/>); it remembers the waiting turn's options, so
/// the continuation offers the same declarations; it refuses what does not fit the wait without losing the wait
/// (<see cref="ErrorCodes.NoPendingHostTools"/>, <see cref="ErrorCodes.HostResultsMismatch"/>,
/// <see cref="ErrorCodes.HostToolsPending"/>); and it closes a round that mixed a tool the server runs with a tool the
/// client runs - the agent returns such a round whole, none of its calls run - by answering every call of it with a
/// <see cref="ToolRefusalCodes.MixedRound"/> failure and going on in the same turn, so the model calls them in separate rounds.
/// </para>
/// </remarks>
public sealed class HostToolTurns
{
    /// <summary>How many mixed rounds one turn closes before it ends as a step limit instead of going on.</summary>
    private const int MaxMixedRoundClosings = 3;

    private const string MixedRoundText =
        "None of these calls was run: a round may call tools the server runs or tools the client runs, not both. Call them in separate rounds.";

    private const string CancelledText = "The client cancelled before it answered this call.";

    private readonly IAgentLoop _loop;
    private readonly Func<IAsyncEnumerable<AgentResponseChunk>, CancellationToken, IAsyncEnumerable<ServerEvent>> _toEvents;
    private readonly ITurnRecorder? _recorder;
    // Turns run one at a time, but a cancel is handled on the reader loop while a queued tool_result may be starting: both
    // read and clear this, so the wait is TAKEN atomically (Interlocked) and the loser reports nothing pending.
    private Waiting? _waiting;

    /// <param name="loop">The session's loop; its registered tools (<see cref="IAgentLoop.Tools"/>, read again for every turn - an
    /// MCP server can add or drop tools while the session runs) are what <c>tool_names</c> selects from and the names a
    /// declaration may not take.</param>
    /// <param name="toEvents">Turns the loop's chunks into the events the client reads (the host's mapper, with its pricing and
    /// execution log).</param>
    /// <param name="recorder">The session's recorder, when the session is recorded.</param>
    public HostToolTurns(
        IAgentLoop loop,
        Func<IAsyncEnumerable<AgentResponseChunk>, CancellationToken, IAsyncEnumerable<ServerEvent>> toEvents,
        ITurnRecorder? recorder = null)
    {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(toEvents);
        _loop = loop;
        _toEvents = toEvents;
        _recorder = recorder;
    }

    /// <summary>A turn ended <see cref="StopReasons.AwaitingHostTools"/> and its calls are not answered yet.</summary>
    public bool IsAwaiting => Volatile.Read(ref _waiting) is not null;

    private sealed record PendingCall(string CallId, string Tool, bool HostRun);

    private sealed record Waiting(ChatOptions? Options, IReadOnlySet<string> HostToolNames, IReadOnlyList<PendingCall> Calls);

    /// <summary>
    /// Runs a user turn. While a turn waits for host tools the message is refused
    /// (<see cref="ErrorCodes.HostToolsPending"/>) and the wait stays; a declaration the server cannot honour throws
    /// <see cref="InvalidHostToolsException"/> before anything starts, as an unknown tool name does.
    /// </summary>
    public async IAsyncEnumerable<ServerEvent> RunAsync(UserMessageRequest message, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (Volatile.Read(ref _waiting) is { } pending)
        {
            yield return new ErrorEvent(
                $"A turn is waiting for the client's tools ({string.Join(", ", pending.Calls.Select(c => c.CallId))}). Answer them with a tool_result " +
                "(or cancel) before sending another message.")
            {
                Code = ErrorCodes.HostToolsPending,
            };
            yield break;
        }

        // The tools registered right now: `IAgentLoop.Tools` is a snapshot, and the set can change while the session runs.
        var options = TurnOptionsMapper.ToChatOptions(message.Options, _loop.Tools);
        var hostToolNames = (message.Options?.HostTools ?? []).Where(t => t is not null).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        if (_recorder is not null)
        {
            _recorder.HostToolNames = hostToolNames;
        }

        IAsyncEnumerable<ServerEvent> Start()
        {
            var chunks = _loop.RunStreamingAsync(message.Content, options, cancellationToken);
            if (_recorder is not null)
            {
                chunks = _recorder.RecordAsync(message.Content, chunks, cancellationToken);
            }

            return _toEvents(chunks, cancellationToken);
        }

        // Nothing declared: the turn is exactly what it was before host tools existed.
        if (hostToolNames.Count == 0)
        {
            await foreach (var evt in Start().WithCancellation(cancellationToken))
            {
                yield return evt;
            }

            yield break;
        }

        await foreach (var evt in Rounds(Start, options, hostToolNames, cancellationToken))
        {
            yield return evt;
        }
    }

    /// <summary>
    /// Takes the client's answer to the waiting turn's calls and continues that turn. A request that does not fit - nothing
    /// waits, or the results are not exactly the pending calls - is refused with an <see cref="ErrorEvent"/> and the wait stays.
    /// </summary>
    public async IAsyncEnumerable<ServerEvent> ContinueAsync(ToolResultRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Volatile.Read(ref _waiting) is not { } waiting)
        {
            yield return NoPendingHostTools();
            yield break;
        }

        var results = (request.Results ?? []).Where(r => r is not null).ToList();
        if (Mismatch(waiting, request.Results ?? [], results) is { } problem)
        {
            yield return new ErrorEvent(problem) { Code = ErrorCodes.HostResultsMismatch };
            yield break;
        }

        // Take the wait: a cancel handled on the reader loop may have closed it since it was read
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _waiting, null, waiting), waiting))
        {
            yield return NoPendingHostTools();
            yield break;
        }

        if (_recorder is not null)
        {
            _recorder.HostToolNames = waiting.HostToolNames;
        }

        var byId = results.ToDictionary(r => r.CallId, StringComparer.Ordinal);
        await AppendResultsAsync(waiting.Calls.Select(c => (c.CallId, byId[c.CallId].Output, byId[c.CallId].IsError, true)).ToList(), refusal: null, cancellationToken);

        await foreach (var evt in Rounds(() => Continue(waiting.Options, cancellationToken), waiting.Options, waiting.HostToolNames, cancellationToken))
        {
            yield return evt;
        }
    }

    /// <summary>
    /// Continues a turn from a history that already holds the client's answer: the loop's history ends with the tool message
    /// that answers the model's last calls (a server that keeps no history loaded the client's conversation, answer included,
    /// with <see cref="ClientHistory.ToChatMessages"/>). <paramref name="options"/> are the turn's options as the client sent
    /// them again - the declarations of its tools above all, since nothing of the waiting turn was kept - and the turn goes
    /// on by the same rules as <see cref="ContinueAsync(ToolResultRequest, CancellationToken)"/>: a call of a declared tool
    /// ends it waiting again, a mixed round is closed, a tool mode that forces a call does not carry over.
    /// </summary>
    /// <exception cref="InvalidOperationException">The history does not end with a tool message, or a turn of this instance is
    /// waiting.</exception>
    /// <exception cref="InvalidHostToolsException">A declaration the server cannot honour.</exception>
    public IAsyncEnumerable<ServerEvent> ResumeAsync(TurnOptions? options, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _waiting) is not null)
        {
            throw new InvalidOperationException("A turn of this instance is waiting; answer it with a tool_result instead.");
        }

        if (_loop.History.Count == 0 || _loop.History[^1].Role != ChatRole.Tool)
        {
            throw new InvalidOperationException("The history does not end with the answer to the model's calls, so there is no turn to go on with.");
        }

        // Checked before anything streams, as a user turn's are
        var chatOptions = TurnOptionsMapper.ToChatOptions(options, _loop.Tools);
        var hostToolNames = (options?.HostTools ?? []).Where(t => t is not null).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        if (_recorder is not null)
        {
            _recorder.HostToolNames = hostToolNames;
        }

        return Rounds(() => Continue(chatOptions, cancellationToken), chatOptions, hostToolNames, cancellationToken);
    }

    /// <summary>
    /// A client's cancel while calls are pending: they are closed as failed so the conversation stays valid, and the wait
    /// ends. Nothing to do (no events) when nothing waits.
    /// </summary>
    public IAsyncEnumerable<ServerEvent> CancelAsync(CancellationToken cancellationToken = default) =>
        CloseWaitingAsync(CancelledText, cancellationToken);

    /// <summary>
    /// Closes the calls a turn is waiting for as failed with <paramref name="reason"/> (the model reads it), so the conversation
    /// stays valid when something else has to run on it first - a deferred approval's turn, say. The wait ends; nothing happens
    /// (no events) when nothing waits.
    /// </summary>
    public async IAsyncEnumerable<ServerEvent> CloseWaitingAsync(string reason, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        // Take the wait (the loser of a race with a queued tool_result finds nothing and writes nothing)
        if (Interlocked.Exchange(ref _waiting, null) is not { } waiting)
        {
            yield break;
        }

        await AppendResultsAsync([.. waiting.Calls.Select(c => (c.CallId, reason, true, true))], refusal: null, cancellationToken);
        foreach (var call in waiting.Calls)
        {
            yield return new ToolEndEvent(call.Tool, false, reason, call.CallId);
        }
    }

    // One turn as the client sees it: the rounds the agent returns, with a mixed round closed in between, ending in one
    // TurnEndEvent that carries the sum of what the rounds cost.
    private async IAsyncEnumerable<ServerEvent> Rounds(
        Func<IAsyncEnumerable<ServerEvent>> first,
        ChatOptions? options,
        IReadOnlySet<string> hostToolNames,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var next = first;
        TurnEndEvent? total = null;
        var closings = 0;
        while (true)
        {
            var started = new List<PendingCall>();
            var ended = new HashSet<string>(StringComparer.Ordinal);
            TurnEndEvent? end = null;
            await foreach (var evt in next().WithCancellation(cancellationToken))
            {
                switch (evt)
                {
                    case ToolStartEvent { CallId: { } startedId } start:
                        var hostRun = hostToolNames.Contains(start.Tool);
                        started.Add(new PendingCall(startedId, start.Tool, hostRun));
                        yield return hostRun ? start with { HostRun = true } : start;
                        break;
                    case ToolEndEvent { CallId: { } endedId }:
                        ended.Add(endedId);
                        yield return evt;
                        break;
                    case TurnEndEvent turnEnd:
                        end = turnEnd; // held: the turn may go on
                        break;
                    default:
                        yield return evt;
                        break;
                }
            }

            if (end is not null)
            {
                total = Merge(total, end);
            }

            var pending = started.Where(c => !ended.Contains(c.CallId)).ToList();
            if (end is { StopReason: StopReasons.AwaitingHostTools } && pending.Count > 0 && pending.All(c => c.HostRun))
            {
                Volatile.Write(ref _waiting, new Waiting(options, hostToolNames, pending));
            }
            else if (end is { StopReason: StopReasons.StepLimit } && pending.Any(c => c.HostRun) && pending.Any(c => !c.HostRun))
            {
                // Every call of the round is open in the transcript (the recorder leaves the whole mixed round open), so each gets
                // its failure there and in the model's history - the transcript says «not run», as the model was told.
                var closed = new List<(string CallId, string Text, bool IsError, bool Record)>();
                foreach (var call in pending)
                {
                    closed.Add((call.CallId, MixedRoundText, true, true));
                }

                await AppendResultsAsync(closed, ToolRefusalCodes.MixedRound, cancellationToken);
                foreach (var call in pending)
                {
                    yield return new ToolEndEvent(call.Tool, false, MixedRoundText, call.CallId) { Refusal = ToolRefusalCodes.MixedRound };
                }

                if (closings++ < MaxMixedRoundClosings)
                {
                    next = () => Continue(options, cancellationToken);
                    continue;
                }
            }

            if (total is not null)
            {
                yield return total;
            }

            yield break;
        }
    }

    private static ErrorEvent NoPendingHostTools() => new("No turn is waiting for the client's tools, so a tool_result has nothing to answer.")
    {
        Code = ErrorCodes.NoPendingHostTools,
    };

    // A tool mode that FORCES a call (`require_any`, `require:<tool>`) is for the turn's first request only: carried onto the
    // continuation it would make the model call a client tool again, and the turn could never finish.
    private static ChatOptions? ForContinuation(ChatOptions? options)
    {
        if (options?.ToolMode is not RequiredChatToolMode)
        {
            return options;
        }

        var copy = options.Clone();
        copy.ToolMode = ChatToolMode.Auto;
        return copy;
    }

    private IAsyncEnumerable<ServerEvent> Continue(ChatOptions? options, CancellationToken cancellationToken)
    {
        var chunks = _loop.ContinueStreamingAsync(ForContinuation(options), cancellationToken);
        if (_recorder is not null)
        {
            chunks = _recorder.RecordContinuationAsync(chunks, cancellationToken);
        }

        return _toEvents(chunks, cancellationToken);
    }

    // The results go into the history as one tool message and into the session, in the order the model called them; a
    // failure carries an exception so providers with an error flag set it (the text the model reads is the result).
    private async Task AppendResultsAsync(IReadOnlyList<(string CallId, string Output, bool IsError, bool Record)> results,
        string? refusal, CancellationToken cancellationToken)
    {
        var message = new ChatMessage(ChatRole.Tool, [.. results.Select(r => (AIContent)new FunctionResultContent(r.CallId, r.Output)
        {
            Exception = r.IsError ? new HostToolFailedException(r.Output) : null,
        })]);
        var history = _loop.History.ToList();
        history.Add(message);
        await _loop.InitializeHistoryAsync(history, cancellationToken);

        if (_recorder is not null)
        {
            foreach (var (callId, output, isError, record) in results)
            {
                if (record)
                {
                    await _recorder.WriteHostResultAsync(callId, output, isError, refusal, cancellationToken);
                }
            }
        }
    }

    private static string? Mismatch(Waiting waiting, IReadOnlyList<HostToolResult?> sent, List<HostToolResult> results)
    {
        var pendingIds = waiting.Calls.Select(c => c.CallId).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var repeated = new List<string>();
        foreach (var result in results)
        {
            if (!seen.Add(result.CallId ?? string.Empty))
            {
                repeated.Add(result.CallId ?? string.Empty);
            }
        }

        var missing = pendingIds.Where(id => !seen.Contains(id)).ToList();
        var unknown = seen.Where(id => !pendingIds.Contains(id, StringComparer.Ordinal)).ToList();
        var empty = sent.Count - results.Count;
        if (missing.Count == 0 && unknown.Count == 0 && repeated.Count == 0 && empty == 0)
        {
            return null;
        }

        var parts = new List<string> { $"A tool_result must answer every pending call exactly once (pending: {string.Join(", ", pendingIds)})." };
        if (missing.Count > 0)
        {
            parts.Add($"Missing: {string.Join(", ", missing)}.");
        }

        if (unknown.Count > 0)
        {
            parts.Add($"Not pending: {string.Join(", ", unknown)}.");
        }

        if (repeated.Count > 0)
        {
            parts.Add($"Repeated: {string.Join(", ", repeated)}.");
        }

        if (empty > 0)
        {
            parts.Add("An entry is empty.");
        }

        parts.Add("The wait is still open.");
        return string.Join(' ', parts);
    }

    private static TurnEndEvent Merge(TurnEndEvent? total, TurnEndEvent end)
    {
        if (total is null)
        {
            return end;
        }

        return end with
        {
            InputTokens = Sum(total.InputTokens, end.InputTokens),
            OutputTokens = Sum(total.OutputTokens, end.OutputTokens),
            CachedInputTokens = Sum(total.CachedInputTokens, end.CachedInputTokens),
            CacheWriteInputTokens = Sum(total.CacheWriteInputTokens, end.CacheWriteInputTokens),
            DurationMs = Sum(total.DurationMs, end.DurationMs),
            CostUsd = total.CostUsd is { } a && end.CostUsd is { } b ? a + b : null,
        };
    }

    private static long? Sum(long? a, long? b) => a is null ? b : b is null ? a : a + b;
}
