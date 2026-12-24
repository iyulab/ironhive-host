namespace IronHive.Cli.Commands;

/// <summary>
/// Ctrl+C in an interactive session. While an answer is written it stops that answer and the session goes on; while the
/// session waits for input it ends the session. A second press before the first one took effect ends the process.
/// </summary>
internal sealed class SessionInterrupt : IDisposable
{
    private readonly Lock _state = new();
    private readonly CancellationTokenSource _session;
    private readonly Action<string> _say;
    private readonly Action _forceExit;
    private readonly bool _listens;
    private TurnScope? _turn;
    private int _presses;

    public SessionInterrupt(Action<string> say, CancellationToken outer)
        : this(say, () => Environment.Exit(RunOutcome.Cancelled), outer)
    {
        _listens = true;
        Console.CancelKeyPress += OnCancelKey;
    }

    // Without the console's own signal: a test presses by calling Press.
    internal SessionInterrupt(Action<string> say, Action forceExit, CancellationToken outer)
    {
        _session = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _say = say;
        _forceExit = forceExit;
    }

    /// <summary>Cancelled when the session ends: a press while no answer is written, or the caller's token.</summary>
    public CancellationToken Session => _session.Token;

    /// <summary>Starts an answer: until the scope is disposed a press cancels its token only.</summary>
    public TurnScope BeginTurn()
    {
        lock (_state)
        {
            _presses = 0;
            return _turn = new TurnScope(this, CancellationTokenSource.CreateLinkedTokenSource(_session.Token));
        }
    }

    internal void Press()
    {
        CancellationTokenSource target;
        string said;
        lock (_state)
        {
            if (++_presses > 1)
            {
                target = _session;
                said = string.Empty;
            }
            else
            {
                (target, said) = _turn is { } turn
                    ? (turn.Source, "Stopping this answer... (press Ctrl+C again to force exit)")
                    : (_session, "Ending the session... (press Ctrl+C again to force exit)");
            }
        }

        if (said.Length == 0)
        {
            // Not the system's own end of the process: the commands the model left running are stopped on this way out.
            _forceExit();
            return;
        }

        _say(said);
        try
        {
            target.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The answer ended between the press and here: there is nothing left to stop.
        }
    }

    public void Dispose()
    {
        if (_listens)
        {
            Console.CancelKeyPress -= OnCancelKey;
        }

        _session.Dispose();
    }

    private void OnCancelKey(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        Press();
    }

    private void EndTurn(TurnScope turn)
    {
        lock (_state)
        {
            if (ReferenceEquals(_turn, turn))
            {
                _turn = null;
                _presses = 0;
            }
        }
    }

    /// <summary>One answer being written.</summary>
    internal sealed class TurnScope(SessionInterrupt owner, CancellationTokenSource source) : IDisposable
    {
        internal CancellationTokenSource Source { get; } = source;

        public CancellationToken Token { get; } = source.Token;

        public void Dispose()
        {
            owner.EndTurn(this);
            Source.Dispose();
        }
    }
}
