using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Tests.Config;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Spectre.Console.Cli;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// The record of a one-shot run, which <c>ironhive -p</c> and <c>ironhive run</c> share: stdout carries only the documented
/// objects (or, in text, the answer) and notices go to stderr.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class MachineOutputStdoutTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Directory.CreateTempSubdirectory("ironhive-jsonl-").FullName;
    private readonly List<IReadOnlyList<ChatMessage>> _histories = [];
    private readonly List<string> _prompts = [];
    private readonly List<ChatOptions?> _options = [];
    // Standard input is a terminal unless a test redirects it.
    private PromptInput _input = new(isRedirected: false, () => throw new InvalidOperationException("standard input was read"));
    private readonly string _previous = Directory.GetCurrentDirectory();
    private readonly ScopedEnv _env = new(("IRONHIVE_UPDATE_CHECK", "false"));

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        // git writes its objects read-only
        foreach (var file in new DirectoryInfo(_folder).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.IsReadOnly = false;
        }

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
        var id = JsonElement.Parse(first.Out.Split('\n')[0]).GetProperty("session_id").GetString()!;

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

    // A key without a model leaves the run on the next provider or on local inference: stderr says so, stdout stays the record.
    [Theory]
    [InlineData("-p")]
    [InlineData("run")]
    public async Task AKeyWithoutAModel_IsNamedOnStderrOnly(string form)
    {
        var (app, _) = Assemble();
        app.AddSingleton(new IronHiveConfig { OpenAI = { ApiKey = "k" } });

        var run = await RunAsync(app, [form, "hi", "--output", "jsonl"]);

        run.Exit.Should().Be(0);
        run.Err.Should().Contain("openai has an API key but is not used: set openai.model (OPENAI_MODEL).");
        run.Out.Should().NotContain("not used");
    }

    [Theory]
    [InlineData(null, "the-default-model")]
    [InlineData("m-1", "m-1")]
    public async Task ASession_IsRecordedWithTheModelItsLoopCalls(string? asked, string recorded)
    {
        var (app, sessions) = Assemble();

        var run = await RunAsync(app, asked is null ? ["-p", "hi", "--output", "jsonl"] : ["-p", "hi", "-m", asked, "--output", "jsonl"]);

        var id = JsonElement.Parse(run.Out.Split('\n')[0]).GetProperty("session_id").GetString()!;
        (await sessions.LoadSessionAsync(id, cancellationToken: Ct))!.Model.Should().Be(recorded);
    }

    // The rule is the same in text: stdout is the answer, so a script can capture it; notices are on stderr.
    [Fact]
    public async Task InTextMode_StdoutIsTheAnswer_AndTheResumeNoticeIsOnStderr()
    {
        var (app, _) = Assemble();
        var first = await RunAsync(app, ["-p", "first", "--output", "jsonl"]);
        var id = JsonElement.Parse(first.Out.Split('\n')[0]).GetProperty("session_id").GetString()!;

        var second = await RunAsync(app, ["-r", id, "-p", "again"]);

        second.Out.Trim().Should().Be("ok");
        second.Err.Should().Contain("Resuming session");
    }

    [Theory]
    [InlineData("jsonl")]
    [InlineData("json")]
    public async Task AResumeOfAnUnknownSession_IsOneErrorObjectOnStdout(string format)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["-r", "no-such-session", "-p", "hi", "--output", format]);

        run.Exit.Should().Be(1);
        var root = JsonElement.Parse(run.Out);
        root.GetProperty("error").GetString().Should().Contain("no-such-session");
        root.GetProperty("error_kind").GetString().Should().Be("run");
        root.GetProperty("stop_reason").GetString().Should().Be("error");
    }

    public static TheoryData<string[]> BothForms() => new() { { ["-p", "hi"] }, { ["run", "hi"] } };

    // One path behind both forms: the same record, the same exit code, and the turn is in a session either can resume.
    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task UnderJsonl_TheLastRecord_SaysHowTheTurnEnded(string[] form)
    {
        var (app, sessions) = Assemble(TurnStopReason.StepLimit);

        var run = await RunAsync(app, [.. form, "-o", "jsonl"]);

        run.Exit.Should().Be(2, "the turn stopped at the step limit");
        var records = run.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l)).ToList();
        records.Select(r => r.GetProperty("type").GetString()).Should().Equal("start", "text", "tool_call", "tool_result", "done");
        var done = records[^1];
        done.GetProperty("stop_reason").GetString().Should().Be("step_limit");
        done.GetProperty("tool_calls").GetInt32().Should().Be(1);
        done.GetProperty("failed_tool_calls").GetInt32().Should().Be(1);
        done.GetProperty("usage").GetProperty("input_tokens").GetInt64().Should().Be(7);
        var id = done.GetProperty("session_id").GetString()!;
        records[0].GetProperty("session_id").GetString().Should().Be(id);
        var session = await sessions.LoadSessionAsync(id, cancellationToken: Ct);
        (await sessions.RestoreContextAsync(session!, cancellationToken: Ct)).Should().Contain(m => m.Text == "hi");
    }

    // A program that follows a run reads why a call was refused here, in the words of the json document, not from the text.
    [Theory]
    [InlineData(ToolCallRefusalKind.ApprovalUnavailable, "approval_unavailable")]
    [InlineData(null, null)]
    public async Task UnderJsonl_AToolResult_SaysWhyTheCallWasRefused(ToolCallRefusalKind? refusal, string? expected)
    {
        var (app, _) = Assemble(TurnStopReason.StepLimit, refusal: refusal);

        var lines = await RunAsync(app, ["-p", "hi", "-o", "jsonl"]);
        var document = await RunAsync(app, ["-p", "hi", "-o", "json"]);

        var result = lines.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l))
            .Single(r => r.GetProperty("type").GetString() == "tool_result");
        result.GetProperty("refusal_kind").GetString().Should().Be(expected);
        JsonElement.Parse(document.Out).GetProperty("calls")[0].GetProperty("refusal_kind").GetString().Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task UnderJson_TheDocument_IsTheSame(string[] form)
    {
        var (app, _) = Assemble(TurnStopReason.StepLimit);

        var run = await RunAsync(app, [.. form, "-o", "json"]);

        run.Exit.Should().Be(2);
        var root = JsonElement.Parse(run.Out);
        root.GetProperty("content").GetString().Should().Be("ok");
        root.GetProperty("stop_reason").GetString().Should().Be("step_limit");
        root.GetProperty("calls")[0].GetProperty("tool").GetString().Should().Be("read_file");
        root.GetProperty("session_id").GetString().Should().NotBeNullOrEmpty();
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task InText_AStoppedTurn_SaysSoOnStderr(string[] form)
    {
        var (app, _) = Assemble(TurnStopReason.StepLimit);

        var run = await RunAsync(app, form);

        run.Exit.Should().Be(2);
        run.Out.Trim().Should().Be("ok");
        run.Err.Should().Contain("-> Calling tool: read_file").And.Contain("Stopped: step_limit");
    }

    // A host that picks its own ids sends the same command every turn: the first opens the session, the next continue it with
    // the conversation so far.
    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task ASessionId_OpensTheSession_ThenContinuesIt(string[] form)
    {
        var (app, sessions) = Assemble();
        string[] args = [.. form, "--session-id", "chat-42", "-o", "jsonl"];

        var first = await RunAsync(app, args);
        var second = await RunAsync(app, args);

        foreach (var run in new[] { first, second })
        {
            run.Exit.Should().Be(0);
            JsonElement.Parse(run.Out.Split('\n')[0]).GetProperty("session_id").GetString().Should().Be("chat-42");
        }

        first.Err.Should().NotContain("Restored");
        second.Err.Should().Contain("Restored 2 messages");
        _histories.Should().ContainSingle().Which.Should().Contain(m => m.Text == "hi", "the model gets the earlier turn");
        var session = await sessions.LoadSessionAsync("chat-42", Ct);
        (await sessions.RestoreContextAsync(session!, Ct)).Should().HaveCount(4);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("")]
    public async Task AnInvalidSessionId_IsTheErrorRecord_AndWritesNothing(string id)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["-p", "hi", "--session-id=" + id, "-o", "jsonl"]);

        run.Exit.Should().Be(1);
        JsonElement.Parse(run.Out).GetProperty("type").GetString().Should().Be("error");
        Directory.Exists(Path.Combine(_folder, "sessions")).Should().BeFalse();
    }

    [Theory]
    [InlineData("-c")]
    [InlineData("-r", "other")]
    [InlineData("--fork")]
    public async Task ASessionIdBesideAnotherSessionOption_IsRefused(params string[] other)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["-p", "hi", "--session-id", "chat-42", .. other]);

        run.Exit.Should().Be(1);
        run.Err.Should().Contain("--session-id names the session by itself");
        Directory.Exists(Path.Combine(_folder, "sessions")).Should().BeFalse();
    }

    private const string Korean = "첫 줄\n두 번째 \"따옴표\" 줄";

    public static TheoryData<string[], byte[]> Encodings()
    {
        var data = new TheoryData<string[], byte[]>();
        foreach (var form in new string[][] { [], ["run"] })
        {
            data.Add(form, Encoding.UTF8.GetBytes(Korean + "\r\n"));
            data.Add(form, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Korean)]);
            data.Add(form, [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Korean)]);
        }

        return data;
    }

    // Redirected standard input is the prompt when nothing else gives one - as text, whatever the console's code page is.
    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task RedirectedInput_IsThePrompt(string[] form, byte[] bytes)
    {
        _input = new PromptInput(isRedirected: true, () => new MemoryStream(bytes));
        var (app, _) = Assemble();

        var run = await RunAsync(app, form);

        run.Exit.Should().Be(0);
        _prompts.Should().Equal(Korean);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task APromptFile_IsThePrompt(string[] form, byte[] bytes)
    {
        var path = Path.Combine(_folder, "prompt.txt");
        await File.WriteAllBytesAsync(path, bytes, Ct);
        var (app, _) = Assemble();

        var run = await RunAsync(app, [.. form, "--prompt-file", path]);

        run.Exit.Should().Be(0);
        _prompts.Should().Equal(Korean);
    }

    [Fact]
    public async Task APromptFileDash_IsStandardInput()
    {
        _input = new PromptInput(isRedirected: false, () => new MemoryStream(Encoding.UTF8.GetBytes("typed")));
        var (app, _) = Assemble();

        await RunAsync(app, ["--prompt-file", "-"]);

        _prompts.Should().Equal("typed");
    }

    // A caller that leaves the pipe of its child open must not hang a run that has its prompt: the input is not read.
    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task APromptOnTheCommandLine_LeavesRedirectedInputUnread(string[] form)
    {
        _input = new PromptInput(isRedirected: true, () => throw new InvalidOperationException("standard input was read"));
        var (app, _) = Assemble();

        var run = await RunAsync(app, form);

        run.Exit.Should().Be(0);
        _prompts.Should().Equal("hi");
    }

    [Fact]
    public async Task InputThatNeverEnds_IsBoundedByTheTimeout()
    {
        // The writing end is declared last so it closes first: that ends the read still waiting on the pipe, and on Linux and macOS
        // closing the reading end under a waiting read blocks until it ends.
        using var reader = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
        using var pipe = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, reader.ClientSafePipeHandle);
        _input = new PromptInput(isRedirected: true, () => reader);
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["run", "--timeout", "1", "-o", "jsonl"]);

        run.Exit.Should().Be(2);
        JsonElement.Parse(run.Out).GetProperty("stop_reason").GetString().Should().Be("timeout");
    }

    public static TheoryData<byte[], string> UnusableInput() => new()
    {
        { [], "standard input is empty" },
        { "\r\n"u8.ToArray(), "standard input is empty" },
        { [0xC3, 0x28, 0xB0], "not UTF-8" },
    };

    [Theory]
    [MemberData(nameof(UnusableInput))]
    public async Task UnusableInput_IsTheErrorRecord(byte[] bytes, string error)
    {
        _input = new PromptInput(isRedirected: true, () => new MemoryStream(bytes));
        var (app, _) = Assemble();

        var run = await RunAsync(app, ["run", "-o", "jsonl"]);

        run.Exit.Should().Be(1);
        JsonElement.Parse(run.Out).GetProperty("error").GetString().Should().Contain(error);
        _prompts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("-p", "hi", "--prompt-file", "x.txt")]
    [InlineData("run", "hi", "-p", "again")]
    [InlineData("--prompt-file", "missing.txt")]
    public async Task APromptGivenTwice_OrAMissingFile_IsRefused(params string[] args)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, args);

        run.Exit.Should().Be(1);
        run.Err.Should().Contain("prompt");
        _prompts.Should().BeEmpty();
    }

    // A failure mid-turn ends the stream with the error record, not with a done.
    [Theory]
    [InlineData("-p", "hi", "--instructions", "Commit, do not push.")]
    [InlineData("run", "hi", "--instructions", "- Commit, do not push.")]
    public async Task Instructions_ReachTheTurnAsOptions_AndNotThePromptOrTheSession(params string[] args)
    {
        var (app, sessions) = Assemble();

        var run = await RunAsync(app, [.. args, "-o", "jsonl", "--session-id", "named"]);

        run.Exit.Should().Be(0);
        _prompts.Should().Equal("hi");
        _options.Should().ContainSingle().Which!.Instructions.Should().Be(args[^1]);
        var session = await sessions.LoadSessionAsync("named", Ct);
        var kept = await sessions.RestoreContextAsync(session!, Ct);
        kept.Should().NotBeEmpty().And.NotContain(m => m.Text.Contains("do not push", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnInstructionsFile_IsReadAsUtf8_AndARunWithoutOneHasNoOptions()
    {
        var path = Path.Combine(_folder, "standing.md");
        await File.WriteAllTextAsync(path, "한국어로 답한다.\n", Ct);
        var (app, _) = Assemble();

        await RunAsync(app, ["-p", "hi", "--instructions-file", path]);
        await RunAsync(app, ["-p", "hi"]);

        _options.Select(o => o?.Instructions).Should().Equal("한국어로 답한다.", null);
    }

    [Theory]
    [InlineData("-p", "hi", "--instructions", "a", "--instructions-file", "b.md")]
    [InlineData("-p", "hi", "--instructions-file", "missing.md")]
    [InlineData("-p", "hi", "--instructions", " ")]
    [InlineData("--instructions", "a")]
    [InlineData("run", "--server", "--instructions", "a")]
    public async Task InstructionsThatCannotApply_AreRefused(params string[] args)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, args);

        run.Exit.Should().Be(1);
        _prompts.Should().BeEmpty();
    }

    [Fact]
    public async Task UnderJsonl_AFailedTurn_EndsWithTheErrorRecord()
    {
        var (app, _) = Assemble(fail: new HttpRequestException("connection refused"));

        var run = await RunAsync(app, ["-p", "hi", "-o", "jsonl"]);

        run.Exit.Should().Be(1);
        var records = run.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l)).ToList();
        records.Select(r => r.GetProperty("type").GetString()).Should().Equal("start", "text", "error");
        records[^1].GetProperty("error_kind").GetString().Should().Be("provider");
        records[^1].GetProperty("session_id").GetString().Should().Be(records[0].GetProperty("session_id").GetString());
    }

    // Without a prompt these would open the interactive mode, which a script cannot answer.
    [Theory]
    [InlineData("-o", "jsonl")]
    [InlineData("--timeout", "5")]
    [InlineData("-p", "")]
    public async Task AOneShotOptionWithoutAPrompt_FailsForThePrompt(params string[] args)
    {
        var (app, _) = Assemble();

        var run = await RunAsync(app, args);

        run.Exit.Should().Be(1);
        (run.Out + run.Err).Should().Contain("A prompt is required.");
    }

    [Fact]
    public async Task WhereNoSessionCanBeWritten_ARunThatNamesNoneGoesOn_AndOneThatNamesItFails()
    {
        var (app, _) = Assemble();
        await File.WriteAllTextAsync(Path.Combine(_folder, "sessions"), "in the way", Ct);

        var unnamed = await RunAsync(app, ["-p", "hi", "-o", "jsonl"]);
        var named = await RunAsync(app, ["-p", "hi", "--session-id", "mine"]);

        unnamed.Exit.Should().Be(0);
        unnamed.Err.Should().Contain("not recorded in a session");
        JsonElement.Parse(unnamed.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1]).GetProperty("session_id").ValueKind.Should().Be(JsonValueKind.Null);
        named.Exit.Should().Be(1);
    }

    [Theory]
    [InlineData(TurnStopReason.Completed, "Changes committed")]
    [InlineData(TurnStopReason.StepLimit, "Auto-commit skipped: the run stopped")]
    public async Task AutoCommit_CommitsOnlyARunThatCompletes(TurnStopReason stop, string expected)
    {
        var (app, _) = Assemble(stop);
        foreach (var arguments in new[] { "init -q", "config user.name t", "config user.email t@example.com" })
        {
            using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", arguments) { WorkingDirectory = _folder })!;
            await git.WaitForExitAsync(Ct);
        }

        await File.WriteAllTextAsync(Path.Combine(_folder, "changed.txt"), "x", Ct);

        var run = await RunAsync(app, ["-p", "hi", "--auto-commit"]);

        run.Err.Should().Contain(expected);
    }

    [Fact]
    public void TheProgressOfAResearchCall_IsNotWrittenToStdout()
    {
        var (previousOut, previousErr) = (Console.Out, Console.Error);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            IronHive.Cli.Infrastructure.ServiceCollectionExtensions.RenderResearchProgress(
                new IronHive.DeepResearch.Models.Research.ResearchProgress
                {
                    Type = IronHive.DeepResearch.Models.Research.ProgressType.ReportGenerationStarted,
                    CurrentIteration = 1,
                    MaxIterations = 1,
                    Timestamp = DateTimeOffset.UnixEpoch,
                });
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }

        stderr.ToString().Should().Contain("Generating report");
        stdout.ToString().Should().NotContain("Generating report");
    }

    private (ServiceCollection App, ISessionManager Sessions) Assemble(
        TurnStopReason stop = TurnStopReason.Completed, Exception? fail = null, ToolCallRefusalKind? refusal = null)
    {
        Directory.SetCurrentDirectory(_folder);
        var sessions = new SessionManager(Path.Combine(_folder, "sessions"));
        var factory = Substitute.For<IAgentLoopFactory>();
        factory.CreateAsync(Arg.Any<AgentLoopFactoryOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var loop = Substitute.For<IAgentLoop>();
                loop.RunStreamingAsync(Arg.Do<string>(_prompts.Add), Arg.Do<ChatOptions?>(_options.Add), Arg.Any<CancellationToken>())
                    .Returns(c => Answer(stop, fail, refusal, c.ArgAt<CancellationToken>(2)));
                loop.InitializeHistoryAsync(Arg.Do<IReadOnlyList<ChatMessage>>(_histories.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
                return Task.FromResult(loop);
            });

        var services = new ServiceCollection();
        services.AddIronHiveServices();
        services.AddSingleton(factory);
        services.AddSingleton<ISessionManager>(sessions);
        services.AddSingleton(_input);
        services.AddSingleton<IHostAgentLoopFactory>(new HostFactory(factory));
        return (services, sessions);
    }

    private sealed class HostFactory(IAgentLoopFactory inner) : IHostAgentLoopFactory
    {
        public Task<IAgentLoop> CreateAsync(CancellationToken cancellationToken = default)
            => inner.CreateAsync(cancellationToken);

        public Task<IAgentLoop> CreateAsync(AgentLoopFactoryOptions options, CancellationToken cancellationToken = default)
            => inner.CreateAsync(options, cancellationToken);

        public async Task<CreatedAgentLoop> CreateWithPipelineAsync(AgentLoopFactoryOptions options, CancellationToken cancellationToken = default)
            => new(await inner.CreateAsync(options, cancellationToken)) { ModelId = options.Model ?? "the-default-model" };
    }

    // One text piece; a turn that does not complete also made a call that failed.
    private static async IAsyncEnumerable<AgentResponseChunk> Answer(
        TurnStopReason stop, Exception? fail, ToolCallRefusalKind? refusal, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new AgentResponseChunk { TextDelta = "ok" };
        if (fail is not null)
        {
            throw fail;
        }

        List<ToolCallResult> calls = [];
        if (stop != TurnStopReason.Completed)
        {
            var call = new ToolCallResult { CallId = "c1", ToolName = "read_file", Arguments = "{}", Result = "no such file", Success = false, RefusalKind = refusal };
            calls.Add(call);
            yield return new AgentResponseChunk { ToolCallDelta = new ToolCallChunk { Id = "c1", NameDelta = "read_file", ArgumentsDelta = "{}", IsComplete = true } };
            yield return new AgentResponseChunk { ToolResult = call };
        }

        yield return new AgentResponseChunk
        {
            Turn = new TurnRecord
            {
                Content = "ok",
                ToolCalls = calls,
                StopReason = stop,
                Usage = new TokenUsage { InputTokens = 7, OutputTokens = 3 },
            },
        };
    }

    private static async Task<(int Exit, string Out, string Err)> RunAsync(ServiceCollection services, string[] args)
    {
        var app = new CommandApp<DefaultCommand>(new TypeRegistrar(services));
        app.Configure(config => CliApp.Configure(config, "0.0.0-test", args));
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
                Enrichment = new Spectre.Console.ProfileEnrichment { UseDefaultEnrichers = false },
                Out = new Spectre.Console.AnsiConsoleOutput(o),
            });
            var exit = await app.RunAsync(PromptArguments.Normalize(args), Ct);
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
