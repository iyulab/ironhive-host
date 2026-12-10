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
    private long _inputTokens;
    private long _outputTokens;
    private long _cachedInputTokens;
    private decimal? _cost;
    private bool _hasUsage;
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

        if (chunk.Usage is not null)
        {
            // Each round trip's final chunk carries that round trip's own usage: tool-calling turns make several.
            _inputTokens += chunk.Usage.InputTokens;
            _outputTokens += chunk.Usage.OutputTokens;
            _cachedInputTokens += chunk.Usage.CachedInputTokens;
            _hasUsage = true;
            // Priced per round trip: a long-context tier is decided by one request's prompt, not the turn's sum
            _cost = _cost is { } sum && chunk.Usage.CostAt(_pricing) is { } roundCost ? sum + roundCost : null;
        }

        if (chunk.Turn is not null)
        {
            _stopReason = chunk.Turn.StopReason;
        }
    }

    /// <summary>The turn's end as the chunks added so far describe it.</summary>
    public TurnEndEvent Build()
    {
        var end = _hasUsage ? new TurnEndEvent(_inputTokens, _outputTokens) : new TurnEndEvent();
        return end with
        {
            CachedInputTokens = _hasUsage && _cachedInputTokens > 0 ? _cachedInputTokens : null,
            StopReason = _stopReason is { } reason ? TurnWireNames.Of(reason) : null,
            DurationMs = (long)_time.GetElapsedTime(_started).TotalMilliseconds,
            CostUsd = _hasUsage ? _cost : null,
        };
    }
}
