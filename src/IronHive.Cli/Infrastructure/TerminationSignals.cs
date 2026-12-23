using System.Runtime.InteropServices;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// SIGTERM and SIGHUP (<c>timeout</c>, <c>docker stop</c>, a closed terminal) end the process through
/// <see cref="Environment.Exit"/>, so the commands the model left running are stopped. The runtime itself ends the process at
/// once, without its exit handlers.
/// </summary>
internal static class TerminationSignals
{
    /// <summary>Handles both signals until the result is disposed.</summary>
    public static IDisposable ExitOrderly() => new Registrations(On(PosixSignal.SIGTERM, 143), On(PosixSignal.SIGHUP, 129));

    private static PosixSignalRegistration On(PosixSignal signal, int exitCode) => PosixSignalRegistration.Create(signal, context =>
    {
        context.Cancel = true;
        Environment.Exit(exitCode);
    });

    private sealed class Registrations(params PosixSignalRegistration[] all) : IDisposable
    {
        public void Dispose() => Array.ForEach(all, registration => registration.Dispose());
    }
}
