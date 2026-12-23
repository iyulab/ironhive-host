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
    public void Build_ReportsWhatEachRequestCost_OnceAndAlsoWhenTheTurnWasCutShort()
    {
        AgentResponseChunk Request(long input) => new()
        {
            RequestUsage = new TokenUsage { InputTokens = input, OutputTokens = 10, CachedInputTokens = 100, CacheWriteInputTokens = 50 },
        };
        var whole = new TurnEndBuilder(Pricing);
        whole.Add(Request(1000));
        whole.Add(Request(2000));
        whole.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 3000, OutputTokens = 20, CachedInputTokens = 200, CacheWriteInputTokens = 100 } });
        var cut = new TurnEndBuilder(Pricing);
        cut.Add(Request(1000));
        cut.Add(Request(2000));

        foreach (var built in new[] { whole.Build(), cut.Build() })
        {
            built.InputTokens.Should().Be(3000);
            built.OutputTokens.Should().Be(20);
            built.CachedInputTokens.Should().Be(200);
            built.CacheWriteInputTokens.Should().Be(100);
            built.CostUsd.Should().BeGreaterThan(0);
        }

        cut.Build().CostUsd.Should().Be(whole.Build().CostUsd);
    }

    [Fact]
    public void Build_AnAttemptThatFailedBeforeTheOneThatEnded_IsInTheTokensAndInTheCost()
    {
        var end = new TurnEndBuilder(Pricing);
        end.Add(new AgentResponseChunk { RequestUsage = new TokenUsage { InputTokens = 1000, OutputTokens = 100 } });
        end.Add(new AgentResponseChunk { RequestUsage = new TokenUsage { InputTokens = 2000, OutputTokens = 50 } });
        end.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 2000, OutputTokens = 50 } });

        var built = end.Build();

        built.InputTokens.Should().Be(3000);
        built.OutputTokens.Should().Be(150);
        built.CostUsd.Should().Be(0.0075m);
    }

    [Fact]
    public void Build_CacheReadsNobodyReported_AreAbsent_AndReportedZeroIsZero()
    {
        var silent = new TurnEndBuilder();
        silent.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 10, OutputTokens = 1 } });
        var none = new TurnEndBuilder();
        none.Add(new AgentResponseChunk { Usage = new TokenUsage { InputTokens = 10, OutputTokens = 1, CachedInputTokens = 0 } });

        silent.Build().CachedInputTokens.Should().BeNull();
        none.Build().CachedInputTokens.Should().Be(0);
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
