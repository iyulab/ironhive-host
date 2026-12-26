using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AwesomeAssertions;
using IronHive.Agent.Invocation;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace IronHive.Host.Tests.Session;

/// <summary>
/// An approval wait need not hold the session: past <see cref="HitlBridge.DeferAfter"/> the turn goes on without the call,
/// the next message is answered, and the request's answer (or its expiry) opens a turn that runs the call once and tells the
/// model. A server that stops while a turn waits keeps the wait (suspended) when the session is recorded, and denies it at
/// once when it is not. Every model request the facts observe has a result for every call in its history.
/// </summary>
public sealed class DeferredApprovalTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ironhive-defer-{Guid.NewGuid():N}");
    private readonly List<string> _written = [];

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    /// <summary>
    /// «note: X» asks for write_note once; any other message gets text naming what it answered. A provider refuses a history
    /// with a call that has no result - this model records any such request.
    /// </summary>
    private sealed class Model : IChatClient
    {
        private int _calls;

        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

        public List<string> DanglingCalls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var history = messages.ToList();
            Requests.Add(history);
            var results = history.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Select(r => r.CallId).ToHashSet();
            DanglingCalls.AddRange(history.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).Select(c => c.CallId).Where(id => !results.Contains(id)));

            var lastUser = history.Last(m => m.Role == ChatRole.User).Text;
            var afterUser = history.Skip(history.FindLastIndex(m => m.Role == ChatRole.User) + 1).ToList();
            if (lastUser.StartsWith("note:", StringComparison.Ordinal) && !afterUser.Any(m => m.Contents.OfType<FunctionResultContent>().Any()))
            {
                var call = new FunctionCallContent($"call-{++_calls}", "write_note", new Dictionary<string, object?> { ["text"] = lastUser["note:".Length..].Trim() });
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])) { FinishReason = ChatFinishReason.ToolCalls });
            }

            var answer = lastUser.StartsWith("[Approval outcome]", StringComparison.Ordinal) ? "Noted the outcome."
                : afterUser.Any(m => m.Contents.OfType<FunctionResultContent>().Any()) ? "Asked for approval."
                : "Hello back.";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)) { FinishReason = ChatFinishReason.Stop });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class Process
    {
        public required IAgentLoop Loop { get; init; }
        public required SessionTurnRecorder? Recorder { get; init; }
        public required HitlBridge Bridge { get; init; }
        public required IReadOnlyList<AITool> Tools { get; init; }
        public required IronHive.Agent.Invocation.ToolInvocationPipeline Pipeline { get; init; }
        public required IReadOnlyList<ApprovalWaitEntry> Pending { get; init; }
        public required Model Model { get; init; }
    }

    private async Task<Process> StartAsync(TimeSpan? deferAfter, TimeSpan timeout, bool recorded, CancellationToken ct, AITool? writeNote = null)
    {
        var bridge = new HitlBridge(timeout, deferAfter: deferAfter);
        var policy = Substitute.For<IToolCallPolicy>();
        policy.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>())
            .Returns(RiskAssessment.Risky(RiskLevel.Medium, "writes a note", "Allow writing the note?"));
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(policy, bridge, loggerFactory: null);
        var model = new Model();
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), pipeline);
        var tools = new List<AITool> { writeNote ?? AIFunctionFactory.Create((string text) => { lock (_written) { _written.Add(text); } return "saved " + text; }, "write_note") };
        IAgentLoop loop = new AgentLoop(client, new AgentOptions { Tools = tools });

        SessionTurnRecorder? recorder = null;
        IReadOnlyList<ApprovalWaitEntry> pending = [];
        if (recorded)
        {
            var sessions = new SessionManager(_dir);
            var session = await sessions.OpenSessionAsync("worker-1", "/proj", "m", ct);
            var history = await sessions.RestoreContextAsync(session, ct);
            if (history.Count > 0)
            {
                await loop.InitializeHistoryAsync(history, ct);
            }

            recorder = new SessionTurnRecorder(sessions, session);
            bridge.WaitLog = recorder;
            pending = await sessions.GetPendingApprovalsAsync(session, ct);
        }

        return new Process { Loop = loop, Recorder = recorder, Bridge = bridge, Tools = tools, Pipeline = pipeline, Model = model, Pending = pending };
    }

    // The CLI's own wiring (RunCommand.RunServerModeAsync), over test I/O
    private static AgentServerRunner Runner(Process p)
    {
        async IAsyncEnumerable<ServerEvent> ProcessMessage(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            var turn = p.Loop.RunStreamingAsync(msg.Content, token);
            if (p.Recorder is not null)
            {
                turn = p.Recorder.RecordAsync(msg.Content, turn, token);
            }

            await foreach (var evt in turn.ToServerEvents(ct: token))
            {
                yield return evt;
            }
        }

        var runner = new AgentServerRunner(ProcessMessage, Substitute.For<ILogger<AgentServerRunner>>(), JsonOpts, hitlBridge: p.Bridge)
        {
            DeferredAnswerTurn = (answer, token) => DeferredApprovalTurn
                .RunAsync(p.Loop, answer, p.Bridge, p.Recorder, p.Tools, p.Pipeline, token)
                .ToServerEvents(ct: token),
        };

        foreach (var deferred in p.Pending.Where(w => w.Deferred))
        {
            p.Bridge.RestoreDeferred(deferred);
        }

        var inTurn = p.Pending.Where(w => !w.Deferred).ToList();
        if (inTurn.Count > 0)
        {
            runner.ResumeTurn = token => SuspendedTurnResumer
                .ResumeAsync(p.Loop, inTurn, p.Bridge, p.Recorder!, p.Tools, p.Pipeline, token)
                .ToServerEvents(ct: token);
        }

        return runner;
    }

    private static async Task<T> NextAsync<T>(LineOutput output, List<ServerEvent> seen, CancellationToken ct) where T : ServerEvent
    {
        while (true)
        {
            var evt = JsonSerializer.Deserialize<ServerEvent>(await output.Lines.ReadAsync(ct), JsonOpts)!;
            seen.Add(evt);
            if (evt is T match)
            {
                return match;
            }
        }
    }

    private static string Send(ServerRequest request) => JsonSerializer.Serialize(request, JsonOpts);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeferredWait_LetsTheNextMessageRun_AndItsAnswerRunsTheCallOnce_InALaterTurn(bool approve)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(5), recorded: true, ct);
        var input = new LineInput();
        var output = new LineOutput();
        var run = Runner(p).RunAsync(input, output, ct);
        var seen = new List<ServerEvent>();

        input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
        var asked = await NextAsync<HitlRequestEvent>(output, seen, ct);
        var waiting = await NextAsync<ToolEndEvent>(output, seen, ct);
        waiting.Refusal.Should().Be(ToolRefusalCodes.AwaitingApproval);
        waiting.CallId.Should().Be("call-1");
        (await NextAsync<TurnEndEvent>(output, seen, ct)).StopReason.Should().Be(StopReasons.Completed, "the turn ends without the call");
        _written.Should().BeEmpty("nothing runs before the answer");

        // The session is not held: the next message is answered while the request is open
        input.Enqueue("""{"type":"user_message","content":"hello"}""");
        await NextAsync<TurnEndEvent>(output, seen, ct);
        seen.OfType<TextDeltaEvent>().Select(t => t.Content).Should().Contain(d => d.Contains("Hello back.", StringComparison.Ordinal));

        input.Enqueue(Send(new HitlResponseRequest(approve, approve ? null : "not now", asked.Id)));
        var outcome = await NextAsync<ToolEndEvent>(output, seen, ct);
        outcome.CallId.Should().Be("call-1", "the outcome is a second tool_end for the same call");
        outcome.Success.Should().Be(approve);
        await NextAsync<TurnEndEvent>(output, seen, ct);
        input.Complete();
        await run;

        _written.Should().Equal(approve ? ["buy milk"] : []);
        seen.OfType<HitlRequestEvent>().Should().ContainSingle("the gate heard the answer without asking again");
        var note = p.Model.Requests[^1].Last(m => m.Role == ChatRole.User).Text;
        note.Should().StartWith("[Approval outcome]").And.Contain("call-1").And.Contain(approve ? "saved buy milk" : "not now");
        p.Model.DanglingCalls.Should().BeEmpty("every model request had a result for every call");

        // The stored form says what the live stream said (read_session)
        var page = await new StoredSessionReader(new SessionManager(_dir), "/proj").ReadAsync(new ReadSessionRequest(p.Recorder!.Session.Id), ct);
        var entries = JsonSerializer.SerializeToElement(page, JsonOpts).GetProperty("entries").EnumerateArray().Select(e => e.ToString()).ToList();
        entries.Should().ContainSingle(e => e.Contains("awaiting_approval", StringComparison.Ordinal))
            .Which.Should().Contain("tool_result");
        entries.Should().ContainSingle(e => e.Contains("call_outcome", StringComparison.Ordinal))
            .Which.Should().Contain(approve ? "\"finished\"" : "\"not_run\"").And.Contain("write_note");

        var restarted = await StartAsync(TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(5), recorded: true, ct);
        restarted.Pending.Should().BeEmpty("the answer settled the request");
    }

    private static readonly Dictionary<ToolCallRefusalKind, string> RefusalOutcomes = new()
    {
        [ToolCallRefusalKind.Denied] = "not_run",
        [ToolCallRefusalKind.ApprovalUnavailable] = "not_run",
        [ToolCallRefusalKind.Rejected] = "not_run",
        [ToolCallRefusalKind.InvalidArguments] = "not_run",
        [ToolCallRefusalKind.RepeatedCall] = "not_run",
        [ToolCallRefusalKind.UnknownTool] = "not_run",
        [ToolCallRefusalKind.AwaitingApproval] = "not_run",
        [ToolCallRefusalKind.ResultWithheld] = "finished",
        [ToolCallRefusalKind.RepeatedResult] = "finished",
        [ToolCallRefusalKind.RepeatedError] = "failed",
        [ToolCallRefusalKind.TimedOut] = "unconfirmed",
    };

    // A kind the agent adds later fails here until someone says whether such a call ran
    [Fact]
    public void EveryRefusalKind_SaysWhetherTheCallRan()
    {
        RefusalOutcomes.Keys.Should().BeEquivalentTo(Enum.GetValues<ToolCallRefusalKind>());
        foreach (var (kind, outcome) in RefusalOutcomes)
        {
            CallOutcomes.Of(kind).Should().Be(outcome, kind.ToString());
        }
    }

    [Theory]
    [InlineData(ToolCallRefusalKind.ResultWithheld, "ran; its result was withheld")]
    [InlineData(ToolCallRefusalKind.TimedOut, "it is not confirmed what it did")]
    [InlineData(ToolCallRefusalKind.Denied, "It did not run.")]
    [InlineData(ToolCallRefusalKind.RepeatedError, "ran, and failed")]
    public void TheNoteAboutARefusedApprovedCall_SaysWhetherItRan(ToolCallRefusalKind kind, string says)
    {
        var wait = new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = "r",
            ToolUseId = "c",
            Tool = "write_note",
            Arguments = JsonSerializer.SerializeToElement(new { text = "x" }),
        };

        var note = DeferredApprovalTurn.Note(wait, expired: false, CallOutcomes.Of(kind), kind, "out");

        note.Should().Contain(says);
        if (CallOutcomes.Of(kind) != "not_run")
        {
            note.Should().NotContain("did not run");
        }
    }

    [Fact]
    public async Task AnApprovedCallWhoseToolIsGone_ReadsAsUnknownTool_AndAsNotRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        var wait = new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = "approval-1",
            ToolUseId = "call-g",
            Tool = "removed_tool",
            Arguments = JsonSerializer.SerializeToElement(new { text = "x" }),
        };

        var events = new List<ServerEvent>();
        await foreach (var evt in DeferredApprovalTurn
            .RunAsync(p.Loop, new DeferredApproval(wait, new HitlResponseRequest(true, Id: "approval-1"), Expired: false),
                p.Bridge, p.Recorder, p.Tools, p.Pipeline, ct)
            .ToServerEvents(ct: ct))
        {
            events.Add(evt);
        }

        events.OfType<ToolEndEvent>().Should().ContainSingle().Which.Refusal.Should().Be(ToolRefusalCodes.UnknownTool);
        var stored = await new SessionManager(_dir).ReadTranscriptAsync(p.Recorder!.Session, ct);
        stored.OfType<UserMessageEntry>().Should().ContainSingle(e => e.Outcome != null).Which.Outcome!.Status.Should().Be("not_run");
    }

    private static ApprovalWaitEntry Wait(string tool = "write_note") => new()
    {
        Timestamp = DateTimeOffset.UtcNow,
        RequestId = "approval-1",
        ToolUseId = "call-w",
        Tool = tool,
        Arguments = JsonSerializer.SerializeToElement(new { text = "x" }),
    };

    private static DeferredApproval Approved(ApprovalWaitEntry wait) =>
        new(wait, new HitlResponseRequest(true, Id: wait.RequestId), Expired: false);

    private async Task<UserMessageEntry?> StoredOutcomeAsync(Process p, CancellationToken ct) =>
        (await new SessionManager(_dir).ReadTranscriptAsync(p.Recorder!.Session, ct))
            .OfType<UserMessageEntry>().SingleOrDefault(e => e.Outcome != null);

    // The wait is closed on record before the approved call runs: whatever then happens to the turn, the record and the model
    // must not keep reading "awaiting approval" for a call that may have run
    [Fact]
    public async Task ACancellationDuringAnApprovedCall_IsRecordedAsUnconfirmed_AndTheModelIsTold()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        using var turn = new CancellationTokenSource();
        var tools = new List<AITool>
        {
            AIFunctionFactory.Create(async (string text) => { await turn.CancelAsync(); turn.Token.ThrowIfCancellationRequested(); return text; }, "write_note"),
        };

        var chunks = new List<AgentResponseChunk>();
        var run = async () =>
        {
            await foreach (var chunk in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, p.Recorder, tools, p.Pipeline, turn.Token))
            {
                chunks.Add(chunk);
            }
        };

        await run.Should().ThrowAsync<OperationCanceledException>("the runner reads that as stop_reason cancelled");

        var result = chunks.Should().ContainSingle().Subject.ToolResult!;
        result.Success.Should().BeFalse();
        result.Result.Should().Contain("not confirmed");
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be("unconfirmed");
        (await p.Loop.GetHistoryAsync(ct))[^1].Text.Should().StartWith("[Approval outcome]").And.Contain("not confirmed");
    }

    [Fact]
    public async Task ACallerThatStopsAtTheApprovedCallsResult_StillLeavesTheOutcomeOnRecordAndInTheHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);

        await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, p.Recorder, p.Tools, p.Pipeline, ct))
        {
            break;
        }

        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be("finished");
        (await p.Loop.GetHistoryAsync(ct)).Should().ContainSingle(m => m.Role == ChatRole.User && m.Text.StartsWith("[Approval outcome]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnApprovalWhoseTurnStartsCancelled_IsNotUsedUp_AndTheCallDoesNotRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        await new SessionManager(_dir).SaveApprovalWaitAsync(p.Recorder!.Session, Wait(), ct);
        var answers = new List<DeferredApproval>();
        var published = new List<ServerEvent>();
        using var attached = p.Bridge.Attach((evt, _) => { published.Add(evt); return Task.CompletedTask; }, answers.Add);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, p.Recorder, p.Tools, p.Pipeline, cancelled.Token))
            {
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        _written.Should().BeEmpty();
        var sessions = new SessionManager(_dir);
        (await sessions.GetPendingApprovalsAsync(p.Recorder.Session, ct)).Should().ContainSingle("the wait is still open on record");
        published.OfType<HitlRequestEvent>().Should().ContainSingle(e => e.Id == "approval-1", "the client that answered is asked again");
        p.Bridge.Resolve(new HitlResponseRequest(true, Id: "approval-1")).Should().BeTrue("and the client can answer it again in this process");
        answers.Should().ContainSingle();
    }

    // Nothing runs for an expiry or a rejection, so a cancelled turn still closes it and says so
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExpiryOrRejectionInATurnThatStartsCancelled_IsStillKept_AsNotRun(bool expired)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var answer = new DeferredApproval(Wait(), new HitlResponseRequest(false, "no", "approval-1"), expired);

        var run = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, answer, p.Bridge, p.Recorder, p.Tools, p.Pipeline, cancelled.Token))
            {
            }
        };

        await run.Should().ThrowAsync<OperationCanceledException>();
        _written.Should().BeEmpty();
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be("not_run");
    }

    // The rules can change between the question and its answer (a restart with new rules, an "always allow" given elsewhere):
    // a "no" - or no answer at all - still must not run the call
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARejectedOrExpiredApproval_DoesNotRunTheCall_EvenWhenTheRulesNowAllowIt(bool expired)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: false, ct);
        var allows = Substitute.For<IToolCallPolicy>();
        allows.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>())
            .Returns(new RiskAssessment { Verdict = IronHive.Agent.Permissions.PermissionAction.Allow });
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(allows, p.Bridge, loggerFactory: null);
        var wait = new ApprovalWaitEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            RequestId = "approval-1",
            ToolUseId = "call-r",
            Tool = "write_note",
            Arguments = JsonSerializer.SerializeToElement(new { text = "x" }),
        };

        var chunks = new List<AgentResponseChunk>();
        await foreach (var chunk in DeferredApprovalTurn.RunAsync(
            p.Loop, new DeferredApproval(wait, new HitlResponseRequest(false, "not now", "approval-1"), expired),
            p.Bridge, null, p.Tools, pipeline, ct))
        {
            chunks.Add(chunk);
        }

        _written.Should().BeEmpty("the person did not approve it");
        var result = chunks.First(c => c.ToolResult is not null).ToolResult!;
        result.RefusalKind.Should().Be(IronHive.Agent.Mode.ToolCallRefusalKind.Rejected);
        result.Success.Should().BeFalse();
    }

    [Theory]
    [InlineData("mcp_error", "failed")]
    [InlineData("threw", "failed")]
    [InlineData("time_limit", "unconfirmed")]
    [InlineData("connection_lost", "unconfirmed")]
    public async Task AnApprovedCallThatDoesNotSucceed_IsNotStoredAsFinished(string how, string outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        var tools = new List<AITool>
        {
            AIFunctionFactory.Create((string text) => how switch
            {
                "mcp_error" => (object)new { isError = true, content = new[] { new { type = "text", text = "no such note" } } },
                "threw" => throw new InvalidOperationException("no such note"),
                "time_limit" => throw new TimeoutException("the command ran longer than 30 s"),
                _ => throw new HttpRequestException("the connection was reset"),
            }, "write_note"),
        };

        var chunks = new List<AgentResponseChunk>();
        await foreach (var chunk in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, p.Recorder, tools, p.Pipeline, ct))
        {
            chunks.Add(chunk);
        }

        chunks.First(c => c.ToolResult is not null).ToolResult!.Success.Should().BeFalse();
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be(outcome);
    }

    [Theory]
    [InlineData("no such note", false, "failed")]
    [InlineData("saved", true, "finished")]
    public async Task AnApprovedCall_IsJudgedByTheHostsOwnFailureRule(string returned, bool success, string outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(policy: null, options: new ToolInvocationOptions
        {
            FailureOf = r => r?.ToString() is { } text && text.StartsWith("no such", StringComparison.Ordinal) ? text : null,
        });
        var tools = new List<AITool> { AIFunctionFactory.Create((string text) => returned, "write_note") };

        var chunks = new List<AgentResponseChunk>();
        await foreach (var chunk in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, p.Recorder, tools, pipeline, ct))
        {
            chunks.Add(chunk);
        }

        chunks.First(c => c.ToolResult is not null).ToolResult!.Success.Should().Be(success);
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be(outcome);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AnApprovedCallWhoseArgumentsDoNotBind_IsNotRun(bool piped, bool missing)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: true, ct);
        var ran = false;
        var tools = new List<AITool> { AIFunctionFactory.Create((int count) => { ran = true; return count; }, "write_note") };
        var wait = Wait() with { Arguments = missing ? JsonSerializer.SerializeToElement(new { }) : JsonSerializer.SerializeToElement(new { count = "ten" }) };

        var chunks = new List<AgentResponseChunk>();
        await foreach (var chunk in DeferredApprovalTurn.RunAsync(p.Loop, Approved(wait), p.Bridge, p.Recorder, tools, piped ? p.Pipeline : null, ct))
        {
            chunks.Add(chunk);
        }

        ran.Should().BeFalse();
        var result = chunks.First(c => c.ToolResult is not null).ToolResult!;
        result.Success.Should().BeFalse();
        result.RefusalKind.Should().Be(ToolCallRefusalKind.InvalidArguments);
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be("not_run");
    }

    [Fact]
    public async Task AnApprovalWhoseCloseCannotBeWritten_DoesNotRun_AndWaitsAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: false, ct);
        var log = Substitute.For<IApprovalWaitLog>();
        log.SettledAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException(new IOException("disk full")));
        p.Bridge.WaitLog = log;
        var answers = new List<DeferredApproval>();
        using var attached = p.Bridge.Attach((_, _) => Task.CompletedTask, answers.Add);

        var run = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, null, p.Tools, p.Pipeline, ct))
            {
            }
        };

        await run.Should().ThrowAsync<IOException>();
        _written.Should().BeEmpty();
        p.Bridge.Resolve(new HitlResponseRequest(true, Id: "approval-1")).Should().BeTrue();
    }

    [Fact]
    public async Task ACancelThatLandsAfterTheModelsTurn_DoesNotEndTheTurnASecondTime()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: false, ct);
        var loop = Substitute.For<IAgentLoop>();
        loop.RunStreamingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => OneText("Noted."));
        using var turn = new CancellationTokenSource();
        var texts = new List<string>();

        await foreach (var chunk in DeferredApprovalTurn.RunAsync(loop, Approved(Wait()), p.Bridge, null, p.Tools, p.Pipeline, turn.Token))
        {
            if (chunk.TextDelta is { } text)
            {
                texts.Add(text);
                await turn.CancelAsync();
            }
        }

        texts.Should().Equal("Noted.");
        _written.Should().ContainSingle("the approved call had run");

        static async IAsyncEnumerable<AgentResponseChunk> OneText(string text)
        {
            await Task.Yield();
            yield return new AgentResponseChunk { TextDelta = text };
        }
    }

    [Fact]
    public async Task ACancelWhileTheApprovedCallRuns_EndsTheServerTurnAsCancelled_AfterTheCallsResult()
    {
        var ct = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tool = AIFunctionFactory.Create(
            async (string text, CancellationToken token) =>
            {
                started.TrySetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                return text;
            },
            "write_note");
        var p = await StartAsync(TimeSpan.FromMilliseconds(50), TimeSpan.FromMinutes(5), recorded: true, ct, tool);
        var input = new LineInput();
        var output = new LineOutput();
        var seen = new List<ServerEvent>();
        var running = Runner(p).RunAsync(input, output, ct);

        input.Enqueue(Send(new UserMessageRequest("note: x")));
        var request = await NextAsync<HitlRequestEvent>(output, seen, ct);
        await NextAsync<TurnEndEvent>(output, seen, ct);
        input.Enqueue(Send(new HitlResponseRequest(true, Id: request.Id)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        seen.Clear();
        input.Enqueue(Send(new CancelRequest()));
        var end = await NextAsync<TurnEndEvent>(output, seen, ct);

        end.StopReason.Should().Be(StopReasons.Cancelled);
        seen.OfType<ToolEndEvent>().Should().ContainSingle("the client learns what became of the call");
        (await StoredOutcomeAsync(p, ct))!.Outcome!.Status.Should().Be("unconfirmed");

        input.Complete();
        await running;
    }

    // The request is sent again without waiting for the send: if that send fails, the wait must still run out
    [Fact]
    public async Task AReopenedWaitWhoseResendFails_StillExpires()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), recorded: false, ct);
        var expired = new TaskCompletionSource<DeferredApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var attached = p.Bridge.Attach((_, _) => Task.FromException(new IOException("client gone")), answer => expired.TrySetResult(answer));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(Wait()), p.Bridge, null, p.Tools, p.Pipeline, cancelled.Token))
            {
            }
        };
        await act.Should().ThrowAsync<OperationCanceledException>();

        (await expired.Task.WaitAsync(TimeSpan.FromSeconds(10), ct)).Expired.Should().BeTrue();
        _written.Should().BeEmpty();
    }

    // The person answered in time; the turn that was to use the answer started after the time had run out
    [Fact]
    public async Task AnAnsweredWaitReopenedAfterItsTimeRanOut_IsAskedAgain_NotExpired()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: false, ct);
        var log = Substitute.For<IApprovalWaitLog>();
        log.SettledAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException(new IOException("disk full")));
        p.Bridge.WaitLog = log;
        var answers = new List<DeferredApproval>();
        var published = new List<ServerEvent>();
        using var attached = p.Bridge.Attach((evt, _) => { published.Add(evt); return Task.CompletedTask; }, answers.Add);
        var late = Wait() with { Timestamp = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10) };

        var run = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(late), p.Bridge, null, p.Tools, p.Pipeline, ct))
            {
            }
        };

        await run.Should().ThrowAsync<IOException>();
        answers.Should().BeEmpty("an answered request does not turn into «no answer came»");
        published.OfType<HitlRequestEvent>().Should().ContainSingle(e => e.Id == "approval-1");
        p.Bridge.Resolve(new HitlResponseRequest(true, Id: "approval-1")).Should().BeTrue();
        answers.Should().ContainSingle().Which.Expired.Should().BeFalse();
    }

    // Same, with a moment of the first window left: that moment is no time to answer the second request
    [Fact]
    public async Task AnAnsweredWaitReopenedJustBeforeItsTimeRunsOut_GetsAWholeWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), recorded: false, ct);
        var expired = new TaskCompletionSource<DeferredApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var attached = p.Bridge.Attach((_, _) => Task.CompletedTask, answer => expired.TrySetResult(answer));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var nearlyOut = Wait() with { Timestamp = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5) + TimeSpan.FromMilliseconds(500) };

        var run = async () =>
        {
            await foreach (var _ in DeferredApprovalTurn.RunAsync(p.Loop, Approved(nearlyOut), p.Bridge, null, p.Tools, p.Pipeline, cancelled.Token))
            {
            }
        };
        await run.Should().ThrowAsync<OperationCanceledException>();

        await Task.WhenAny(expired.Task, Task.Delay(TimeSpan.FromSeconds(1.5), ct));
        expired.Task.IsCompleted.Should().BeFalse("an answered request does not turn into «no answer came»");
        p.Bridge.Resolve(new HitlResponseRequest(true, Id: "approval-1")).Should().BeTrue();
    }

    [Fact]
    public async Task ADeferredWait_Expires_FromItsFirstSend_AsOneRejectionTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1), recorded: false, ct);
        var input = new LineInput();
        var output = new LineOutput();
        var run = Runner(p).RunAsync(input, output, ct);
        var seen = new List<ServerEvent>();

        input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
        await NextAsync<TurnEndEvent>(output, seen, ct);
        var outcome = await NextAsync<ToolEndEvent>(output, seen, ct);
        outcome.Success.Should().BeFalse();
        outcome.Output.Should().Contain("no answer to the approval request within 1s");
        await NextAsync<TurnEndEvent>(output, seen, ct);

        // A late answer finds nothing to settle and opens no turn
        input.Enqueue(Send(new HitlResponseRequest(true, null, seen.OfType<HitlRequestEvent>().Single().Id)));
        input.Complete();
        await run;

        _written.Should().BeEmpty();
        seen.OfType<ToolEndEvent>().Count(e => e.CallId == "call-1").Should().Be(2, "one awaiting, one outcome - the expiry is told once");
        p.Model.Requests[^1].Last(m => m.Role == ChatRole.User).Text.Should().Contain("No answer came in time");
        p.Model.DanglingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ADeferredWait_OutlivesTheProcess_IsSentAgain_AndHoldsNoTurnAfterTheRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        string requestId;
        {
            var first = await StartAsync(TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(5), recorded: true, ct);
            var input = new LineInput();
            var output = new LineOutput();
            var run = Runner(first).RunAsync(input, output, ct);
            input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
            requestId = (await NextAsync<HitlRequestEvent>(output, [], ct)).Id;
            await NextAsync<TurnEndEvent>(output, [], ct);
            input.Complete();
            await run;
        }

        var second = await StartAsync(TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(5), recorded: true, ct);
        second.Pending.Should().ContainSingle().Which.Deferred.Should().BeTrue("the call already has its awaiting result");
        {
            var input = new LineInput();
            var output = new LineOutput();
            var run = Runner(second).RunAsync(input, output, ct);
            var seen = new List<ServerEvent>();

            (await NextAsync<HitlRequestEvent>(output, seen, ct)).Id.Should().Be(requestId, "sent again with its id");
            input.Enqueue("""{"type":"user_message","content":"hello"}""");
            await NextAsync<TurnEndEvent>(output, seen, ct);
            input.Enqueue(Send(new HitlResponseRequest(true, null, requestId)));
            (await NextAsync<ToolEndEvent>(output, seen, ct)).Success.Should().BeTrue();
            await NextAsync<TurnEndEvent>(output, seen, ct);
            input.Complete();
            await run;
        }

        _written.Should().Equal("buy milk");
        second.Model.DanglingCalls.Should().BeEmpty("the restored history carries the awaiting result");

        var third = await StartAsync(TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(5), recorded: true, ct);
        third.Pending.Should().BeEmpty("the answered request is closed on record, so it is never offered - and run - again");
    }

    [Fact]
    public async Task AServerStoppedWhileATurnWaits_SuspendsIt_DropsTheMessagesBehindIt_AndTheNextProcessFinishesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        {
            var first = await StartAsync(deferAfter: null, TimeSpan.FromMinutes(5), recorded: true, ct);
            var input = new LineInput();
            var output = new LineOutput();
            var run = Runner(first).RunAsync(input, output, ct);
            var seen = new List<ServerEvent>();
            input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
            await NextAsync<HitlRequestEvent>(output, seen, ct);
            input.Enqueue("""{"type":"user_message","id":"m2","content":"hello"}""");
            input.Complete(); // EOF = graceful shutdown

            (await NextAsync<TurnEndEvent>(output, seen, ct)).StopReason.Should().Be(StopReasons.Suspended);
            var dropped = await NextAsync<ErrorEvent>(output, seen, ct);
            dropped.Code.Should().Be(ErrorCodes.NotProcessed, "the queued message did not run");
            dropped.Id.Should().Be("m2", "the client learns which message to send again");
            seen.OfType<TurnStartedEvent>().Should().BeEmpty();
            await run.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        var second = await StartAsync(deferAfter: null, TimeSpan.FromMinutes(5), recorded: true, ct);
        second.Pending.Should().ContainSingle().Which.Deferred.Should().BeFalse("the turn was suspended inside the wait");
        {
            var input = new LineInput();
            var output = new LineOutput();
            var run = Runner(second).RunAsync(input, output, ct);
            var asked = await NextAsync<HitlRequestEvent>(output, [], ct);
            input.Enqueue(Send(new HitlResponseRequest(true, null, asked.Id)));
            await NextAsync<TurnEndEvent>(output, [], ct);
            input.Complete();
            await run;
        }

        _written.Should().Equal("buy milk");
        second.Model.DanglingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task AServerStoppedWhileATurnWaits_WithoutASession_DeniesTheWaitAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(deferAfter: null, TimeSpan.FromMinutes(5), recorded: false, ct);
        var input = new LineInput();
        var output = new LineOutput();
        var run = Runner(p).RunAsync(input, output, ct);
        var seen = new List<ServerEvent>();
        input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
        await NextAsync<HitlRequestEvent>(output, seen, ct);
        input.Complete();

        await run.WaitAsync(TimeSpan.FromSeconds(10), ct); // not the five-minute approval timeout
        (await NextAsync<ToolEndEvent>(output, seen, ct)).Output.Should().Contain("server stopped");
        _written.Should().BeEmpty();
    }

    [Fact]
    public async Task AWaitThatBeginsAfterTheInputEnded_IsDeniedAtOnce_WithoutASession()
    {
        var ct = TestContext.Current.CancellationToken;
        var p = await StartAsync(deferAfter: null, TimeSpan.FromMinutes(5), recorded: false, ct);
        var input = new LineInput();
        var output = new LineOutput();
        input.Enqueue("""{"type":"user_message","content":"note: buy milk"}""");
        input.Complete(); // the end of the input is read before the turn asks

        await Runner(p).RunAsync(input, output, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        _written.Should().BeEmpty();
        var seen = new List<ServerEvent>();
        (await NextAsync<ToolEndEvent>(output, seen, ct)).Output.Should().Contain("server stopped");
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
