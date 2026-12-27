using AwesomeAssertions;
using IronHive.Cli.Infrastructure;
using LMSupply;

namespace IronHive.Host.Tests.Cli;

/// <summary>What the CLI says about local inference: before it is used (doctor) and while its first use downloads.</summary>
public class LocalInferenceReportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(2_900_000_000L, "the first run downloads 2.9 GB")]
    [InlineData(null, "size unknown")]
    public async Task AModelThatIsNotHere_IsAWarningWithItsSize_AndIsNotLoaded(long? remaining, string said)
    {
        var result = await LocalInferenceCheck.RunAsync(
            _ => Task.FromResult(remaining), _ => throw new InvalidOperationException("a check must not download"), Ct);

        result.IsWarning.Should().BeTrue();
        result.Failed.Should().BeFalse();
        result.Text.Should().Contain("not tested").And.Contain(said);
    }

    [Fact]
    public async Task AModelThatIsHere_PassesOnlyWhenItLoads()
    {
        var loads = await LocalInferenceCheck.RunAsync(_ => Task.FromResult<long?>(0), _ => Task.CompletedTask, Ct);
        var fails = await LocalInferenceCheck.RunAsync(
            _ => Task.FromResult<long?>(0), _ => throw new InvalidOperationException("libx.so.1: cannot open shared object file"), Ct);

        (loads.Failed || loads.IsWarning).Should().BeFalse();
        fails.Failed.Should().BeTrue();
        fails.Text.Should().Contain("libx.so.1");
    }

    [Theory]
    [InlineData(0L, "downloaded; not in use")]
    [InlineData(5_000_000L, "first use downloads 5 MB")]
    public async Task WhatARunWouldNotUse_IsToldAndIsNoFinding(long remaining, string said)
    {
        var result = await LocalInferenceCheck.RunAsync(_ => Task.FromResult<long?>(remaining), load: null, Ct);

        (result.Failed || result.IsWarning).Should().BeFalse();
        result.Text.Should().Contain(said);
    }

    [Fact]
    public void ADownload_IsToldWhenAFileStarts_AndEveryTenSeconds()
    {
        var time = new Clock();
        using var written = new StringWriter();
        var progress = new LocalModelProgress(written, time);

        progress.Report(At(0));
        progress.Report(At(100_000_000));
        time.Advance(TimeSpan.FromSeconds(11));
        progress.Report(At(1_000_000_000));
        progress.Report(new DownloadProgress { FileName = "m.gguf", Phase = DownloadPhase.Loading });

        Lines(written).Should().HaveCount(3);
        Lines(written)[0].Should().Contain("m.gguf (2.0 GB)");
        Lines(written)[1].Should().Contain("50 % of 2.0 GB");
        Lines(written)[2].Should().Contain("Loading");
    }

    [Fact]
    public void AModelThatIsAlreadyHere_LoadsWithoutALine()
    {
        using var written = new StringWriter();
        var progress = new LocalModelProgress(written, new Clock());

        progress.Report(new DownloadProgress { FileName = "m.gguf", Phase = DownloadPhase.Complete, BytesDownloaded = 5, TotalBytes = 5 });
        progress.Report(new DownloadProgress { FileName = "m.gguf", Phase = DownloadPhase.Loading });

        written.ToString().Should().BeEmpty();
    }

    private static DownloadProgress At(long bytes) =>
        new() { FileName = "m.gguf", Phase = DownloadPhase.Downloading, BytesDownloaded = bytes, TotalBytes = 2_000_000_000 };

    private static string[] Lines(StringWriter written) => written.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private sealed class Clock : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan by) => _now += by.Ticks;
    }
}
