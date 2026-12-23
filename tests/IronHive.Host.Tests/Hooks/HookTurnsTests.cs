using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Cli.Hooks;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Hooks;

/// <summary>The hooks around a session's turns.</summary>
public sealed class HookTurnsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HookFolder _folder = new();
    private readonly List<string> _prompts = [];

    public void Dispose() => _folder.Dispose();

    private static AgentResponseChunk Final(string text, TurnStopReason reason = TurnStopReason.Completed) => new()
    {
        Usage = new TokenUsage { InputTokens = 10, OutputTokens = 1 },
        Turn = new TurnRecord { Content = text, StopReason = reason, Usage = new TokenUsage { InputTokens = 10, OutputTokens = 1 } },
    };

    private async IAsyncEnumerable<AgentResponseChunk> Turn(string prompt)
    {
        _prompts.Add(prompt);
        await Task.Yield();
        yield return new AgentResponseChunk { TextDelta = $"answer {_prompts.Count}" };
        yield return Final($"answer {_prompts.Count}");
    }

    private ValueTask<List<AgentResponseChunk>> RunAsync(HookRunner hooks, Func<string, IAsyncEnumerable<AgentResponseChunk>>? turn = null) =>
        new HookTurns(hooks).RunAsync((turn ?? Turn)("go"), turn ?? Turn, Ct).ToListAsync(Ct);

    [Fact]
    public async Task ThePrompt_CarriesTheContexts_AndTheSessionsOnlyOnce()
    {
        var turns = new HookTurns(_folder.Runner("""
            {"hooks": {
              "SessionStart": [{"matcher": "resume", "hooks": [{"type": "command", "command": "echo on main"}]},
                               {"matcher": "startup", "hooks": [{"type": "command", "command": "echo other"}]}],
              "UserPromptSubmit": [{"hooks": [{"type": "command", "command": "grep -q '\"prompt\":\"hi\"' && echo greeted"}]}]}}
            """));
        await turns.StartAsync("s1", [new ChatMessage(ChatRole.System, "You are"), new ChatMessage(ChatRole.User, "earlier")], Ct);

        (await turns.PrepareAsync("hi", Ct)).Should().Be(
            "hi\n\n<hook-context event=\"SessionStart\">\non main\n</hook-context>\n\n<hook-context event=\"UserPromptSubmit\">\ngreeted\n</hook-context>");
        (await turns.PrepareAsync("hi", Ct)).Should().Be("hi\n\n<hook-context event=\"UserPromptSubmit\">\ngreeted\n</hook-context>");
    }

    [Fact]
    public async Task ASystemPromptAlone_IsANewSession()
    {
        var turns = new HookTurns(_folder.Runner(HookEvent.SessionStart, "echo hello", matcher: "startup"));
        await turns.StartAsync("s1", [new ChatMessage(ChatRole.System, "You are")], Ct);

        (await turns.PrepareAsync("hi", Ct)).Should().Contain("hello", "a loop puts its system prompt into the history before any turn");
    }

    [Fact]
    public async Task TheAnswer_IsPassedOnWhole_BeforeTheStopHooksRun()
    {
        var turns = new HookTurns(_folder.Runner(HookEvent.Stop, "touch asked"));
        var record = new TurnRecord { Content = "done", StopReason = TurnStopReason.Completed };
        var chunks = turns.RunAsync(
            new[] { new AgentResponseChunk { Turn = record, Usage = new TokenUsage { InputTokens = 3 }, Addendum = "a note" } }.ToAsyncEnumerable(),
            _ => throw new InvalidOperationException("nothing asked for another turn"), Ct);
        var seen = new List<(AgentResponseChunk Chunk, bool Asked)>();

        await foreach (var chunk in chunks)
        {
            seen.Add((chunk, File.Exists(_folder.File("asked"))));
        }

        seen.Should().HaveCount(2);
        seen[0].Asked.Should().BeFalse("a run stopped while the hook works has already reported its answer");
        seen[0].Chunk.Usage!.InputTokens.Should().Be(3);
        seen[0].Chunk.Addendum.Should().Be("a note");
        seen[1].Chunk.Turn!.Content.Should().Be("done\n\na note");
        (seen[1].Chunk.Usage, seen[1].Chunk.Addendum).Should().Be((null, null));
    }

    [Fact]
    public async Task ARefusedPrompt_DoesNotUseUpTheSessionsContext()
    {
        var turns = new HookTurns(_folder.Runner("""
            {"hooks": {
              "SessionStart": [{"hooks": [{"type": "command", "command": "echo on main"}]}],
              "UserPromptSubmit": [{"hooks": [{"type": "command", "command": "if grep -q secret; then echo 'has a secret' >&2; exit 2; fi"}]}]}}
            """));
        await turns.StartAsync(null, [], Ct);

        await FluentActions.Awaiting(() => turns.PrepareAsync("my secret", Ct)).Should().ThrowAsync<PromptRefusedException>().WithMessage("*has a secret*");
        (await turns.PrepareAsync("hi", Ct)).Should().Contain("on main");
    }

    [Fact]
    public async Task ASessionAHookEnds_TakesNoPrompt()
    {
        var turns = new HookTurns(_folder.Runner(HookEvent.SessionStart, _folder.Prints("""{"continue": false, "stopReason": "not in this folder"}""")));
        await turns.StartAsync("s1", [], Ct);

        await FluentActions.Awaiting(() => turns.PrepareAsync("hi", Ct)).Should().ThrowAsync<PromptRefusedException>().WithMessage("*not in this folder*");
    }

    [Fact]
    public async Task AStopHook_SendsTheModelBack_AndTheTurnsReadAsOne()
    {
        // The first time it objects; the second time it is told that it already did.
        var chunks = await RunAsync(_folder.Runner(HookEvent.Stop,
            "cat > got.json; grep -q '\"stop_hook_active\":true' got.json && exit 0; cp got.json first.json; echo 'run the tests' >&2; exit 2"));

        _prompts.Should().Equal("go", "<hook-context event=\"Stop\">\nrun the tests\n</hook-context>");
        _folder.Json("first.json")["last_assistant_message"]!.GetValue<string>().Should().Be("answer 1");
        var record = chunks.Select(chunk => chunk.Turn).OfType<TurnRecord>().Should().ContainSingle().Subject;
        chunks[^1].Turn.Should().BeSameAs(record);
        record.Content.Should().Be("answer 1\n\nanswer 2");
        record.Usage!.InputTokens.Should().Be(20);
        string.Concat(chunks.Select(chunk => chunk.TextDelta)).Should().Be("answer 1\n\nanswer 2");
        chunks.Sum(chunk => chunk.Usage?.InputTokens ?? 0).Should().Be(20, "each turn's usage is reported once");
    }

    [Fact]
    public async Task AStopHookThatNeverAgrees_IsOverruled()
    {
        await RunAsync(_folder.Runner(HookEvent.Stop, "echo more >&2; exit 2"));

        _prompts.Should().HaveCount(1 + HookTurns.MaxContinuations);
        _folder.Notices.ToString().Should().Contain("the turn ends here");
    }

    [Fact]
    public async Task ATurnThatWasCutOff_IsNotAskedAbout()
    {
        async IAsyncEnumerable<AgentResponseChunk> Cut(string prompt)
        {
            _prompts.Add(prompt);
            await Task.Yield();
            yield return Final("half", TurnStopReason.OutputLimit);
        }

        var chunks = await RunAsync(_folder.Runner(HookEvent.Stop, "touch asked; exit 2"), Cut);

        chunks.Should().ContainSingle().Which.Turn!.StopReason.Should().Be(TurnStopReason.OutputLimit);
        File.Exists(_folder.File("asked")).Should().BeFalse();
    }

    [Fact]
    public async Task WithoutAStream_EachAnswerIsGiven()
    {
        var turns = new HookTurns(_folder.Runner(HookEvent.Stop, "grep -q '\"stop_hook_active\":true' && exit 0; echo again >&2; exit 2"));

        var answers = await turns.RunAsync("go", prompt =>
        {
            _prompts.Add(prompt);
            return Task.FromResult(new AgentResponse { Content = $"answer {_prompts.Count}" });
        }, Ct).ToListAsync(Ct);

        answers.Select(answer => answer.Content).Should().Equal("answer 1", "answer 2");
    }
}
