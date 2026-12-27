using System.Runtime.CompilerServices;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Agent.Tracking;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Tests.Config;
using IronHive.Host.Tests.Infrastructure;
using IronHive.Host.Update;
using Microsoft.Extensions.AI;
using NSubstitute;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;

namespace IronHive.Host.Tests.Cli;

/// <summary>Ctrl+C in an interactive session: it stops the answer being written, or ends a session that waits for input.</summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class InteractiveInterruptTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Directory.CreateTempSubdirectory("ironhive-interrupt-").FullName;
    private readonly IAnsiConsole _console = AnsiConsole.Console;
    private readonly StringWriter _written = new();
    private readonly List<string> _prompts = [];
    private SessionInterrupt? _interrupt;
    private int _forced;

    public void Dispose()
    {
        AnsiConsole.Console = _console;
        _written.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task WhileAnAnswerIsWritten_ItStopsThatAnswer_AndTheNextQuestionIsAnswered()
    {
        var code = await RunAsync(["first", "second", "exit"], onFirstAnswer: () => _interrupt!.Press());

        code.Should().Be(0);
        _prompts.Should().Equal("first", "second");
        _written.ToString().Should().Contain("Answer stopped. Ready for next input.").And.Contain("Goodbye!");
        _forced.Should().Be(0);
    }

    [Fact]
    public async Task AtThePrompt_ItEndsTheSession()
    {
        // Nothing more is typed after the first question: the prompt waits until Ctrl+C.
        var code = await RunAsync(["second"], onWaiting: () => _interrupt!.Press());

        code.Should().Be(0);
        _prompts.Should().Equal("second");
        _written.ToString().Should().Contain("Goodbye!").And.NotContain("Answer stopped");
        _forced.Should().Be(0);
    }

    [Fact]
    public void ASecondPressWhileTheAnswerHasNotStopped_ForcesTheExit_AndTheCountStartsAgainWithEachAnswer()
    {
        using var interrupt = new SessionInterrupt(_ => { }, () => _forced++, Ct);

        using (var turn = interrupt.BeginTurn())
        {
            interrupt.Press();
            turn.Token.IsCancellationRequested.Should().BeTrue();
        }

        using (var turn = interrupt.BeginTurn())
        {
            turn.Token.IsCancellationRequested.Should().BeFalse();
            interrupt.Press();
            _forced.Should().Be(0, "the press of the answer before does not count");
            interrupt.Press();
        }

        _forced.Should().Be(1);
        interrupt.Session.IsCancellationRequested.Should().BeFalse();
    }

    [Fact]
    public void TheCallersToken_EndsTheAnswerAndTheSession()
    {
        using var outer = new CancellationTokenSource();
        using var interrupt = new SessionInterrupt(_ => { }, () => _forced++, outer.Token);
        using var turn = interrupt.BeginTurn();

        outer.Cancel();

        turn.Token.IsCancellationRequested.Should().BeTrue();
        interrupt.Session.IsCancellationRequested.Should().BeTrue();
    }

    private async Task<int> RunAsync(string[] typed, Action? onFirstAnswer = null, Action? onWaiting = null)
    {
        AnsiConsole.Console = new TypedConsole(AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            Interactive = InteractionSupport.Yes,
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
            Out = new AnsiConsoleOutput(_written),
        }), new TypedInput(typed, onWaiting));

        var loop = Substitute.For<IAgentLoop>();
        loop.History.Returns([]);
        loop.RunStreamingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Answer(call.Arg<string>(), onFirstAnswer, call.Arg<CancellationToken>()));
        var factory = Substitute.For<IHostAgentLoopFactory>();
        factory.CreateWithPipelineAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>()).Returns(new CreatedAgentLoop(loop));
        var usage = Substitute.For<IUsageTracker>();
        usage.GetSessionUsage().Returns(new SessionUsage());

        var command = new DefaultCommand(
            factory, usage, Substitute.For<IModeManager>(), Substitute.For<IUpdateService>(),
            new SessionManager(Path.Combine(_folder, "sessions")),
            new IronHiveConfig { Update = { Check = false } },
            input: new PromptInput(isRedirected: false, () => Stream.Null))
        {
            Interrupts = outer => _interrupt = new SessionInterrupt(line => AnsiConsole.WriteLine(line), () => _forced++, outer),
        };

        return await command.ExecuteAsync(new CommandContext([], Substitute.For<IRemainingArguments>(), "ironhive", null), new DefaultCommand.Settings(), Ct)
            .WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    private async IAsyncEnumerable<AgentResponseChunk> Answer(
        string prompt, Action? onFirstAnswer, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _prompts.Add(prompt);
        yield return new AgentResponseChunk { TextDelta = "working" };
        if (prompt == "first")
        {
            onFirstAnswer?.Invoke();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    // The keys of the typed lines; after them the reader waits, as a terminal nobody types at does.
    private sealed class TypedInput(string[] lines, Action? onWaiting) : IAnsiConsoleInput
    {
        private readonly Queue<char> _keys = new(string.Concat(lines.Select(line => line + '\r')));

        public bool IsKeyAvailable() => _keys.Count > 0;

        public ConsoleKeyInfo? ReadKey(bool intercept) => throw new NotSupportedException("A blocking read cannot be ended by Ctrl+C.");

        public async Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken)
        {
            if (_keys.TryDequeue(out var key))
            {
                return new ConsoleKeyInfo(key, key == '\r' ? ConsoleKey.Enter : ConsoleKey.A, false, false, false);
            }

            onWaiting?.Invoke();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    private sealed class TypedConsole(IAnsiConsole inner, IAnsiConsoleInput input) : IAnsiConsole
    {
        public Profile Profile => inner.Profile;
        public IAnsiConsoleCursor Cursor => inner.Cursor;
        public IAnsiConsoleInput Input => input;
        public IExclusivityMode ExclusivityMode => inner.ExclusivityMode;
        public RenderPipeline Pipeline => inner.Pipeline;
        public void Clear(bool home) => inner.Clear(home);
        public void Write(IRenderable renderable) => inner.Write(renderable);
        public void WriteAnsi(Action<AnsiWriter> action) => inner.WriteAnsi(action);
    }
}
