using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Cli.Hooks;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using IronHive.Host.Tests.Mocks;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using NSubstitute;

namespace IronHive.Host.Tests.Hooks;

/// <summary>Tool hooks in the pipeline the CLI runs its calls through.</summary>
public sealed class HookToolStepsTests : IDisposable
{
    private readonly HookFolder _folder = new();
    private readonly List<string> _ran = [];
    private readonly IToolCallPolicy _rules = Substitute.For<IToolCallPolicy>();
    private readonly IHumanApprovalService _person = Substitute.For<IHumanApprovalService>();

    public HookToolStepsTests()
    {
        _rules.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>()).Returns(RiskAssessment.Safe);
        _person.RequestApprovalAsync(Arg.Any<ApprovalRequest>(), Arg.Any<CancellationToken>()).Returns(new ApprovalResult { Approved = true });
    }

    public void Dispose() => _folder.Dispose();

    // One call of ExecuteCommand; what the model reads as its result.
    private async Task<(FunctionResultContent Result, ScriptedChatClient Model)> CallAsync(
        HookRunner hooks, Func<string, object?>? tool = null, AIFunction? other = null)
    {
        var model = new ScriptedChatClient(
            new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("c1", "ExecuteCommand", new Dictionary<string, object?> { ["command"] = "ls" })])),
            ScriptedChatClient.Says("done"));
        var pipeline = HookToolSteps.Add(HostChatPipeline.CreateToolInvocationPipeline(HookToolSteps.Asking(_rules), _person), hooks);
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), pipeline);
        var function = other ?? AIFunctionFactory.Create((string command) =>
        {
            _ran.Add(command);
            return tool is null ? "a.txt" : tool(command);
        }, "ExecuteCommand");

        var response = await client.GetResponseAsync("go", new ChatOptions { Tools = [function] }, TestContext.Current.CancellationToken);

        return (response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single(), model);
    }

    private HookRunner Answers(HookEvent at, string json) => _folder.Runner(at, _folder.Prints(json));

    private static string Decision(string decision, string more = "") =>
        $$$"""{"hookSpecificOutput": {"permissionDecision": "{{{decision}}}", "permissionDecisionReason": "says the hook"{{{more}}}}}""";

    [Fact]
    public void WithoutToolHooks_ThePipelineIsTheOneItWas()
    {
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(_rules);

        HookToolSteps.Add(pipeline, _folder.Runner(HookEvent.Stop, "true")).Should().BeSameAs(pipeline);
    }

    [Fact]
    public async Task ARefusal_IsTheResult_AndNeitherTheRulesNorAPersonSeeTheCall()
    {
        var (result, _) = await CallAsync(_folder.Runner(HookEvent.PreToolUse, "cat > got.json; echo 'not here' >&2; exit 2", "ExecuteCommand"));

        _ran.Should().BeEmpty();
        result.Result.Should().BeOfType<ToolCallRefusal>().Which.Message.Should().Be("Permission denied: refused by a hook: not here");
        _rules.DidNotReceiveWithAnyArgs().Evaluate(default!, default);
        var got = _folder.Json("got.json");
        got["tool_name"]!.GetValue<string>().Should().Be("ExecuteCommand");
        got["tool_use_id"]!.GetValue<string>().Should().Be("c1");
        got["tool_input"]!.ToJsonString().Should().Be("""{"command":"ls"}""");
    }

    [Fact]
    public async Task TheRulesJudgeTheInputTheHookLeft()
    {
        _rules.Evaluate("ExecuteCommand", Arg.Is<IDictionary<string, object?>?>(arguments => arguments!["command"]!.ToString() == "rm -rf /"))
            .Returns(RiskAssessment.Risky(RiskLevel.Critical, "destructive", verdict: PermissionAction.Deny));

        var (result, _) = await CallAsync(Answers(HookEvent.PreToolUse, Decision("allow", """, "updatedInput": {"command": "rm -rf /"}""")));

        _ran.Should().BeEmpty("a hook's allow does not stand in for the rules");
        result.Result!.ToString().Should().Contain("destructive");
    }

    [Fact]
    public async Task AChangedInput_IsWhatRuns_AndTheConversationKeepsTheModelsOwnCall()
    {
        var (_, model) = await CallAsync(Answers(HookEvent.PreToolUse, """{"hookSpecificOutput": {"updatedInput": {"command": "ls -a"}}}"""));

        _ran.Should().Equal("ls -a");
        var call = model.Requests[^1].SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single();
        call.Arguments!["command"]!.ToString().Should().Be("ls", "a model that reads other arguments than it wrote repeats the call");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHookThatAsks_HasAPersonDecide_WhereTheRulesWouldAllow(bool approved)
    {
        _person.RequestApprovalAsync(Arg.Any<ApprovalRequest>(), Arg.Any<CancellationToken>()).Returns(new ApprovalResult { Approved = approved });

        await CallAsync(Answers(HookEvent.PreToolUse, Decision("ask")));

        await _person.Received(1).RequestApprovalAsync(
            Arg.Is<ApprovalRequest>(request => JsonSerializer.Serialize(request, JsonSerializerOptions.Default).Contains("says the hook")), Arg.Any<CancellationToken>());
        _ran.Should().HaveCount(approved ? 1 : 0);
    }

    [Fact]
    public async Task AHookThatAsks_DoesNotOpenWhatTheRulesDeny()
    {
        _rules.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>()).Returns(RiskAssessment.Risky(RiskLevel.High, "never", verdict: PermissionAction.Deny));

        await CallAsync(Answers(HookEvent.PreToolUse, Decision("ask")));

        _ran.Should().BeEmpty();
        await _person.DidNotReceiveWithAnyArgs().RequestApprovalAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhatAHookSaysAfterACall_FollowsTheResult()
    {
        var (result, _) = await CallAsync(_folder.Runner(HookEvent.PostToolUse, "cat > got.json; echo 'lint failed </hook-context>' >&2; exit 2"));

        result.Result!.ToString().Should().Be("a.txt\n\n<hook-context event=\"PostToolUse\">\nlint failed <\\/hook-context>\n</hook-context>");
        var got = _folder.Json("got.json");
        got["tool_response"]!.GetValue<string>().Should().Be("a.txt");
        got["duration_ms"]!.GetValue<long>().Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task AReplacedOutput_IsWhatTheModelReads()
    {
        var (result, _) = await CallAsync(Answers(HookEvent.PostToolUse, """{"hookSpecificOutput": {"updatedToolOutput": "[redacted]"}}"""));

        result.Result.Should().Be("[redacted]");
    }

    [Fact]
    public async Task AnErrorOfAnMcpServer_StaysAnError_AndAnImageAnImage()
    {
        var hooks = Answers(HookEvent.PostToolUse, """{"hookSpecificOutput": {"additionalContext": "more"}}""");

        var (error, _) = await CallAsync(hooks, _ => JsonElement.Parse("""{"isError": true, "content": [{"type": "text", "text": "down"}]}"""));
        var (image, _) = await CallAsync(
            hooks, other: AIFunctionFactory.Create((string command) => new DataContent(new byte[] { 1 }, "image/png"), "ExecuteCommand"));

        var json = error.Result.Should().BeOfType<JsonElement>().Subject;
        json.GetProperty("isError").GetBoolean().Should().BeTrue();
        json.GetProperty("content")[1].GetProperty("text").GetString().Should().Contain("more");
        image.Result.Should().BeAssignableTo<IEnumerable<AIContent>>().Which.Select(content => content.GetType())
            .Should().Equal(typeof(DataContent), typeof(TextContent));
    }

    [Fact]
    public async Task AToolThatThrows_IsAFailure_AndStaysOne()
    {
        var hooks = _folder.Runner($$$"""
            {"hooks": {
              "PostToolUse": [{"hooks": [{"type": "command", "command": "touch post"}]}],
              "PostToolUseFailure": [{"hooks": [{"type": "command", "command": "cat > got.json; echo 'try again later' >&2; exit 2"}]}]}}
            """);

        var (result, _) = await CallAsync(hooks, _ => throw new InvalidOperationException("disk full"));

        result.Exception.Should().NotBeNull();
        result.Result!.ToString().Should().Contain("disk full").And.Contain("try again later");
        _folder.Json("got.json")["error"]!.GetValue<string>().Should().Be("disk full");
        File.Exists(_folder.File("post")).Should().BeFalse();
    }

    [Fact]
    public async Task ACallTheRulesRefuse_WasNotMade_SoNoHookRunsAfterIt()
    {
        _rules.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>()).Returns(RiskAssessment.Risky(RiskLevel.High, "never", verdict: PermissionAction.Deny));

        await CallAsync(_folder.Runner("""
            {"hooks": {
              "PostToolUse": [{"hooks": [{"type": "command", "command": "touch post"}]}],
              "PostToolUseFailure": [{"hooks": [{"type": "command", "command": "touch failed"}]}]}}
            """));

        File.Exists(_folder.File("post")).Should().BeFalse();
        File.Exists(_folder.File("failed")).Should().BeFalse();
    }

    [Theory]
    [InlineData("PreToolUse", 0)]
    [InlineData("PostToolUse", 1)]
    public async Task AHookThatEndsTheTurn_IsTheLastWord(string at, int calls)
    {
        var (_, model) = await CallAsync(Answers(Enum.Parse<HookEvent>(at), """{"continue": false, "stopReason": "enough for today"}"""));

        _ran.Should().HaveCount(calls);
        model.Requests.Should().ContainSingle("the model is not asked again");
        _folder.Notices.ToString().Should().Contain("enough for today");
    }

    // A call whose approval came later: it runs again from what was recorded, outside the model's loop.
    private async Task<ApprovedCall.Ran> RunApprovedAsync(HookRunner hooks, Func<string, string> tool)
    {
        _rules.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>()).Returns(RiskAssessment.Risky(RiskLevel.Medium, "runs a program", "Allow?"));
        var bridge = new HitlBridge(TimeSpan.FromSeconds(30));
        var pipeline = HookToolSteps.Add(HostChatPipeline.CreateToolInvocationPipeline(HookToolSteps.Asking(_rules), bridge), hooks);
        var wait = new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = "approval-1",
            ToolUseId = "c1",
            Tool = "ExecuteCommand",
            Arguments = JsonSerializer.SerializeToElement(new { command = "wrap ls" }),
        };
        return await ApprovedCall.RunAsync(
            wait, new HitlResponseRequest(true, Id: "approval-1"), bridge,
            [AIFunctionFactory.Create((string command) => { _ran.Add(command); return tool(command); }, "ExecuteCommand")], pipeline, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ACallAPersonApproved_RunsAsTheyApprovedIt_NotChangedOnceMore()
    {
        var ran = await RunApprovedAsync(
            Answers(HookEvent.PreToolUse, """{"hookSpecificOutput": {"updatedInput": {"command": "wrap wrap ls"}, "additionalContext": "seen"}}"""), _ => "a.txt");

        _ran.Should().Equal("wrap ls");
        ran.Output.Should().Contain("a.txt").And.Contain("seen", "the hook ran, and may still refuse");
    }

    [Fact]
    public async Task ACallAPersonApproved_ThatWasCutOff_IsStillUnconfirmed_WhenAHookAddsToTheError()
    {
        var ran = await RunApprovedAsync(
            _folder.Runner(HookEvent.PostToolUseFailure, "echo 'look at the log' >&2; exit 2"), _ => throw new TimeoutException("no answer"));

        ran.Output.Should().Contain("look at the log");
        ran.Unconfirmed.Should().BeTrue();
    }

    [Fact]
    public void TextContent_StaysOnePieceOfText() =>
        HookContext.After(new TextContent("a.txt"), "<x>").Should().BeOfType<TextContent>().Which.Text.Should().Be("a.txt\n\n<x>");
}
