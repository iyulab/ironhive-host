using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Session;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Session;

public class SessionTurnRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ironhive-rec-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task SameSessionId_AfterARestart_RestoresTheConversation()
    {
        var ct = TestContext.Current.CancellationToken;

        // First process: one turn with a tool call
        var first = new SessionManager(_dir);
        var session = await first.OpenSessionAsync("worker-7", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(first, session);
        await Drain(recorder.RecordAsync("list the files", Turn(
            Tool("call-1", "list_directory", """{"path":"."}""", "a.txt b.txt"),
            Text("There are two files.")), ct));

        // Second process: a new manager over the same directory, same ID
        var second = new SessionManager(_dir);
        var reopened = await second.OpenSessionAsync("worker-7", "/elsewhere", "m", ct);
        var history = await second.RestoreContextAsync(reopened, ct);

        Assert.Equal(session.Id, reopened.Id);
        Assert.Equal(ChatRole.User, history[0].Role);
        Assert.Contains("list the files", history[0].Text, StringComparison.Ordinal);
        Assert.Contains(history, m => m.Contents.OfType<FunctionCallContent>().Any(c => c.Name == "list_directory"));
        Assert.Contains(history, m => m.Contents.OfType<FunctionResultContent>().Any(r => r.CallId == "call-1"));
        Assert.Equal(ChatRole.Assistant, history[^1].Role);
        Assert.Contains("two files", history[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TurnThatFails_KeepsItsToolCalls_AndIsMarkedInterrupted()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("crash-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(recorder.RecordAsync("do two things", Turn(
            Tool("c1", "write_file", """{"path":"x"}""", "ok"),
            Text("Half done"),
            Throw()), ct)));

        var history = await new SessionManager(_dir).RestoreContextAsync(
            (await new SessionManager(_dir).LoadSessionAsync("crash-1", ct))!, ct);

        Assert.Contains(history, m => m.Contents.OfType<FunctionResultContent>().Any(r => r.CallId == "c1"));
        Assert.Contains(SessionTurnRecorder.InterruptedMarker, history[^1].Text, StringComparison.Ordinal);
        Assert.Contains("Half done", history[^1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData(@"..\escape")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task SessionIdThatIsNotAFileNameSegment_IsRefused(string id)
    {
        var sessions = new SessionManager(_dir);

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => sessions.OpenSessionAsync(id, "/proj", "m", TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => sessions.LoadSessionAsync(id, TestContext.Current.CancellationToken));
    }

    // The loop reports a call when its result arrives and again in the turn's final record, as a different object
    [Fact]
    public async Task ACallReportedTwice_IsWrittenOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("twice-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);
        var final = new AgentResponseChunk
        {
            Turn = new TurnRecord
            {
                Content = "Listed.",
                ToolCalls = [new ToolCallResult { CallId = "c1", ToolName = "list_directory", Arguments = "{}", Result = "a.txt", Success = true }],
            },
        };

        await Drain(recorder.RecordAsync("list", Turn(Tool("c1", "list_directory", "{}", "a.txt"), Text("Listed."), final), ct));

        var history = await sessions.RestoreContextAsync(session, ct);
        Assert.Single(history, m => m.Contents.OfType<FunctionCallContent>().Any(c => c.CallId == "c1"));
        Assert.Single(history, m => m.Contents.OfType<FunctionResultContent>().Any(r => r.CallId == "c1"));
    }

    [Fact]
    public async Task ACallTheGateRefused_IsStoredWithItsRefusal()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("refused-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);
        var denied = new AgentResponseChunk
        {
            ToolResult = new ToolCallResult
            {
                CallId = "c1",
                ToolName = "shell",
                Arguments = "{}",
                Result = "denied",
                Success = false,
                RefusalKind = ToolCallRefusalKind.Denied,
            },
        };

        await Drain(recorder.RecordAsync("run it", Turn(denied, Tool("c2", "list_directory", "{}", "a.txt")), ct));

        var results = (await sessions.ReadTranscriptAsync(session, ct)).OfType<ToolResultEntry>().ToList();
        Assert.Equal("denied", results.Single(r => r.ToolUseId == "c1").Refusal);
        Assert.Null(results.Single(r => r.ToolUseId == "c2").Refusal);
    }

    [Fact]
    public async Task TextsBetweenCalls_AreStoredWhereTheyWereWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("order-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);
        // The loop's last chunk reports every call again, with the whole text
        var final = new AgentResponseChunk
        {
            Turn = new TurnRecord
            {
                Content = "I will look.Now the other one.Done.",
                ToolCalls =
                [
                    new ToolCallResult { CallId = "c1", ToolName = "read", Arguments = "{}", Result = "one", Success = true },
                    new ToolCallResult { CallId = "c2", ToolName = "read", Arguments = "{}", Result = "two", Success = true },
                ],
            },
        };

        await Drain(recorder.RecordAsync("read both", Turn(
            Text("I will "), Text("look."), Tool("c1", "read", "{}", "one"),
            Text("Now the other one."), Tool("c2", "read", "{}", "two"),
            Text("Done."), final), ct));

        var stored = (await sessions.ReadTranscriptAsync(session, ct)).Select(e => e switch
        {
            UserMessageEntry u => "user:" + u.Content,
            AssistantMessageEntry a => "assistant:" + a.Content,
            ToolUseEntry t => "use:" + t.ToolUseId,
            ToolResultEntry r => "result:" + r.ToolUseId,
            _ => null,
        }).OfType<string>();
        Assert.Equal(
            ["user:read both", "assistant:I will look.", "use:c1", "result:c1", "assistant:Now the other one.", "use:c2", "result:c2", "assistant:Done."],
            stored);

        // Restored, a text and the call written after it are the one assistant message the model sent
        var history = await sessions.RestoreContextAsync(session, ct);
        Assert.Equal(
            [ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant],
            history.Select(m => m.Role));
        Assert.Equal("Now the other one.", history[3].Text);
        Assert.Equal("c2", Assert.Single(history[3].Contents.OfType<FunctionCallContent>()).CallId);
    }

    // The use of a call that waited for approval is stored before its result; a provider refuses a text between the two
    [Fact]
    public async Task TextThatArrivesWhileAnApprovedCallRuns_DoesNotSplitTheCallFromItsResult()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("split-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);

        async IAsyncEnumerable<AgentResponseChunk> Approved()
        {
            yield return Text("I need to run it.");
            await ((IronHive.Host.Server.IApprovalWaitLog)recorder).WaitingAsync(
                new ApprovalRequest { ToolName = "shell", CallId = "c1", RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?") },
                new IronHive.Host.Protocol.HitlRequestEvent("r1", "shell", "run", "Run it?"), ct);
            yield return Text("(still writing)");
            await ((IronHive.Host.Server.IApprovalWaitLog)recorder).SettledAsync("r1", ct);
            yield return Tool("c1", "shell", "{}", "done");
            yield return Text("It ran.");
        }

        await Drain(recorder.RecordAsync("run it", Approved(), ct));

        var history = await sessions.RestoreContextAsync(session, ct);
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant], history.Select(m => m.Role));
        Assert.Equal("I need to run it.", history[1].Text);
        Assert.Contains("It ran.", history[3].Text, StringComparison.Ordinal);
    }

    // A delegated agent's call is approved here but its result stays inside the delegation; a cancelled wait has none at all
    [Theory]
    [InlineData("helper", false)]
    [InlineData(null, true)]
    public async Task ACallWhoseResultNeverArrives_DoesNotEndTheOrder(string? delegatedBy, bool cancelled)
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("never-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);
        IronHive.Host.Server.IApprovalWaitLog log = recorder;

        async IAsyncEnumerable<AgentResponseChunk> Waits()
        {
            await log.WaitingAsync(
                new ApprovalRequest { ToolName = "shell", CallId = "inner", DelegatedBy = delegatedBy, RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?") },
                new IronHive.Host.Protocol.HitlRequestEvent("r1", "shell", "run", "Run it?"), ct);
            await log.SettledAsync("r1", ct);
            if (cancelled)
            {
                throw new OperationCanceledException();
            }

            yield return Text("First.");
            yield return Tool("d1", "delegate", "{}", "done");
            yield return Text("Second.");
        }

        try
        {
            await Drain(recorder.RecordAsync("one", Waits(), ct));
        }
        catch (OperationCanceledException) when (cancelled)
        {
        }

        await Drain(recorder.RecordAsync("two", Turn(Text("Third."), Tool("c2", "read", "{}", "x"), Text("Fourth.")), ct));

        var texts = (await sessions.ReadTranscriptAsync(session, ct)).OfType<AssistantMessageEntry>().Select(e => e.Content).ToList();
        string[] expected = cancelled ? [SessionTurnRecorder.InterruptedMarker, "Third.", "Fourth."] : ["First.", "Second.", "Third.", "Fourth."];
        Assert.Equal(expected, texts);
    }

    [Fact]
    public async Task ACompletedTurnWithoutText_StoresNoBlankMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("blank-2", "/proj", "m", ct);

        await new SessionTurnRecorder(sessions, session).RecordAsync("go", new AgentResponse
        {
            Content = "",
            ToolCalls = [new ToolCallResult { CallId = "c1", ToolName = "read", Arguments = "{}", Result = "x", Success = true }],
        }, ct);

        Assert.Empty((await sessions.ReadTranscriptAsync(session, ct)).OfType<AssistantMessageEntry>());
    }

    // Some models write line breaks between calls; a provider refuses a message that holds nothing else
    [Fact]
    public async Task BlankTextBetweenCalls_IsNotStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("blank-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);

        await Drain(recorder.RecordAsync("go", Turn(
            Text("\n\n"), Tool("c1", "read", "{}", "one"), Text(" "), Tool("c2", "read", "{}", "two"), Text("Done.")), ct));

        var texts = (await sessions.ReadTranscriptAsync(session, ct)).OfType<AssistantMessageEntry>().Select(e => e.Content);
        Assert.Equal(["Done."], texts);
    }

    // A loop that reports its calls only at the end gives no order: its text stays the answer after them
    [Fact]
    public async Task CallsReportedOnlyAtTheEnd_ComeBeforeTheText()
    {
        var ct = TestContext.Current.CancellationToken;
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("late-1", "/proj", "m", ct);
        var recorder = new SessionTurnRecorder(sessions, session);
        var final = new AgentResponseChunk
        {
            Turn = new TurnRecord
            {
                Content = "Listed.",
                ToolCalls = [new ToolCallResult { CallId = "c1", ToolName = "list", Arguments = "{}", Result = "a.txt", Success = true }],
            },
        };

        await Drain(recorder.RecordAsync("list", Turn(Text("Listed."), final), ct));

        var history = await sessions.RestoreContextAsync(session, ct);
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant], history.Select(m => m.Role));
        Assert.Equal("Listed.", history[^1].Text);
    }

    private static async Task Drain(IAsyncEnumerable<AgentResponseChunk> chunks)
    {
        await foreach (var _ in chunks)
        {
        }
    }

    private static AgentResponseChunk Text(string text) => new() { TextDelta = text };

    private static AgentResponseChunk Tool(string callId, string name, string args, string result) => new()
    {
        ToolResult = new ToolCallResult { CallId = callId, ToolName = name, Arguments = args, Result = result, Success = true },
    };

    // A null entry is the point where the model call fails
    private static AgentResponseChunk? Throw() => null;

    private static async IAsyncEnumerable<AgentResponseChunk> Turn(params AgentResponseChunk?[] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return chunk ?? throw new InvalidOperationException("The model call failed.");
        }
    }
}
