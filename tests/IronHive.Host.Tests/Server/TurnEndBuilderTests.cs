using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace IronHive.Host.Tests.Server;

public class TurnEndBuilderTests
{
    private static readonly TokenMeter.ModelInfo Pricing = new()
    {
        ModelId = "priced-model",
        InputPricePerMillion = 2m,
        OutputPricePerMillion = 10m,
        CacheReadPricePerMillion = 0.5m,
    };

    [Fact]
    public void Build_TwoLoopStreamsInOneTurn_SumsBothAndKeepsTheLastStopReason()
    {
        // A host that retries: the first attempt ends at the output limit, the second completes
        var end = new TurnEndBuilder(Pricing);
        end.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 1000, OutputTokens = 100, CachedInputTokens = 400 } });
        end.Add(new AgentResponseChunk { Turn = new TurnRecord { Content = "", StopReason = TurnStopReason.OutputLimit } });
        end.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 2000, OutputTokens = 50 } });
        end.Add(new AgentResponseChunk { Turn = new TurnRecord { Content = "done", StopReason = TurnStopReason.Completed } });

        var built = end.Build();

        built.InputTokens.Should().Be(3000);
        built.OutputTokens.Should().Be(150);
        built.CachedInputTokens.Should().Be(400);
        // (600 x 2 + 400 x 0.5 + 100 x 10) / 1M + (2000 x 2 + 50 x 10) / 1M
        built.CostUsd.Should().Be(0.0069m);
        built.StopReason.Should().Be(StopReasons.Completed);
    }

    [Fact]
    public void Build_DurationCountsFromTheBuilder()
    {
        var clock = new FakeTimeProvider();
        var end = new TurnEndBuilder(timeProvider: clock);
        clock.Advance(TimeSpan.FromMilliseconds(1250));

        end.Build().DurationMs.Should().Be(1250);
    }

    [Fact]
    public void Build_NothingAdded_HasNoUsageCostOrStopReason()
    {
        var built = new TurnEndBuilder(Pricing).Build();

        built.InputTokens.Should().BeNull();
        built.OutputTokens.Should().BeNull();
        built.CostUsd.Should().BeNull();
        built.StopReason.Should().BeNull();
    }

    [Fact]
    public async Task ToServerEvents_TurnEndIsTheBuildersForTheSameChunks()
    {
        AgentResponseChunk[] chunks =
        [
            new() { TextDelta = "partial" },
            new() { Usage = new TokenUsage { InputTokens = 100, OutputTokens = 20, CachedInputTokens = 60 } },
            new() { Turn = new TurnRecord { Content = "partial", StopReason = TurnStopReason.OutputLimit } },
        ];
        var builder = new TurnEndBuilder(Pricing);
        foreach (var chunk in chunks)
        {
            builder.Add(chunk);
        }

        TurnEndEvent? mapped = null;
        await foreach (var evt in Stream(chunks).ToServerEvents(Pricing, ct: TestContext.Current.CancellationToken))
        {
            mapped = evt as TurnEndEvent ?? mapped;
        }

        mapped.Should().BeEquivalentTo(builder.Build(), o => o.Excluding(e => e.DurationMs));
    }

    private static async IAsyncEnumerable<AgentResponseChunk> Stream(IEnumerable<AgentResponseChunk> chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }
}
