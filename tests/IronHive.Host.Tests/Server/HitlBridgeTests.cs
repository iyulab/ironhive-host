using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AwesomeAssertions;
using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// The wire approver: an <c>Ask</c> verdict becomes a <c>hitl_request</c>, the matching <c>hitl_response</c> answers it, and
/// every way of not answering (no client, timeout, disconnect) is a rejection the model reads. The runner facts drive
/// <see cref="AgentServerRunner"/> over real JSON lines, so ordering and line integrity are observed where a client sees them.
/// </summary>
public class HitlBridgeTests
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static ApprovalRequest Request(string tool = "WriteFile", string? callId = "call-1") => new()
    {
        ToolName = tool,
        Arguments = new Dictionary<string, object?> { ["path"] = "app.json", ["content"] = "{}" },
        RiskAssessment = RiskAssessment.Risky(RiskLevel.Medium, "Configuration file", "Allow this operation?"),
        Description = "Allow this operation?",
        CallId = callId
    };

    private static (HitlBridge Bridge, Channel<HitlRequestEvent> Sent, IDisposable Attachment) Attached(TimeSpan? timeout = null)
    {
        var bridge = new HitlBridge(timeout);
        var sent = Channel.CreateUnbounded<HitlRequestEvent>();
        var attachment = bridge.Attach((evt, _) =>
        {
            sent.Writer.TryWrite((HitlRequestEvent)evt);
            return Task.CompletedTask;
        });
        return (bridge, sent, attachment);
    }

    [Fact]
    public async Task WithNoClientAttached_TheRequestIsRejected()
    {
        using var bridge = new HitlBridge();

        var result = await bridge.RequestApprovalAsync(Request(), TestContext.Current.CancellationToken);

        result.Approved.Should().BeFalse();
        result.RejectionReason.Should().Contain("no client");
        result.Unavailable.Should().BeTrue("nobody said no");
    }

    [Fact]
    public async Task WhatTheToolsServerDeclares_IsOnTheWire_AndWhatItLeftOutIsAbsent()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request() with { DeclaredHints = new DeclaredToolHints { Destructive = true, ReadOnly = false } }, ct);
        var evt = await sent.Reader.ReadAsync(ct);

        JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts).Should().Contain("\"declared_hints\":{\"read_only\":false,\"destructive\":true}");
        bridge.Resolve(new HitlResponseRequest(false, Id: evt.Id)).Should().BeTrue();
        await pending;
    }

    [Fact]
    public async Task TheRequestCarriesTheCall_AndTheMatchingAnswerApprovesIt_WithEditedArguments()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request(), ct);
        var evt = await sent.Reader.ReadAsync(ct);

        evt.ToolName.Should().Be("WriteFile");
        evt.CallId.Should().Be("call-1");
        evt.Target.Should().Be("app.json");
        evt.Action.Should().Be("Configuration file");
        evt.Level.Should().Be("medium");
        evt.Arguments!.Value.GetProperty("path").GetString().Should().Be("app.json");

        var edited = new Dictionary<string, JsonElement> { ["path"] = JsonSerializer.SerializeToElement("other.json") };
        bridge.Resolve(new HitlResponseRequest(true, Id: evt.Id, ModifiedArguments: edited, AlwaysApprove: true)).Should().BeTrue();

        var result = await pending;
        result.Approved.Should().BeTrue();
        result.AlwaysApprove.Should().BeTrue();
        ((JsonElement)result.ModifiedArguments!["path"]!).GetString().Should().Be("other.json");
    }

    [Fact]
    public async Task AnApprovalThatCoversThisCallOnly_ReachesTheApprovalServiceCallerAsSuch()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var scoped = bridge.RequestApprovalAsync(Request(callId: "call-s"), ct);
        var scopedEvt = await sent.Reader.ReadAsync(ct);
        var plain = bridge.RequestApprovalAsync(Request(callId: "call-p"), ct);
        var plainEvt = await sent.Reader.ReadAsync(ct);

        bridge.Resolve(new HitlResponseRequest(true, Id: scopedEvt.Id, ThisCallOnly: true)).Should().BeTrue();
        bridge.Resolve(new HitlResponseRequest(true, Id: plainEvt.Id)).Should().BeTrue();

        var scopedResult = await scoped;
        scopedResult.Approved.Should().BeTrue();
        scopedResult.ThisCallOnly.Should().BeTrue();
        scopedResult.AlwaysApprove.Should().BeFalse();
        (await plain).ThisCallOnly.Should().BeFalse("what an approval covers stays the approver's policy unless it says this call only");
    }

    [Fact]
    public async Task ARefusal_NeverCarriesAScope()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request(), ct);
        var evt = await sent.Reader.ReadAsync(ct);
        bridge.Resolve(new HitlResponseRequest(false, "no", Id: evt.Id, ThisCallOnly: true)).Should().BeTrue();

        var result = await pending;
        result.Approved.Should().BeFalse();
        result.ThisCallOnly.Should().BeFalse();
        result.RejectionReason.Should().Be("no");
    }

    [Fact]
    public async Task ADelegatedAgentsCall_NamesTheAgentOnTheWire_AndTheSessionsOwnCallDoesNot()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var delegated = bridge.RequestApprovalAsync(Request(callId: "call-d") with { DelegatedBy = "research" }, ct);
        var delegatedEvt = await sent.Reader.ReadAsync(ct);
        var own = bridge.RequestApprovalAsync(Request(callId: "call-o"), ct);
        var ownEvt = await sent.Reader.ReadAsync(ct);

        delegatedEvt.DelegatedBy.Should().Be("research");
        ownEvt.DelegatedBy.Should().BeNull();
        JsonSerializer.Serialize<ServerEvent>(delegatedEvt, JsonOpts).Should().Contain("\"delegated_by\":\"research\"");
        JsonSerializer.Serialize<ServerEvent>(ownEvt, JsonOpts).Should().NotContain("delegated_by");

        bridge.Resolve(new HitlResponseRequest(true, Id: delegatedEvt.Id)).Should().BeTrue();
        bridge.Resolve(new HitlResponseRequest(true, Id: ownEvt.Id)).Should().BeTrue();
        (await delegated).Approved.Should().BeTrue();
        (await own).Approved.Should().BeTrue();
    }

    [Fact]
    public async Task TwoWaitingRequests_AreAnsweredByTheirIds_InEitherOrder()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var first = bridge.RequestApprovalAsync(Request(callId: "a"), ct);
        var second = bridge.RequestApprovalAsync(Request(callId: "b"), ct);
        var e1 = await sent.Reader.ReadAsync(ct);
        var e2 = await sent.Reader.ReadAsync(ct);
        var byCall = new[] { e1, e2 }.ToDictionary(e => e.CallId!);

        // An answer without an id is ambiguous while two wait: dropped, both keep waiting.
        bridge.Resolve(new HitlResponseRequest(true)).Should().BeFalse();

        bridge.Resolve(new HitlResponseRequest(false, "not b", byCall["b"].Id)).Should().BeTrue();
        bridge.Resolve(new HitlResponseRequest(true, Id: byCall["a"].Id)).Should().BeTrue();

        (await first).Approved.Should().BeTrue();
        var b = await second;
        b.Approved.Should().BeFalse();
        b.RejectionReason.Should().Be("not b");
    }

    [Fact]
    public async Task AnAnswerWithoutAnId_ResolvesTheOnlyWaitingRequest()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request(), ct);
        await sent.Reader.ReadAsync(ct);

        bridge.Resolve(new HitlResponseRequest(true)).Should().BeTrue();
        (await pending).Approved.Should().BeTrue();
    }

    [Fact]
    public async Task NoAnswerWithinTheTimeout_IsARejection()
    {
        var (bridge, _, attachment) = Attached(TimeSpan.FromMilliseconds(100));
        using var b = bridge;
        using var a = attachment;

        var result = await bridge.RequestApprovalAsync(Request(), TestContext.Current.CancellationToken);

        result.Approved.Should().BeFalse();
        result.RejectionReason.Should().Contain("no answer");
    }

    [Fact]
    public async Task CancellingTheTurn_CancelsTheWait()
    {
        var (bridge, sent, attachment) = Attached();
        using var b = bridge;
        using var a = attachment;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var pending = bridge.RequestApprovalAsync(Request(), cts.Token);
        await sent.Reader.ReadAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();

        await FluentActions.Awaiting(() => pending).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task DetachingTheClient_RejectsWhatIsStillWaiting()
    {
        var (bridge, sent, attachment) = Attached();
        using var b = bridge;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request(), ct);
        await sent.Reader.ReadAsync(ct);
        attachment.Dispose();

        var result = await pending;
        result.Approved.Should().BeFalse();
        bridge.IsAttached.Should().BeFalse();
    }

    // ── Over the stdio runner ─────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StdioRunner_AnAskedCall_WaitsForTheClientsAnswer_AndRunsOnlyOnApproval(bool approve)
    {
        var ct = TestContext.Current.CancellationToken;
        using var bridge = new HitlBridge(TimeSpan.FromSeconds(30));
        var config = PermissionConfig.CreateDefault();          // *.json edits are an Ask rule
        var gate = new ApprovalGate(new ToolCallPolicy(config), bridge);

        async IAsyncEnumerable<ServerEvent> Process(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            var args = new Dictionary<string, object?> { ["path"] = "app.json", ["content"] = "{}" };
            yield return new ToolStartEvent("WriteFile", CallId: "call-7");
            var decision = await gate.DecideAsync("WriteFile", args, "call-7", token);
            yield return new ToolEndEvent("WriteFile", decision.ShouldProceed, decision.ShouldProceed ? "wrote" : decision.Refusal!.ToString(), "call-7");
            yield return new TurnEndEvent();
        }

        var input = new LineInput();
        var output = new LineOutput();
        var runner = new AgentServerRunner(Process, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: bridge);
        var run = runner.RunAsync(input, output, ct);

        input.Enqueue("""{"type":"user_message","content":"write it"}""");
        var events = new List<ServerEvent>();
        HitlRequestEvent? request = null;
        while (request is null)
        {
            var evt = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts)!;
            events.Add(evt);
            request = evt as HitlRequestEvent;
        }

        request.CallId.Should().Be("call-7");
        input.Enqueue(JsonSerializer.Serialize<ServerRequest>(new HitlResponseRequest(approve, approve ? null : "no", request.Id), JsonOpts));

        while (events[^1] is not TurnEndEvent)
        {
            events.Add(JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts)!);
        }

        input.Complete();
        await run;

        events.Select(e => e.GetType().Name).Should().Equal(
            nameof(ToolStartEvent), nameof(HitlRequestEvent), nameof(ToolEndEvent), nameof(TurnEndEvent));
        events.OfType<ToolEndEvent>().Single().Success.Should().Be(approve);
        bridge.IsAttached.Should().BeFalse("the runner detaches when it stops");
    }

    // ── The model's own proposal ──────────────────────────────────────

    private static ModelAuthoredProposal Proposal(string? question = null)
    {
        ModelAuthoredProposal.TryCreate([new ProposalOption("a", "Write it", "keeps the file")], "a", question, out var proposal).Should().BeTrue();
        return proposal!;
    }

    [Fact]
    public async Task AModelProposal_RidesAsItsOwnField_AndTheVerifiedFieldsAreUntouched()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request() with { ModelProposal = Proposal("Is a backup needed?") }, ct);
        var evt = await sent.Reader.ReadAsync(ct);

        var proposal = evt.ModelProposal!;
        proposal.Options.Should().ContainSingle().Which.Should().Be(new ModelProposalOptionInfo("a", "Write it", "keeps the file"));
        proposal.RecommendedOptionId.Should().Be("a");
        proposal.CriterionQuestion.Should().Be("Is a backup needed?");
        evt.Description.Should().Be("Allow this operation?", "the description stays the policy's, never the model's");
        evt.Action.Should().Be("Configuration file");
        evt.ToolName.Should().Be("WriteFile");
        evt.Level.Should().Be("medium");
        evt.Arguments!.Value.GetProperty("path").GetString().Should().Be("app.json");
    }

    [Fact]
    public async Task ACallWithoutAProposal_SendsNoModelProposalField()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.RequestApprovalAsync(Request(), ct);
        var evt = await sent.Reader.ReadAsync(ct);

        pending.IsCompleted.Should().BeFalse();
        evt.ModelProposal.Should().BeNull();
        JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts).Should().NotContain("model_proposal", "an event without a proposal is what it was before the field existed");
    }

    [Fact]
    public void TheProposalIsWrittenInSnakeCase_WithoutTheFieldsItDoesNotHave_AndReadsBack()
    {
        var evt = new HitlRequestEvent("h1", "act", "t", "d", ToolName: "WriteFile")
        {
            ModelProposal = new ModelProposalInfo([new ModelProposalOptionInfo("a", "Write it", "keeps the file")], RecommendedOptionId: "a"),
        };

        var json = JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts);

        json.Should().Contain("\"model_proposal\":{\"options\":[{\"id\":\"a\",\"label\":\"Write it\",\"rationale\":\"keeps the file\"}],\"recommended_option_id\":\"a\"}");
        json.Should().NotContain("criterion_question", "an absent question is not written");
        var back = (HitlRequestEvent)JsonSerializer.Deserialize<ServerEvent>(json, JsonOpts)!;
        back.ModelProposal!.Options.Should().Equal(evt.ModelProposal.Options);
        back.ModelProposal.RecommendedOptionId.Should().Be("a");
        back.ModelProposal.CriterionQuestion.Should().BeNull();
    }

    [Fact]
    public async Task AWaitOfferedAgainAfterARestart_CarriesNoProposal_BecauseTheWaitRecordKeepsOnlyTheVerifiedFields()
    {
        var (bridge, sent, attachment) = Attached();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var wait = new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = "r-1",
            ToolUseId = "call-1",
            Tool = "WriteFile",
            Action = "Configuration file",
            Target = "app.json",
            Description = "Allow this operation?",
            Level = "medium",
        };

        var pending = bridge.ReofferAsync(wait, ct);
        var evt = await sent.Reader.ReadAsync(ct);

        pending.IsCompleted.Should().BeFalse();
        evt.Id.Should().Be("r-1");
        evt.ModelProposal.Should().BeNull();
    }

    [Fact]
    public async Task StdioRunner_TheClientsLineCarriesTheProposal_BesideTheVerifiedCall_AndTheAnswerStillDecides()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bridge = new HitlBridge(TimeSpan.FromSeconds(30));
        var gate = new ApprovalGate(new ToolCallPolicy(PermissionConfig.CreateDefault()), bridge);   // *.json edits are an Ask rule

        async IAsyncEnumerable<ServerEvent> Process(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            var args = new Dictionary<string, object?> { ["path"] = "app.json", ["content"] = "{}" };
            yield return new ToolStartEvent("WriteFile", CallId: "call-9");
            var decision = await gate.DecideAsync("WriteFile", args, "call-9", _ => ValueTask.FromResult<ModelAuthoredProposal?>(Proposal()), token);
            yield return new ToolEndEvent("WriteFile", decision.ShouldProceed, decision.ShouldProceed ? "wrote" : "refused", "call-9");
            yield return new TurnEndEvent();
        }

        var input = new LineInput();
        var output = new LineOutput();
        var runner = new AgentServerRunner(Process, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: bridge);
        var run = runner.RunAsync(input, output, ct);

        input.Enqueue("""{"type":"user_message","content":"write it"}""");
        string requestLine;
        HitlRequestEvent? request = null;
        do
        {
            requestLine = await output.Lines.ReadAsync(ct);
            request = JsonSerializer.Deserialize<ServerEvent>(requestLine, JsonOpts) as HitlRequestEvent;
        }
        while (request is null);

        requestLine.Should().Contain("\"type\":\"hitl_request\"")
            .And.Contain("\"model_proposal\":{\"options\":[{\"id\":\"a\",\"label\":\"Write it\",\"rationale\":\"keeps the file\"}],\"recommended_option_id\":\"a\"}");
        request.Description.Should().NotContain("keeps the file");

        // The proposal recommends going ahead, and the person says no: the call does not run.
        input.Enqueue(JsonSerializer.Serialize<ServerRequest>(new HitlResponseRequest(false, "no", request.Id), JsonOpts));
        ToolEndEvent? end = null;
        while (end is null)
        {
            end = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts) as ToolEndEvent;
        }

        input.Complete();
        await run;

        end.Success.Should().BeFalse();
    }

    // ── MCP URL-mode elicitation ──────────────────────────────────────

    private static ElicitRequestParams UrlElicitation() => new()
    {
        Mode = "url",
        Message = "This action needs approval before it runs.",
        ElicitationId = "apr_1",
        Url = "https://approvals.example.test/apr_1",
    };

    private static (HitlBridge Bridge, Channel<ServerEvent> Sent, IDisposable Attachment) AttachedAnyEvent(TimeSpan? timeout = null)
    {
        var bridge = new HitlBridge(timeout);
        var sent = Channel.CreateUnbounded<ServerEvent>();
        var attachment = bridge.Attach((evt, _) =>
        {
            sent.Writer.TryWrite(evt);
            return Task.CompletedTask;
        });
        return (bridge, sent, attachment);
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("decline")]
    [InlineData("cancel")]
    public async Task Elicitation_TheEventCarriesTheServersRequest_AndTheMatchingAnswerIsReturned(string action)
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("payments", UrlElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        evt.Plugin.Should().Be("payments");
        evt.Mode.Should().Be("url");
        evt.Message.Should().Be("This action needs approval before it runs.");
        evt.Url.Should().Be("https://approvals.example.test/apr_1");
        evt.ElicitationId.Should().Be("apr_1");

        bridge.ResolveElicitation(new ElicitationResponseRequest(action, evt.Id)).Should().BeTrue();
        (await pending).Action.Should().Be(action);
    }

    [Fact]
    public async Task Elicitation_AModelProposalForTheCall_RidesAsItsOwnField_ApartFromTheServersMessage()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("payments", new IronHive.Agent.Mcp.McpCallInfo("send_payment", "call_42") { ModelProposal = Proposal() }, UrlElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        evt.CallId.Should().Be("call_42");
        evt.Tool.Should().Be("send_payment");
        evt.Message.Should().Be("This action needs approval before it runs.", "the server's words are not mixed with the model's");
        evt.ModelProposal.Should().NotBeNull();
        evt.ModelProposal!.Options.Should().ContainSingle().Which.Should().Be(new ModelProposalOptionInfo("a", "Write it", "keeps the file"));
        evt.ModelProposal.RecommendedOptionId.Should().Be("a");
        JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts)
            .Should().Contain("\"model_proposal\":{\"options\":[{\"id\":\"a\",\"label\":\"Write it\",\"rationale\":\"keeps the file\"}],\"recommended_option_id\":\"a\"}");

        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id)).Should().BeTrue();
        (await pending).Action.Should().Be("accept");
    }

    [Fact]
    public async Task Elicitation_WithoutAProposal_SendsNoModelProposalField()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("payments", new IronHive.Agent.Mcp.McpCallInfo("send_payment", "call_42"), UrlElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        evt.ModelProposal.Should().BeNull();
        JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts).Should().NotContain("model_proposal", "an event without a proposal is what it was before the field existed");
        bridge.ResolveElicitation(new ElicitationResponseRequest("cancel", evt.Id)).Should().BeTrue();
        await pending;
    }

    [Fact]
    public async Task Elicitation_AnAnswerWithoutId_ResolvesTheOnlyWait_AndAnUnknownActionIsDropped()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("payments", UrlElicitation(), ct).AsTask();
        await sent.Reader.ReadAsync(ct);

        bridge.ResolveElicitation(new ElicitationResponseRequest("approve")).Should().BeFalse("not an elicitation action");
        bridge.ResolveElicitation(new ElicitationResponseRequest("accept")).Should().BeTrue();
        (await pending).Action.Should().Be("accept");
    }

    [Fact]
    public async Task Elicitation_WithNoClientAttached_IsCancelledWithoutAsking()
    {
        using var bridge = new HitlBridge();

        var result = await bridge.ElicitAsync("payments", UrlElicitation(), TestContext.Current.CancellationToken);

        result.Action.Should().Be("cancel");
    }

    [Fact]
    public async Task Elicitation_NotUrlMode_IsDeclined()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;

        var result = await bridge.ElicitAsync("forms", new ElicitRequestParams { Mode = "form", Message = "Your name?" },
            TestContext.Current.CancellationToken);

        result.Action.Should().Be("decline");
        sent.Reader.TryRead(out var none).Should().BeFalse("nothing is sent for a mode the host does not advertise");
    }

    // ── MCP form-mode elicitation (opt-in: HitlBridge.SupportsForms) ─────────

    private static ElicitRequestParams FormElicitation() => new()
    {
        Mode = "form",
        Message = "Which account should the report be filed under?",
        RequestedSchema = new ElicitRequestParams.RequestSchema
        {
            Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
            {
                ["account"] = new ElicitRequestParams.UntitledSingleSelectEnumSchema { Enum = ["alpha", "beta"] },
            },
            Required = ["account"],
        },
    };

    private static (HitlBridge Bridge, Channel<ServerEvent> Sent, IDisposable Attachment) AttachedForms(TimeSpan? timeout = null)
    {
        var bridge = new HitlBridge(timeout) { SupportsForms = true };
        var sent = Channel.CreateUnbounded<ServerEvent>();
        var attachment = bridge.Attach((evt, _) =>
        {
            sent.Writer.TryWrite(evt);
            return Task.CompletedTask;
        });
        return (bridge, sent, attachment);
    }

    private static Dictionary<string, JsonElement> Account(string value) => new() { ["account"] = JsonSerializer.SerializeToElement(value) };

    [Fact]
    public async Task FormElicitation_TheEventCarriesTheSchema_AndTheAnswersContentIsReturned()
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("reports", FormElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        evt.Mode.Should().Be("form");
        evt.Plugin.Should().Be("reports", "the person is told which side is asking");
        evt.Message.Should().Contain("Which account");
        evt.Url.Should().BeNull();
        var options = evt.RequestedSchema!.Value.GetProperty("properties").GetProperty("account").GetProperty("enum");
        options.EnumerateArray().Select(o => o.GetString()).Should().Equal("alpha", "beta");
        var line = JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts);
        line.Should().Contain("\"requested_schema\":{").And.Contain("\"mode\":\"form\"");

        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id) { Content = Account("beta") }).Should().BeTrue();
        var result = await pending;
        result.Action.Should().Be("accept");
        result.Content!["account"].GetString().Should().Be("beta");
    }

    [Fact]
    public async Task FormElicitation_AnAnswerThatBreaksTheSchema_IsRefusedWithAReason_AndTheRequestKeepsWaiting()
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var pending = bridge.ElicitAsync("reports", FormElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id) { Content = Account("gamma") }, out var refusal)
            .Should().BeFalse();
        refusal!.Problem.Should().Contain("'account'");
        refusal.Id.Should().Be(evt.Id);
        pending.IsCompleted.Should().BeFalse("the person can fix the answer while the question is open");
        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id) { Content = Account("gamma") })
            .Should().BeFalse("the one-argument form drops it the same way");

        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id) { Content = Account("alpha") }, out refusal).Should().BeTrue();
        refusal.Should().BeNull();
        (await pending).Content!["account"].GetString().Should().Be("alpha");
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("cancel")]
    public async Task FormElicitation_ADeclineOrCancel_NeedsNoContent(string action)
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var pending = bridge.ElicitAsync("reports", FormElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        bridge.ResolveElicitation(new ElicitationResponseRequest(action, evt.Id)).Should().BeTrue();

        var result = await pending;
        result.Action.Should().Be(action);
        result.Content.Should().BeNull();
    }

    [Fact]
    public async Task FormElicitation_NotEnabled_StaysDeclined_AndTheUrlEventHasNoSchemaField()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;

        bridge.SupportsForms.Should().BeFalse("off unless the host sets it");
        (await bridge.ElicitAsync("reports", FormElicitation(), ct)).Action.Should().Be("decline");

        var pending = bridge.ElicitAsync("payments", UrlElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);
        evt.RequestedSchema.Should().BeNull();
        JsonSerializer.Serialize<ServerEvent>(evt, JsonOpts).Should().NotContain("requested_schema");
        bridge.ResolveElicitation(new ElicitationResponseRequest("cancel", evt.Id)).Should().BeTrue();
        await pending;
    }

    [Fact]
    public void FormElicitation_TheResponseLineCarriesContent()
    {
        var request = JsonSerializer.Deserialize<ServerRequest>(
            """{"type":"elicitation_response","id":"e1","action":"accept","content":{"account":"beta","count":2}}""", JsonOpts);

        var response = request.Should().BeOfType<ElicitationResponseRequest>().Subject;
        response.Content!["account"].GetString().Should().Be("beta");
        response.Content["count"].GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task FormElicitation_ARefusedAnswerWithoutAnId_StillNamesTheQuestion()
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var pending = bridge.ElicitAsync("reports", FormElicitation(), ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        bridge.ResolveElicitation(new ElicitationResponseRequest("accept") { Content = Account("gamma") }, out var refusal).Should().BeFalse();

        refusal!.Id.Should().Be(evt.Id, "the client answered without an id; the refusal must still say which question it is about");
        bridge.ResolveElicitation(new ElicitationResponseRequest("cancel", evt.Id)).Should().BeTrue();
        await pending;
    }

    [Fact]
    public async Task UrlElicitation_ThatCarriesASchema_IsStillAUrlStep_AndAcceptNeedsNoContent()
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var request = UrlElicitation();
        request.RequestedSchema = FormElicitation().RequestedSchema;
        var pending = bridge.ElicitAsync("payments", request, ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        evt.Mode.Should().Be("url");
        evt.RequestedSchema.Should().BeNull();
        bridge.ResolveElicitation(new ElicitationResponseRequest("accept", evt.Id)).Should().BeTrue("the mode decides, not a stray schema");
        (await pending).Action.Should().Be("accept");
    }

    [Fact]
    public async Task FormElicitation_TheWireSchemaKeepsTitledChoicesMultiSelectsAndBounds()
    {
        var (bridge, sent, attachment) = AttachedForms();
        using var _ = bridge;
        using var __ = attachment;
        var ct = TestContext.Current.CancellationToken;
        var request = new ElicitRequestParams
        {
            Mode = "form",
            Message = "m",
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    ["one"] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                    {
                        Title = "One",
                        OneOf = [new ElicitRequestParams.EnumSchemaOption { Const = "a", Title = "A" }],
                    },
                    ["many"] = new ElicitRequestParams.TitledMultiSelectEnumSchema
                    {
                        Items = new ElicitRequestParams.TitledEnumItemsSchema { AnyOf = [new ElicitRequestParams.EnumSchemaOption { Const = "x", Title = "X" }] },
                        MinItems = 1,
                    },
                    ["note"] = new ElicitRequestParams.StringSchema { MaxLength = 10 },
                },
                Required = ["one"],
            },
        };
        var pending = bridge.ElicitAsync("model", request, ct).AsTask();
        var evt = (ElicitationRequestEvent)await sent.Reader.ReadAsync(ct);

        var schema = evt.RequestedSchema!.Value;
        schema.GetProperty("type").GetString().Should().Be("object");
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("one");
        var one = schema.GetProperty("properties").GetProperty("one").GetProperty("oneOf")[0];
        one.GetProperty("const").GetString().Should().Be("a");
        one.GetProperty("title").GetString().Should().Be("A");
        var many = schema.GetProperty("properties").GetProperty("many");
        many.GetProperty("type").GetString().Should().Be("array");
        many.GetProperty("minItems").GetInt32().Should().Be(1);
        many.GetProperty("items").GetProperty("anyOf")[0].GetProperty("const").GetString().Should().Be("x");
        schema.GetProperty("properties").GetProperty("note").GetProperty("maxLength").GetInt32().Should().Be(10);

        bridge.ResolveElicitation(new ElicitationResponseRequest("cancel", evt.Id)).Should().BeTrue();
        await pending;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StdioRunner_AShutdownWhileAQuestionIsOpen_EndsItInsteadOfWaitingForItsTimeout(bool withASession)
    {
        var ct = TestContext.Current.CancellationToken;
        using var bridge = new HitlBridge(TimeSpan.FromSeconds(60)) { SupportsForms = true };
        if (withASession)
        {
            bridge.WaitLog = Substitute.For<IApprovalWaitLog>();
        }

        async IAsyncEnumerable<ServerEvent> Process(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            yield return new ToolStartEvent("ask_user", CallId: "call-9");
            var answer = await bridge.ElicitAsync("model", FormElicitation(), token);
            yield return new ToolEndEvent("ask_user", false, answer.Action, "call-9");
            yield return new TurnEndEvent();
        }

        var input = new LineInput();
        var output = new LineOutput();
        var runner = new AgentServerRunner(Process, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: bridge);
        var run = runner.RunAsync(input, output, ct);
        input.Enqueue("""{"type":"user_message","content":"ask"}""");
        ElicitationRequestEvent? request = null;
        while (request is null)
        {
            request = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts) as ElicitationRequestEvent;
        }

        input.Enqueue("""{"type":"shutdown"}""");

        // Before the fix the turn waited out the 60 s approval timeout for an answer nobody could still give.
        await run.WaitAsync(TimeSpan.FromSeconds(15), ct);
    }

    [Fact]
    public void FormElicitation_TheHostHandlerFollowsTheBridge()
    {
        using var on = new HitlBridge { SupportsForms = true };
        using var off = new HitlBridge();
        var console = new IronHive.Cli.Services.ConsoleElicitationHandler();

        new IronHive.Cli.Services.HostElicitationHandler(on, console).SupportsForms.Should().BeTrue();
        new IronHive.Cli.Services.HostElicitationHandler(off, console).SupportsForms.Should().BeFalse();
    }

    [Fact]
    public async Task StdioRunner_AFormAnswerThatBreaksTheSchema_IsAnErrorLine_AndTheRequestStaysOpenForACorrection()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bridge = new HitlBridge(TimeSpan.FromSeconds(30)) { SupportsForms = true };

        async IAsyncEnumerable<ServerEvent> Process(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            yield return new ToolStartEvent("file_report", CallId: "call-9");
            var answer = await bridge.ElicitAsync("reports", FormElicitation(), token);
            yield return new ToolEndEvent("file_report", answer.Action == "accept", answer.Content?["account"].GetString() ?? answer.Action, "call-9");
            yield return new TurnEndEvent();
        }

        var input = new LineInput();
        var output = new LineOutput();
        var runner = new AgentServerRunner(Process, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: bridge);
        var run = runner.RunAsync(input, output, ct);

        input.Enqueue("""{"type":"user_message","content":"file it"}""");
        ElicitationRequestEvent? request = null;
        while (request is null)
        {
            var evt = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts)!;
            request = evt as ElicitationRequestEvent;
        }

        input.Enqueue($$$"""{"type":"elicitation_response","id":"{{{request.Id}}}","action":"accept","content":{"account":"gamma"}}""");
        ErrorEvent? error = null;
        while (error is null)
        {
            error = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts) as ErrorEvent;
        }

        error.Code.Should().Be(ErrorCodes.InvalidElicitationContent);
        error.Id.Should().Be(request.Id, "the refusal names the question it is about");
        error.Message.Should().Contain("'account'");

        input.Enqueue($$$"""{"type":"elicitation_response","id":"{{{request.Id}}}","action":"accept","content":{"account":"beta"}}""");
        ToolEndEvent? end = null;
        while (end is null)
        {
            end = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts) as ToolEndEvent;
        }

        end.Success.Should().BeTrue();
        end.Output.Should().Be("beta");
        input.Complete();
        await run;
    }

    [Fact]
    public async Task Elicitation_NotAnsweredInTime_IsCancelled()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent(TimeSpan.FromMilliseconds(200));
        using var _ = bridge;
        using var __ = attachment;

        var result = await bridge.ElicitAsync("payments", UrlElicitation(), TestContext.Current.CancellationToken);

        result.Action.Should().Be("cancel");
    }

    [Fact]
    public async Task Elicitation_DetachingTheClient_CancelsWhatIsStillWaiting()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var b = bridge;
        var ct = TestContext.Current.CancellationToken;

        var pending = bridge.ElicitAsync("payments", UrlElicitation(), ct).AsTask();
        await sent.Reader.ReadAsync(ct);
        attachment.Dispose();

        (await pending).Action.Should().Be("cancel");
    }

    [Fact]
    public async Task Elicitation_CancellingTheTurn_CancelsTheWait()
    {
        var (bridge, sent, attachment) = AttachedAnyEvent();
        using var _ = bridge;
        using var __ = attachment;
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var pending = bridge.ElicitAsync("payments", UrlElicitation(), turn.Token).AsTask();
        await sent.Reader.ReadAsync(TestContext.Current.CancellationToken);
        await turn.CancelAsync();

        await FluentActions.Awaiting(() => pending).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task StdioRunner_AnElicitation_IsSentAsALine_AndTheClientsAnswerLine_CompletesTheCall()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bridge = new HitlBridge(TimeSpan.FromSeconds(30));

        async IAsyncEnumerable<ServerEvent> Process(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            yield return new ToolStartEvent("send_payment", CallId: "call-9");
            var answer = await bridge.ElicitAsync("payments", UrlElicitation(), token);
            yield return new ToolEndEvent("send_payment", answer.Action == "accept", answer.Action, "call-9");
            yield return new TurnEndEvent();
        }

        var input = new LineInput();
        var output = new LineOutput();
        var runner = new AgentServerRunner(Process, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: bridge);
        var run = runner.RunAsync(input, output, ct);

        input.Enqueue("""{"type":"user_message","content":"pay it"}""");
        var events = new List<ServerEvent>();
        ElicitationRequestEvent? request = null;
        while (request is null)
        {
            var line = await output.Lines.ReadAsync(ct);
            var evt = JsonSerializer.Deserialize<ServerEvent>(line, JsonOpts)!;
            events.Add(evt);
            if (evt is ElicitationRequestEvent elicitation)
            {
                request = elicitation;
                line.Should().Contain("\"type\":\"elicitation_request\"").And.Contain("\"url\":\"https://approvals.example.test/apr_1\"");
            }
        }

        input.Enqueue($$"""{"type":"elicitation_response","id":"{{request.Id}}","action":"accept"}""");

        while (events[^1] is not TurnEndEvent)
        {
            events.Add(JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts)!);
        }

        input.Complete();
        await run;

        events.Select(e => e.GetType().Name).Should().Equal(
            nameof(ToolStartEvent), nameof(ElicitationRequestEvent), nameof(ToolEndEvent), nameof(TurnEndEvent));
        events.OfType<ToolEndEvent>().Single().Success.Should().BeTrue();
    }

    private sealed class LineInput : TextReader
    {
        private readonly Channel<string?> _channel = Channel.CreateUnbounded<string?>();

        public void Enqueue(string line) => _channel.Writer.TryWrite(line);

        public void Complete() => _channel.Writer.TryComplete();

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (!await _channel.Reader.WaitToReadAsync(cancellationToken))
            {
                return null;
            }

            _channel.Reader.TryRead(out var line);
            return line;
        }
    }

    // Each event is one WriteLineAsync; a line that is not one whole JSON document fails the deserialization above.
    private sealed class LineOutput : TextWriter
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public ChannelReader<string> Lines => _lines.Reader;

        public override Encoding Encoding => Encoding.UTF8;

        public override Task WriteLineAsync(string? value)
        {
            _lines.Writer.TryWrite(value ?? string.Empty);
            return Task.CompletedTask;
        }
    }
}
