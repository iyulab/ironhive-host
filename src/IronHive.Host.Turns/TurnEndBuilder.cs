using IronHive.Agent.Loop;
using IronHive.Host.Protocol;

namespace IronHive.Host.Server;

/// <summary>
/// Builds a turn's <see cref="TurnEndEvent"/> from the chunks of one or more loop streams: the usage summed over every
/// round trip, each round trip priced on its own, the last stop reason seen and the time since the builder was made.
/// <see cref="AgentResponseMapper.ToServerEvents(IAsyncEnumerable{AgentResponseChunk}, TokenMeter.ModelInfo?, IExecutionLogger?, CancellationToken)"/>
/// uses it for a single stream; a host whose turn is several streams (retries, steps after the reply) feeds every
/// stream's chunks to one builder and yields <see cref="Build"/> once, after its own steps.
/// </summary>
public sealed class TurnEndBuilder
{
    private readonly TokenMeter.ModelInfo? _pricing;
    private readonly TimeProvider _time;
    private readonly long _started;
    private TokenUsage? _usage;
    private decimal? _cost;

    // The requests of the turn that has not reported yet. Its report is their sum, and does not know those of an attempt that
    // failed before it.
    private TokenUsage? _requests;
    private decimal? _requestsCost;
    private TurnStopReason? _stopReason;

    /// <summary>Starts a turn's end; its duration counts from here.</summary>
    /// <param name="pricing">The model's catalog entry (<c>TokenMeter.ModelCatalog.FindModel</c>); null leaves the cost
    /// unknown.</param>
    /// <param name="timeProvider">The clock for <see cref="TurnEndEvent.DurationMs"/>; <see cref="TimeProvider.System"/>
    /// when null.</param>
    public TurnEndBuilder(TokenMeter.ModelInfo? pricing = null, TimeProvider? timeProvider = null)
    {
        _pricing = pricing;
        _time = timeProvider ?? TimeProvider.System;
        _started = _time.GetTimestamp();
        _cost = pricing is null ? null : 0m;
    }

    /// <summary>Takes a chunk's usage and, when it ends a turn of the loop, its stop reason.</summary>
    public void Add(AgentResponseChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        // Priced per request where the stream reports each: a long-context tier is decided by one request's prompt, not by the
        // turn's sum.
        if (chunk.RequestUsage is { } request)
        {
            _requestsCost = _requests is null ? request.CostAt(_pricing) : _requestsCost + request.CostAt(_pricing);
            _requests = Sum(_requests, request);
        }

        if (chunk.Usage is { } usage)
        {
            _cost += _requests is null ? usage.CostAt(_pricing) : _requestsCost;
            _usage = Sum(_usage, _requests ?? usage);
            _requests = null;
        }

        if (chunk.Turn is not null)
        {
            _stopReason = chunk.Turn.StopReason;
        }
    }

    /// <summary>The turn's end as the chunks added so far describe it.</summary>
    public TurnEndEvent Build()
    {
        // A turn cut short has requests nothing summed up: they were made and are paid for.
        var usage = Sum(_usage, _requests);
        var cost = _requests is null ? _cost : _cost + _requestsCost;
        var end = usage is null ? new TurnEndEvent() : new TurnEndEvent(usage.InputTokens, usage.OutputTokens);
        return end with
        {
            CachedInputTokens = usage?.CachedInputTokens,
            CacheWriteInputTokens = usage?.CacheWriteInputTokens,
            StopReason = _stopReason is { } reason ? TurnWireNames.Of(reason) : null,
            DurationMs = (long)_time.GetElapsedTime(_started).TotalMilliseconds,
            CostUsd = usage is null ? null : cost,
        };
    }

    private static TokenUsage? Sum(TokenUsage? a, TokenUsage? b) => a is null ? b : b is null ? a : a + b;
}
