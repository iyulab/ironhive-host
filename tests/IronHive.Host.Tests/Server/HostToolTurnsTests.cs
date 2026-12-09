using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Tests.Mocks;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// A turn that offers tools the client runs: it ends <c>awaiting_host_tools</c> with the calls pending, the client
/// answers all of them in one <c>tool_result</c>, and the turn goes on - on the host's real chat pipeline, a real agent loop
/// and the real event mapper, with a scripted model.
/// </summary>
public class HostToolTurnsTests
{
    private sealed record Rig(HostToolTurns Turns, AgentLoop Loop, ScriptedChatClient Model, List<string> ServerRuns);

    private static Rig Build(params ChatResponse[] script)
    {
        var serverRuns = new List<string>();
        var serverTool = AIFunctionFactory.Create(() => { serverRuns.Add("server_tool"); return "server answer"; }, "server_tool", "Runs on the server.");
        var model = new ScriptedChatClient(script);
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(policy: null));
        var loop = new AgentLoop(client, new AgentOptions { Tools = [serverTool] });
        var turns = new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token));
        return new Rig(turns, loop, model, serverRuns);
    }

    private static UserMessageRequest Asking(string content, params string[] declared) =>
        new(content, Options: new TurnOptions
        {
            HostTools = [.. declared.Select(n => new HostToolDeclaration(n, $"{n} runs on the client.", JsonElement.Parse("""{"type":"object","properties":{}}""").Clone()))],
        });

    private static async Task<List<ServerEvent>> Collect(IAsyncEnumerable<ServerEvent> events)
    {
        var all = new List<ServerEvent>();
        await foreach (var e in events.WithCancellation(TestContext.Current.CancellationToken))
        {
            all.Add(e);
        }

        return all;
    }

    private static HostToolResult Result(string id, string output = "ok", bool isError = false) => new(id, output, isError);

    private static IEnumerable<FunctionResultContent> ResultsIn(IEnumerable<ChatMessage> messages) =>
        messages.SelectMany(m => m.Contents.OfType<FunctionResultContent>());

    [Fact]
    public async Task ATurnThatCallsAHostTool_EndsAwaitingHostTools_AndTheToolResultFinishesIt()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("The page says hello."));

        var first = await Collect(rig.Turns.RunAsync(Asking("what is on the page?", "read_page"), TestContext.Current.CancellationToken));

        first.OfType<ToolStartEvent>().Should().ContainSingle().Which.Should().Match<ToolStartEvent>(e => e.Tool == "read_page" && e.CallId == "c1" && e.HostRun);
        first.OfType<ToolEndEvent>().Should().BeEmpty("the server did not run it, so there is no outcome to report");
        first[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.AwaitingHostTools);
        rig.Turns.IsAwaiting.Should().BeTrue();

        var second = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1", "page text")]), TestContext.Current.CancellationToken));

        second.OfType<TextDeltaEvent>().Select(e => e.Content).Should().Equal("The page says hello.");
        second[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
        rig.Turns.IsAwaiting.Should().BeFalse();
        var seen = ResultsIn(rig.Model.Requests[1]).Should().ContainSingle().Which;
        seen.CallId.Should().Be("c1");
        seen.Result!.ToString().Should().Be("page text");
        seen.Exception.Should().BeNull();
        rig.Model.OfferedTools[1]!.Select(t => t.Name).Should().Contain("read_page", "the continuation offers the same declarations");
    }

    [Theory]
    [InlineData("require:read_page")]
    [InlineData("require_any")]
    public async Task ARequiredToolMode_ForcesOnlyTheFirstRequest_SoTheContinuationCanAnswer(string toolMode)
    {
        // A mode that forces a tool call must not ride along on the continuation: the model would be made to call a client tool
        // again and again, and the turn could never finish.
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("done"));
        var message = new UserMessageRequest("read it", Options: new TurnOptions(ToolMode: toolMode)
        {
            HostTools = [new HostToolDeclaration("read_page", "Reads.", JsonElement.Parse("""{"type":"object"}""").Clone())],
        });

        await Collect(rig.Turns.RunAsync(message, TestContext.Current.CancellationToken));
        var finished = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1")]), TestContext.Current.CancellationToken));

        rig.Model.ToolModes[0].Should().BeOfType<RequiredChatToolMode>("the first request is forced as asked");
        rig.Model.ToolModes[1].Should().NotBeOfType<RequiredChatToolMode>("the continuation is not");
        finished[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
    }

    [Fact]
    public async Task AClientToolThatFailed_ReachesTheModelAsAFailure()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("I could not read it."));
        await Collect(rig.Turns.RunAsync(Asking("read", "read_page"), TestContext.Current.CancellationToken));

        await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1", "no such tab", isError: true)]), TestContext.Current.CancellationToken));

        var seen = ResultsIn(rig.Model.Requests[1]).Should().ContainSingle().Which;
        seen.Result!.ToString().Should().Be("no such tab");
        seen.Exception.Should().NotBeNull("the result is marked a failure so providers with an error flag set it");
    }

    [Fact]
    public async Task ATurnWithoutHostTools_RunsAsBefore()
    {
        var rig = Build(ScriptedChatClient.Says("hello"));

        var events = await Collect(rig.Turns.RunAsync(new UserMessageRequest("hi"), TestContext.Current.CancellationToken));

        events.OfType<TextDeltaEvent>().Select(e => e.Content).Should().Equal("hello");
        events[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
        rig.Turns.IsAwaiting.Should().BeFalse();
    }

    [Fact]
    public async Task AToolResultWhenNothingIsAwaited_IsRefused_AndNothingIsSentToTheModel()
    {
        var rig = Build(ScriptedChatClient.Says("unused"));

        var events = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1")]), TestContext.Current.CancellationToken));

        events.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Code.Should().Be(ErrorCodes.NoPendingHostTools);
        rig.Model.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondToolResult_AfterTheFirstWasTaken_IsRefused()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("done"));
        await Collect(rig.Turns.RunAsync(Asking("go", "read_page"), TestContext.Current.CancellationToken));
        await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1")]), TestContext.Current.CancellationToken));

        var again = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1")]), TestContext.Current.CancellationToken));

        again.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Code.Should().Be(ErrorCodes.NoPendingHostTools);
        rig.Model.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task ResultsThatDoNotMatchThePendingCalls_AreRefusedWholesale_AndTheWaitStaysOpen()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page"), ("c2", "read_page")), ScriptedChatClient.Says("both read"));
        await Collect(rig.Turns.RunAsync(Asking("read twice", "read_page"), TestContext.Current.CancellationToken));

        var missing = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1")]), TestContext.Current.CancellationToken));
        var unknown = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1"), Result("c2"), Result("zzz")]), TestContext.Current.CancellationToken));
        var repeated = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c1"), Result("c1"), Result("c2")]), TestContext.Current.CancellationToken));

        missing.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Should().Match<ErrorEvent>(e =>
            e.Code == ErrorCodes.HostResultsMismatch && e.Message.Contains("c2", StringComparison.Ordinal));
        unknown.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Should().Match<ErrorEvent>(e =>
            e.Code == ErrorCodes.HostResultsMismatch && e.Message.Contains("zzz", StringComparison.Ordinal));
        repeated.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Code.Should().Be(ErrorCodes.HostResultsMismatch);
        rig.Turns.IsAwaiting.Should().BeTrue("a refusal never loses the wait");
        rig.Model.Requests.Should().ContainSingle("nothing reached the model");

        var ok = await Collect(rig.Turns.ContinueAsync(new ToolResultRequest([Result("c2", "two"), Result("c1", "one")]), TestContext.Current.CancellationToken));

        ok[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
        ResultsIn(rig.Model.Requests[1]).Select(r => r.CallId).Should().BeEquivalentTo(["c1", "c2"]);
    }

    [Fact]
    public async Task AUserMessageWhileCallsArePending_IsRefused_NamingThem()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")));
        await Collect(rig.Turns.RunAsync(Asking("go", "read_page"), TestContext.Current.CancellationToken));

        var refused = await Collect(rig.Turns.RunAsync(new UserMessageRequest("never mind"), TestContext.Current.CancellationToken));

        refused.Should().ContainSingle().Which.Should().BeOfType<ErrorEvent>().Which.Should().Match<ErrorEvent>(e =>
            e.Code == ErrorCodes.HostToolsPending && e.Message.Contains("c1", StringComparison.Ordinal));
        rig.Turns.IsAwaiting.Should().BeTrue();
        rig.Model.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task ACancelWhileCallsArePending_ClosesThemAsFailed_SoTheConversationCanGoOn()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page"), ("c2", "read_page")), ScriptedChatClient.Says("fresh start"));
        await Collect(rig.Turns.RunAsync(Asking("go", "read_page"), TestContext.Current.CancellationToken));

        var closed = await Collect(rig.Turns.CancelAsync(TestContext.Current.CancellationToken));

        closed.OfType<ToolEndEvent>().Select(e => (e.CallId, e.Success)).Should().BeEquivalentTo([("c1", false), ("c2", false)]);
        rig.Turns.IsAwaiting.Should().BeFalse();

        var next = await Collect(rig.Turns.RunAsync(new UserMessageRequest("new question"), TestContext.Current.CancellationToken));

        next[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
        var seen = ResultsIn(rig.Model.Requests[1]).ToList();
        seen.Select(r => r.CallId).Should().BeEquivalentTo(["c1", "c2"]);
        seen.Should().OnlyContain(r => r.Exception != null);
    }

    [Fact]
    public async Task ClosingTheWaitWithAReason_TellsTheClientAndTheModelThatReason()
    {
        var rig = Build(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("fresh"));
        await Collect(rig.Turns.RunAsync(Asking("go", "read_page"), TestContext.Current.CancellationToken));

        var closed = await Collect(rig.Turns.CloseWaitingAsync("another turn ran first", TestContext.Current.CancellationToken));
        await Collect(rig.Turns.RunAsync(new UserMessageRequest("next"), TestContext.Current.CancellationToken));

        closed.OfType<ToolEndEvent>().Should().ContainSingle().Which.Output.Should().Be("another turn ran first");
        ResultsIn(rig.Model.Requests[1]).Should().ContainSingle().Which.Result!.ToString().Should().Be("another turn ran first");
        rig.Turns.IsAwaiting.Should().BeFalse();
    }

    [Fact]
    public async Task ACancelWhenNothingIsPending_DoesNothing()
    {
        var rig = Build();

        (await Collect(rig.Turns.CancelAsync(TestContext.Current.CancellationToken))).Should().BeEmpty();
    }

    [Fact]
    public async Task AMixedRound_IsClosedByTheHost_AndTheTurnGoesOnOnTheSameStream()
    {
        var rig = Build(ScriptedChatClient.Calls(("s1", "server_tool"), ("h1", "read_page")), ScriptedChatClient.Says("I will call them separately."));

        var events = await Collect(rig.Turns.RunAsync(Asking("do both", "read_page"), TestContext.Current.CancellationToken));

        events.OfType<ToolStartEvent>().Select(e => (e.CallId, e.HostRun)).Should().BeEquivalentTo([("s1", false), ("h1", true)]);
        var ends = events.OfType<ToolEndEvent>().ToList();
        ends.Select(e => e.CallId).Should().BeEquivalentTo(["s1", "h1"]);
        ends.Should().OnlyContain(e => !e.Success && e.Refusal == ToolRefusalCodes.MixedRound);
        events.OfType<TextDeltaEvent>().Select(e => e.Content).Should().Equal("I will call them separately.");
        var end = events.OfType<TurnEndEvent>().Should().ContainSingle("the closing round is part of the same turn").Which;
        end.StopReason.Should().Be(StopReasons.Completed);
        end.InputTokens.Should().Be(20);
        end.OutputTokens.Should().Be(10);
        rig.ServerRuns.Should().BeEmpty("the server tool was not run in the mixed round");
        rig.Turns.IsAwaiting.Should().BeFalse();
        ResultsIn(rig.Model.Requests[1]).Select(r => r.CallId).Should().BeEquivalentTo(["s1", "h1"]);
    }

    [Fact]
    public async Task AModelThatKeepsMixingRounds_EndsTheTurnAsAStepLimit_WithAValidHistory()
    {
        ChatResponse Mixed(int n) => ScriptedChatClient.Calls(($"s{n}", "server_tool"), ($"h{n}", "read_page"));
        var rig = Build(Mixed(1), Mixed(2), Mixed(3), Mixed(4), ScriptedChatClient.Says("unused"));

        var events = await Collect(rig.Turns.RunAsync(Asking("again", "read_page"), TestContext.Current.CancellationToken));

        var end = events.OfType<TurnEndEvent>().Should().ContainSingle().Which;
        end.StopReason.Should().Be(StopReasons.StepLimit);
        rig.Model.Requests.Should().HaveCount(4, "the first round and three closings that went on; the fourth is closed and the turn ends");
        rig.Turns.IsAwaiting.Should().BeFalse();
        rig.Loop.History[^1].Role.Should().Be(ChatRole.Tool, "every call of the last round is answered");
    }

    [Fact]
    public async Task ARoundOfServerToolsOnly_IsNotTouchedWhenHostToolsAreDeclared()
    {
        var rig = Build(ScriptedChatClient.Calls(("s1", "server_tool")), ScriptedChatClient.Says("server answered"));

        var events = await Collect(rig.Turns.RunAsync(Asking("use the server", "read_page"), TestContext.Current.CancellationToken));

        rig.ServerRuns.Should().Equal("server_tool");
        events.OfType<ToolEndEvent>().Should().ContainSingle().Which.Refusal.Should().BeNull();
        events[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
    }

    [Fact]
    public async Task InvalidDeclarations_FailTheTurnBeforeItStarts()
    {
        var rig = Build(ScriptedChatClient.Says("unused"));

        var act = async () => await Collect(rig.Turns.RunAsync(Asking("go", "server_tool"), TestContext.Current.CancellationToken));

        await act.Should().ThrowAsync<InvalidHostToolsException>();
        rig.Model.Requests.Should().BeEmpty();
        rig.Turns.IsAwaiting.Should().BeFalse();
    }

    [Fact]
    public async Task AToolRegisteredAfterTheSessionStarted_IsSeenByLaterTurnOptions()
    {
        // `IAgentLoop.Tools` is a snapshot and an MCP server can connect later: the turn reads the loop's tools when it starts.
        var tools = new List<AITool> { AIFunctionFactory.Create(() => "x", "server_tool") };
        var model = new ScriptedChatClient(ScriptedChatClient.Says("ok"));
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(policy: null));
        var loop = new AgentLoop(client, new AgentOptions { Tools = tools });
        var turns = new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token));
        tools.Add(AIFunctionFactory.Create(() => "late", "late_tool"));

        var events = await Collect(turns.RunAsync(
            new UserMessageRequest("go", Options: new TurnOptions(ToolNames: ["late_tool"])), TestContext.Current.CancellationToken));

        events.OfType<ErrorEvent>().Should().BeEmpty();
        model.OfferedTools[0]!.Select(t => t.Name).Should().Equal("late_tool");
    }

    [Fact]
    public async Task TheDeclarationsBelongToTheTurn_NotToTheNextOne()
    {
        var rig = Build(ScriptedChatClient.Says("first"), ScriptedChatClient.Says("second"));
        await Collect(rig.Turns.RunAsync(Asking("one", "read_page"), TestContext.Current.CancellationToken));

        await Collect(rig.Turns.RunAsync(new UserMessageRequest("two"), TestContext.Current.CancellationToken));

        rig.Model.OfferedTools[0]!.Select(t => t.Name).Should().Contain("read_page");
        (rig.Model.OfferedTools[1] ?? []).Select(t => t.Name).Should().NotContain("read_page");
    }

    // A server that keeps no history: every request builds a fresh loop and engine, loads the client's conversation with the
    // request's answer, and goes on. One scripted model plays both requests.
    private static (HostToolTurns Turns, IAgentLoop Loop) Fresh(ScriptedChatClient model, List<string>? serverRuns = null)
    {
        var serverTool = AIFunctionFactory.Create(() => { serverRuns?.Add("server_tool"); return "server answer"; }, "server_tool", "Runs on the server.");
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(policy: null));
        var loop = new AgentLoop(client, new AgentOptions { Tools = [serverTool] });
        return (new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token)), loop);
    }

    [Fact]
    public async Task AClientHeldHistory_GoesOnFromItsAnswer_OnAFreshEngine()
    {
        var model = new ScriptedChatClient([ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("The page says hello.")]);
        var request = Asking("what is on the page?", "read_page");

        var (first, firstLoop) = Fresh(model);
        var waiting = await Collect(first.RunAsync(request, TestContext.Current.CancellationToken));
        waiting[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.AwaitingHostTools);
        var held = ClientHistory.FromChatMessages(firstLoop.History);

        var (second, secondLoop) = Fresh(model);
        await secondLoop.InitializeHistoryAsync(
            ClientHistory.ToChatMessages(held, answering: [Result("c1", "page text")], answerableTools: ["read_page"]), TestContext.Current.CancellationToken);
        var finished = await Collect(second.ResumeAsync(request.Options, TestContext.Current.CancellationToken));

        finished.OfType<TextDeltaEvent>().Select(e => e.Content).Should().Equal("The page says hello.");
        finished[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.Completed);
        ResultsIn(model.Requests[1]).Should().ContainSingle().Which.Result!.ToString().Should().Be("page text");
        model.OfferedTools[1]!.Select(t => t.Name).Should().Contain("read_page", "the client sent its declarations again");
        ClientHistory.FromChatMessages(secondLoop.History)[^1].Text.Should().Be("The page says hello.");
    }

    [Fact]
    public async Task AResumedTurn_ThatCallsTheClientAgain_EndsWaitingAgain()
    {
        var model = new ScriptedChatClient([ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Calls(("c2", "read_page")), ScriptedChatClient.Says("done")]);
        var request = Asking("read twice", "read_page");
        var (first, firstLoop) = Fresh(model);
        await Collect(first.RunAsync(request, TestContext.Current.CancellationToken));

        var (second, secondLoop) = Fresh(model);
        await secondLoop.InitializeHistoryAsync(
            ClientHistory.ToChatMessages(ClientHistory.FromChatMessages(firstLoop.History), answering: [Result("c1")], answerableTools: ["read_page"]),
            TestContext.Current.CancellationToken);
        var again = await Collect(second.ResumeAsync(request.Options, TestContext.Current.CancellationToken));

        again.OfType<ToolStartEvent>().Should().ContainSingle().Which.Should().Match<ToolStartEvent>(e => e.CallId == "c2" && e.HostRun);
        again[^1].Should().BeOfType<TurnEndEvent>().Which.StopReason.Should().Be(StopReasons.AwaitingHostTools);
        ClientHistory.FromChatMessages(secondLoop.History)[^1].Calls.Should().ContainSingle().Which.CallId.Should().Be("c2");
    }

    [Fact]
    public async Task AResume_WithoutAnAnswerAtTheEnd_IsRefusedBeforeTheModel()
    {
        var model = new ScriptedChatClient([ScriptedChatClient.Says("never")]);
        var (turns, loop) = Fresh(model);
        await loop.InitializeHistoryAsync([new ChatMessage(ChatRole.User, "hi")], TestContext.Current.CancellationToken);

        var act = async () => await Collect(turns.ResumeAsync(options: null, TestContext.Current.CancellationToken));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*does not end with the answer*");
        model.Requests.Should().BeEmpty();
    }
}
