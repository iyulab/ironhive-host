using AwesomeAssertions;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;

namespace IronHive.Host.Tests.Cli;

/// <summary>A signal that ends the process lets the run under way write its last record first.</summary>
public class TerminationSignalsTests
{
    [Fact]
    public async Task ARunUnderWay_IsCancelled_AndItsEndIsWaitedFor()
    {
        var ct = TestContext.Current.CancellationToken;
        var written = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Task.Run(async () =>
        {
            using var interrupt = new ConsoleInterrupt(ct);
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, interrupt.Token);
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(100, ct);
                written = true;
            }
        }, ct);
        await started.Task;

        await Task.Run(TerminationSignals.EndRun, ct);

        written.Should().BeTrue();
        await run;
        TerminationSignals.ExitCode.Should().BeNull("no signal came");
    }
}
