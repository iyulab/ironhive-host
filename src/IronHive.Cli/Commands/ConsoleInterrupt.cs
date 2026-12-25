using IronHive.Cli.Infrastructure;

namespace IronHive.Cli.Commands;

/// <summary>
/// Ctrl+C as a cancellation: the first press cancels <see cref="Token"/> so the run ends the way a caller's token ends it,
/// a second one ends the process. A signal that ends the process (SIGTERM) cancels it too.
/// </summary>
internal sealed class ConsoleInterrupt : IDisposable
{
    private readonly CancellationTokenSource _source;
    private readonly IDisposable _termination;
    private int _presses;

    public ConsoleInterrupt(CancellationToken outer)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(outer);
        Console.CancelKeyPress += OnCancel;
        _termination = TerminationSignals.CancelFirst(_source.Cancel);
    }

    public CancellationToken Token => _source.Token;

    public void Dispose()
    {
        Console.CancelKeyPress -= OnCancel;
        _termination.Dispose();
        _source.Dispose();
    }

    private void OnCancel(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        if (Interlocked.Increment(ref _presses) > 1)
        {
            // Not the system's own end of the process: the commands the model left running are stopped on this way out.
            Environment.Exit(RunOutcome.Cancelled);
        }

        Console.Error.WriteLine("Interrupting... (press Ctrl+C again to force exit)");
        _source.Cancel();
    }
}
