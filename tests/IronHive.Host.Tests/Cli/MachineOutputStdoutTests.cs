using System.Runtime.CompilerServices;
using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Session;
using IronHive.Host.Tests.Config;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Spectre.Console.Cli;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// Under <c>-p --output json|jsonl</c> stdout carries only the documented objects - a host reads it line by line as the run's
/// record. Notices (session resumed / forked / restored, interrupt, update available) go to stderr.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class MachineOutputStdoutTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Directory.CreateTempSubdirectory("ironhive-jsonl-").FullName;
    private readonly string _previous = Directory.GetCurrentDirectory();
    private readonly ScopedEnv _env = new(("IRONHIVE_UPDATE_CHECK", "false"));

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        Directory.Delete(_folder, recursive: true);
        _env.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AResumedOrForkedRun_WritesOnlyJsonLinesToStdout_AndItsNoticesToStderr(bool fork)
    {
        var (app, sessions) = Assemble();
        var first = await RunAsync(app, ["-p", "first", "--output", "jsonl"]);
        first.Exit.Should().Be(0);
        var id = JsonElement.Parse(first.Out.Split('\n')[0]).GetProperty("sessionId").GetString()!;

        string[] args = fork ? ["-r", id, "--fork", "-p", "again", "--output", "jsonl"] : ["-r", id, "-p", "again", "--output", "jsonl"];
        var second = await RunAsync(app, args);

        second.Exit.Should().Be(0);
        var lines = second.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.Should().NotBeEmpty();
        foreach (var line in lines)
        {
            var parse = () => JsonElement.Parse(line);
            parse.Should().NotThrow($"every stdout line is a JSON object, got «{line}»");
        }

        JsonElement.Parse(lines[0]).GetProperty("type").GetString().Should().Be("start");
        second.Err.Should().Contain(fork ? "Forked session" : "Resuming session").And.Contain("Restored");
        (await sessions.LoadSessionAsync(id, cancellationToken: Ct)).Should().NotBeNull();
    }

    // Positive control: in text mode the same notice is on stdout, as before - the test above is not passing because the
    // notice is never written.
    [Fact]
    public async Task InTextMode_TheResumeNotice_StaysOnStdout()
    {
        var (app, _) = Assemble();
        var first = await RunAsync(app, ["-p", "first", "--output", "jsonl"]);
        var id = JsonElement.Parse(first.Out.Split('\n')[0]).GetProperty("sessionId").GetString()!;

        var second = await RunAsync(app, ["-r", id, "-p", "again", "--plain"]);

        second.Out.Should().Contain("Resuming session");
    }

    [Theory]
    [InlineData("jsonl", "type")]
    [InlineData("json", "code")]
    public async Task AResumeOfAnUnknownSession_IsOneErrorObjectOnStdout(string format, string field)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["-r", "no-such-session", "-p", "hi", "--output", format]);

        run.Exit.Should().Be(1);
        var lines = run.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.Should().ContainSingle();
        var root = JsonElement.Parse(lines[0]);
        root.TryGetProperty(field, out _).Should().BeTrue();
        root.GetProperty("error").GetString().Should().Contain("no-such-session");
    }

    private (CommandApp<DefaultCommand> App, ISessionManager Sessions) Assemble()
    {
        Directory.SetCurrentDirectory(_folder);
        var sessions = new SessionManager(Path.Combine(_folder, "sessions"));
        var factory = Substitute.For<IAgentLoopFactory>();
        factory.CreateAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var loop = Substitute.For<IAgentLoop>();
                loop.RunStreamingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                    .Returns(c => Answer(c.ArgAt<CancellationToken>(1)));
                return Task.FromResult(loop);
            });

        var services = new ServiceCollection();
        services.AddIronHiveServices();
        services.AddSingleton(factory);
        services.AddSingleton<ISessionManager>(sessions);
        return (new CommandApp<DefaultCommand>(new TypeRegistrar(services)), sessions);
    }

    private static async IAsyncEnumerable<AgentResponseChunk> Answer([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new AgentResponseChunk { TextDelta = "ok" };
    }

    private static async Task<(int Exit, string Out, string Err)> RunAsync(CommandApp<DefaultCommand> app, string[] args)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var o = new StringWriter();
        using var e = new StringWriter();
        var console = Spectre.Console.AnsiConsole.Console;
        try
        {
            Console.SetOut(o);
            Console.SetError(e);
            Spectre.Console.AnsiConsole.Console = Spectre.Console.AnsiConsole.Create(new Spectre.Console.AnsiConsoleSettings
            {
                Ansi = Spectre.Console.AnsiSupport.No,
                Out = new Spectre.Console.AnsiConsoleOutput(o),
            });
            var exit = await app.RunAsync(args, Ct);
            return (exit, o.ToString(), e.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Spectre.Console.AnsiConsole.Console = console;
        }
    }
}
