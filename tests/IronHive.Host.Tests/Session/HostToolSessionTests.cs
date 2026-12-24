using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using IronHive.Host.Tests.Mocks;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Session;

/// <summary>
/// A turn that waits for the client's tools, in a recorded session: the call stays open in the transcript until the client
/// answers it (one result per call, never an empty one first), and a transcript that ends with an unanswered call - the process
/// stopped while the client still held the tools - is closed when it is restored, so the next request is valid.
/// </summary>
public sealed class HostToolSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ironhive-hosttools-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private async Task<(HostToolTurns Turns, SessionManager Sessions, IronHive.Host.Session.Session Session, ScriptedChatClient Model)> StartAsync(params ChatResponse[] script)
    {
        var serverTool = AIFunctionFactory.Create(() => "server answer", "server_tool", "Runs on the server.");
        var model = new ScriptedChatClient(script);
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(policy: null));
        var loop = new AgentLoop(client, new AgentOptions { Tools = [serverTool] });
        var sessions = new SessionManager(_dir);
        var session = await sessions.OpenSessionAsync("worker-1", "/proj", "m", TestContext.Current.CancellationToken);
        var recorder = new SessionTurnRecorder(sessions, session);
        var turns = new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token), recorder);
        return (turns, sessions, session, model);
    }

    private static UserMessageRequest Asking(string content) =>
        new(content, Options: new TurnOptions
        {
            HostTools = [new HostToolDeclaration("read_page", "Reads one tab.", JsonElement.Parse("""{"type":"object","properties":{}}""").Clone())],
        });

    private static async Task Drain(IAsyncEnumerable<ServerEvent> events)
    {
        await foreach (var _ in events.WithCancellation(TestContext.Current.CancellationToken))
        {
        }
    }

    private static List<string> ResultIds(IEnumerable<ChatMessage> history) =>
        [.. history.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Select(r => r.CallId)];

    [Fact]
    public async Task ACallTheClientHoldsStaysOpenInTheTranscript_AndItsResultIsWrittenOnce()
    {
        var (turns, sessions, session, _) = await StartAsync(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("The page says hello."));

        await Drain(turns.RunAsync(Asking("read it"), TestContext.Current.CancellationToken));
        var waiting = await sessions.RestoreContextAsync(session, TestContext.Current.CancellationToken);

        waiting.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).Select(c => c.CallId).Should().Equal("c1");
        ResultIds(waiting).Should().BeEmpty("an empty result written when the turn ended would answer the call before the client did");

        await Drain(turns.ContinueAsync(new ToolResultRequest([new HostToolResult("c1", "page text")]), TestContext.Current.CancellationToken));
        var done = await sessions.RestoreContextAsync(session, TestContext.Current.CancellationToken);

        ResultIds(done).Should().Equal("c1");
        done.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Single().Result!.ToString().Should().Be("page text");
        done[^1].Text.Should().Be("The page says hello.");
    }

    [Fact]
    public async Task TextTheModelWroteBesideAHeldCall_ComesBeforeTheCall_SoTheResultFollowsIt()
    {
        var (turns, sessions, session, _) = await StartAsync(
            ScriptedChatClient.SaysThenCalls("Let me check the page.", ("c1", "read_page")), ScriptedChatClient.Says("It says hello."));

        await Drain(turns.RunAsync(Asking("read it"), TestContext.Current.CancellationToken));
        await Drain(turns.ContinueAsync(new ToolResultRequest([new HostToolResult("c1", "page text")]), TestContext.Current.CancellationToken));
        var history = await sessions.RestoreContextAsync(session, TestContext.Current.CancellationToken);

        var callAt = history.ToList().FindIndex(m => m.Contents.OfType<FunctionCallContent>().Any());
        callAt.Should().BeGreaterThan(0);
        history[callAt].Text.Should().Be("Let me check the page.", "the text and the call it introduced are one message, as the model sent them");
        history[callAt].Contents.Select(c => c.GetType()).Should().Equal([typeof(TextContent), typeof(FunctionCallContent)], "the text precedes the call");
        history[callAt + 1].Role.Should().Be(ChatRole.Tool, "the result is the very next message after its call");
        ResultIds(history).Should().Equal("c1");
        HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []).Should().BeSameAs(history, "nothing is left open to close");
    }

    [Fact]
    public async Task AMixedRoundClosedByTheHost_LeavesEveryCallWithExactlyOneResultInTheTranscript()
    {
        var (turns, sessions, session, _) = await StartAsync(
            ScriptedChatClient.SaysThenCalls("I will do both.", ("s1", "server_tool"), ("h1", "read_page")), ScriptedChatClient.Says("separately then"));

        await Drain(turns.RunAsync(Asking("both"), TestContext.Current.CancellationToken));
        var history = await sessions.RestoreContextAsync(session, TestContext.Current.CancellationToken);

        var calls = history.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).Select(c => c.CallId).ToList();
        calls.Should().BeEquivalentTo(["s1", "h1"]);
        ResultIds(history).Should().BeEquivalentTo(["s1", "h1"], "each call is answered once, none twice");
        HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []).Should().BeSameAs(history, "every result follows its call - nothing is left for the restore to close");
        history.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Single(r => r.CallId == "s1").Result!.ToString()
            .Should().Contain("None of these calls was run", "the server call was not run, and the transcript says so as the model was told - not an empty result");
        (await sessions.ReadTranscriptAsync(session, TestContext.Current.CancellationToken)).OfType<ToolResultEntry>()
            .Should().HaveCount(2).And.OnlyContain(r => r.Refusal == "mixed_round", "as the live tool_end says");
    }

    [Fact]
    public async Task ACancelWhileWaiting_ClosesTheCallsInTheTranscriptToo()
    {
        var (turns, sessions, session, _) = await StartAsync(ScriptedChatClient.Calls(("c1", "read_page"), ("c2", "read_page")));
        await Drain(turns.RunAsync(Asking("two"), TestContext.Current.CancellationToken));

        await Drain(turns.CancelAsync(TestContext.Current.CancellationToken));

        ResultIds(await sessions.RestoreContextAsync(session, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(["c1", "c2"]);
    }

    // ── the restore repair ────────────────────────────────────────────

    private static ChatMessage Calling(params string[] ids) =>
        new(ChatRole.Assistant, [.. ids.Select(id => (AIContent)new FunctionCallContent(id, "read_page", new Dictionary<string, object?>()))]);

    private static ChatMessage Answering(params string[] ids) =>
        new(ChatRole.Tool, [.. ids.Select(id => (AIContent)new FunctionResultContent(id, "ok"))]);

    [Fact]
    public void ARestoredHistoryThatEndsOnAnUnansweredCall_GetsItClosedAsFailed()
    {
        List<ChatMessage> history = [new(ChatRole.User, "read"), Calling("c1")];

        var repaired = HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []);

        repaired.Should().HaveCount(3);
        repaired[2].Role.Should().Be(ChatRole.Tool);
        var closed = repaired[2].Contents.OfType<FunctionResultContent>().Should().ContainSingle().Which;
        closed.CallId.Should().Be("c1");
        closed.Exception.Should().NotBeNull("it is closed as a failure");
        closed.Result!.ToString().Should().Contain("stopped");
    }

    [Fact]
    public void AnUnansweredCallInTheMiddle_IsClosedRightAfterItsMessage()
    {
        List<ChatMessage> history = [new(ChatRole.User, "read"), Calling("c1"), new(ChatRole.User, "never mind"), new(ChatRole.Assistant, "ok")];

        var repaired = HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []);

        repaired.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User, ChatRole.Assistant);
    }

    [Fact]
    public void ABatchThatIsPartlyAnswered_GetsOnlyTheMissingCallClosed()
    {
        List<ChatMessage> history = [new(ChatRole.User, "x"), Calling("c1", "c2"), Answering("c1")];

        var repaired = HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []);

        ResultIds(repaired).Should().BeEquivalentTo(["c1", "c2"]);
        repaired.Count(m => m.Role == ChatRole.Tool).Should().Be(2);
    }

    [Fact]
    public void AnAnsweredHistory_IsReturnedAsItIs()
    {
        List<ChatMessage> history = [new(ChatRole.User, "x"), Calling("c1"), Answering("c1"), new(ChatRole.Assistant, "done")];

        HistoryRepair.CloseUnansweredCalls(history, skipCallIds: []).Should().BeSameAs(history);
    }

    [Fact]
    public void ACallWithAnOpenApprovalWait_IsLeftForTheResume()
    {
        List<ChatMessage> history = [new(ChatRole.User, "x"), Calling("approval-call", "host-call")];

        var repaired = HistoryRepair.CloseUnansweredCalls(history, skipCallIds: ["approval-call"]);

        ResultIds(repaired).Should().Equal("host-call");
    }
}
