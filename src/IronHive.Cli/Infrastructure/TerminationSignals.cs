using System.Runtime.InteropServices;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// SIGTERM and SIGHUP (<c>timeout</c>, <c>docker stop</c>, a closed terminal) end the process through
/// <see cref="Environment.Exit"/>, so the commands the model left running are stopped. The runtime itself ends the process at
/// once, without its exit handlers. A run that is under way is cancelled first and writes its last record.
/// </summary>
internal static class TerminationSignals
{
    // docker stop waits 10 seconds before it kills.
    private static readonly TimeSpan RunEndWait = TimeSpan.FromSeconds(5);
    private static Run? _run;
    private static int _exitCode;

    /// <summary>The exit code of the signal that is ending the process; null when none is.</summary>
    public static int? ExitCode => Volatile.Read(ref _exitCode) is var code and not 0 ? code : null;

    /// <summary>Handles both signals until the result is disposed.</summary>
    public static IDisposable ExitOrderly() => new Registrations(On(PosixSignal.SIGTERM, 143), On(PosixSignal.SIGHUP, 129));

    /// <summary>A signal calls <paramref name="cancel"/> and waits a while for the result to be disposed, which says that the run has ended.</summary>
    public static IDisposable CancelFirst(Action cancel)
    {
        var run = new Run(cancel);
        Volatile.Write(ref _run, run);
        return run;
    }

    private static PosixSignalRegistration On(PosixSignal signal, int exitCode) => PosixSignalRegistration.Create(signal, context =>
    {
        context.Cancel = true;
        // A second signal does not wait.
        if (Interlocked.CompareExchange(ref _exitCode, exitCode, 0) == 0)
        {
            EndRun();
        }

        Environment.Exit(exitCode);
    });

    /// <summary>Cancels the run under way and waits for its end, at most five seconds.</summary>
    internal static void EndRun() => Volatile.Read(ref _run)?.CancelAndWait(RunEndWait);

    private sealed class Run(Action cancel) : IDisposable
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void CancelAndWait(TimeSpan limit)
        {
            cancel();
            _ended.Task.Wait(limit);
        }

        public void Dispose()
        {
            Interlocked.CompareExchange(ref _run, null, this);
            _ended.TrySetResult();
        }
    }

    private sealed class Registrations(params PosixSignalRegistration[] all) : IDisposable
    {
        public void Dispose() => Array.ForEach(all, registration => registration.Dispose());
    }
}
