using System.Runtime.CompilerServices;
using AwesomeAssertions;
using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Host.Config;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using NSubstitute;
using CliServices = IronHive.Cli.Infrastructure.ServiceCollectionExtensions;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// The tool invocation pipeline the CLI and <c>run --server</c> put behind every provider client: loop guards, then
/// the permission gate, then the resilient-arguments step directly around the tool.
/// </summary>
public class CliToolInvocationPipelineTests
{
    private const string MarshallerMissingPathMessage =
        "The arguments dictionary is missing a value for the required parameter 'path'.";

    private const string MarshallerParamName = "arguments";

    [Fact]
    public void Pipeline_RunsTheLoopGuardsBeforeTheGate_AndTheResilientStepLast()
    {
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(
            Substitute.For<IToolCallPolicy>(), approvalService: null, loggerFactory: null);

        pipeline.InvocationMiddleware.Select(m => m.GetType()).Should().Equal(
            typeof(RepeatedErrorGuardMiddleware),
            typeof(InvalidArgumentsMiddleware),
            typeof(RepeatedCallGuardMiddleware),
            typeof(RepeatedResultGuardMiddleware),
            typeof(ApprovalGateMiddleware),
            typeof(ResilientArgumentsMiddleware));
    }

    [Fact]
    public async Task ToolCallTimeoutSeconds_StopsASlowTool_AndTheModelReadsWhichToolRanOutOfTime()
    {
        var walk = AIFunctionFactory.Create(
            async (string path, CancellationToken ct) => { await Task.Delay(Timeout.Infinite, ct); return "never"; }, "search_files");
        var options = new ToolInvocationOptions();
        CliServices.ApplyToolBehavior(options, new ChatBehaviorConfig { ToolCallTimeoutSeconds = 1 });
        var inner = new ScriptedChatClient(new FunctionCallContent("c1", "search_files", new Dictionary<string, object?> { ["path"] = "C:/" }));
        var client = HostChatPipeline.Decorate(
            inner,
            new ChatBehaviorConfig(),
            HostChatPipeline.CreateToolInvocationPipeline(FilterWith(PermissionAction.Allow), approvalService: null, loggerFactory: null, options: options));

        await client.GetResponseAsync("find it", new ChatOptions { Tools = [walk] }, TestContext.Current.CancellationToken);

        var refusal = inner.ToolResults.Should().ContainSingle().Which.Result.Should().BeOfType<ToolCallRefusal>().Subject;
        refusal.Kind.Should().Be(ToolCallRefusalKind.TimedOut);
        refusal.Message.Should().Contain("'search_files'").And.Contain("1 s");
    }

    [Fact]
    public void ApplyToolBehavior_SetsTheLevelAStuckModelReasonsAt()
    {
        var options = new ToolInvocationOptions { ReasoningWhenRepeating = ReasoningEffort.High };

        CliServices.ApplyToolBehavior(options, new ChatBehaviorConfig { ReasoningWhenRepeating = "medium" });
        options.ReasoningWhenRepeating.Should().Be(ReasoningEffort.Medium);

        CliServices.ApplyToolBehavior(options, new ChatBehaviorConfig());
        options.ReasoningWhenRepeating.Should().BeNull();

        var act = () => CliServices.ApplyToolBehavior(options, new ChatBehaviorConfig { ReasoningWhenRepeating = "max" });
        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("chatBehavior.reasoningWhenRepeating");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(30, 30)]
    public void ApplyToolBehavior_SetsTheLimitFromConfig(int? seconds, int? expected)
    {
        var options = new ToolInvocationOptions { MaxInvocationDuration = TimeSpan.FromMinutes(9) };

        CliServices.ApplyToolBehavior(options, new ChatBehaviorConfig { ToolCallTimeoutSeconds = seconds });

        options.MaxInvocationDuration.Should().Be(expected is { } s ? TimeSpan.FromSeconds(s) : null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ApplyToolBehavior_RefusesANonPositiveValue_InsteadOfIgnoringIt(int seconds)
    {
        var act = () => CliServices.ApplyToolBehavior(new ToolInvocationOptions(), new ChatBehaviorConfig { ToolCallTimeoutSeconds = seconds });

        act.Should().Throw<InvalidOperationException>().WithMessage("*toolCallTimeoutSeconds*");
    }

    [Fact]
    public async Task DecoratedClient_ADeniedCall_NeverReachesTheTool_AndTheModelReadsTheDenial()
    {
        var ran = false;
        var tool = AIFunctionFactory.Create((string path) => { ran = true; return "ok"; }, "write_file");
        var filter = FilterWith(PermissionAction.Deny);
        var inner = new ScriptedChatClient(new FunctionCallContent("c1", "write_file", new Dictionary<string, object?> { ["path"] = "a.txt" }));
        var client = Decorate(inner, filter);

        await client.GetResponseAsync("go", new ChatOptions { Tools = [tool] }, TestContext.Current.CancellationToken);

        ran.Should().BeFalse();
        var result = inner.ToolResults.Should().ContainSingle().Subject;
        result.Result!.ToString().Should().Contain("Permission denied");
        result.Result.ToString().Should().NotContain("rejected the call",
            "a call the gate refused never reaches the resilient step");
    }

    [Fact]
    public async Task DecoratedClient_AnAllowedCallWhoseArgumentsDoNotBind_PassesTheGate_AndReturnsTheDirective()
    {
        var filter = FilterWith(PermissionAction.Allow);
        var inner = new ScriptedChatClient(new FunctionCallContent("c1", "read_file", new Dictionary<string, object?>()));
        var client = Decorate(inner, filter);

        await client.GetResponseAsync("go", new ChatOptions { Tools = [new MissingPathFunction()] }, TestContext.Current.CancellationToken);

        filter.Received(1).Evaluate("read_file", Arg.Any<IDictionary<string, object?>?>());
        var result = inner.ToolResults.Should().ContainSingle().Subject;
        result.Exception.Should().BeNull("the marshaller error is answered with a refusal the model can act on, not thrown");
        var refusal = result.Result.Should().BeOfType<ToolCallRefusal>().Subject;
        refusal.Kind.Should().Be(ToolCallRefusalKind.InvalidArguments);
        refusal.Message.Should().Contain("required parameter 'path'");
    }

    [Fact]
    public async Task DecoratedClient_AnUnparseableCall_IsRefusedBeforeTheGateAsks()
    {
        var filter = FilterWith(PermissionAction.Ask);
        var approval = Substitute.For<IHumanApprovalService>();
        var call = new FunctionCallContent("c1", "read_file", new Dictionary<string, object?>())
        {
            Exception = new System.Text.Json.JsonException("Unexpected end of data."),
        };
        var inner = new ScriptedChatClient(call);
        var client = HostChatPipeline.Decorate(
            inner, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(filter, approval, loggerFactory: null));

        await client.GetResponseAsync("go", new ChatOptions { Tools = [new MissingPathFunction()] }, TestContext.Current.CancellationToken);

        await approval.DidNotReceiveWithAnyArgs().RequestApprovalAsync(default!, TestContext.Current.CancellationToken);
        var result = inner.ToolResults.Should().ContainSingle().Subject;
        result.Result.Should().BeOfType<ToolCallRefusal>().Which.Kind.Should().Be(ToolCallRefusalKind.InvalidArguments);
    }

    [Fact]
    public async Task DecoratedClient_AModelRetryingTheSameEmptyArguments_GetsTwoDirectives_AndTheThirdTimeEndsTheRequest()
    {
        var tool = new MissingPathFunction();
        var inner = new ScriptedChatClient(new FunctionCallContent("c", "read_file", new Dictionary<string, object?>()), times: 5);
        var client = Decorate(inner, FilterWith(PermissionAction.Allow));

        var response = await client.GetResponseAsync("go", new ChatOptions { Tools = [tool] }, TestContext.Current.CancellationToken);

        tool.Invocations.Should().Be(3);
        inner.ToolResults.Should().HaveCount(2, "the third identical failure ends the request instead of asking the model again");
        inner.ToolResults.Should().AllSatisfy(r => r.Result.Should().BeOfType<ToolCallRefusal>()
            .Which.Message.Should().Contain("required parameter 'path'"));
        response.Messages[^1].Contents.OfType<FunctionResultContent>().Single().Result
            .Should().BeOfType<ToolCallRefusal>().Which.Kind.Should().Be(ToolCallRefusalKind.RepeatedError);
    }

    private const string TextWrittenCall =
        "Saving it.\n<tool_call>\n<function=write_file>\n<parameter=path>\na.txt\n</parameter>\n</function>\n</tool_call>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecoratedClient_ACallTheModelWroteAsText_RunsThroughTheGate_LikeAStructuredCall(bool streaming)
    {
        // A local model's server sometimes leaves the call in the reply text; the turn used to end there as completed.
        string? written = null;
        var tool = AIFunctionFactory.Create((string path) => { written = path; return "ok"; }, "write_file");
        var filter = FilterWith(PermissionAction.Allow);
        var inner = new TextThenDoneChatClient(TextWrittenCall);
        var client = Decorate(inner, filter);
        var options = new ChatOptions { Tools = [tool] };

        if (streaming)
        {
            await foreach (var _ in client.GetStreamingResponseAsync("save", options, TestContext.Current.CancellationToken))
            {
            }
        }
        else
        {
            await client.GetResponseAsync("save", options, TestContext.Current.CancellationToken);
        }

        written.Should().Be("a.txt");
        filter.Received(1).Evaluate("write_file", Arg.Any<IDictionary<string, object?>?>());
        inner.Requests.Should().Be(2, "the model is asked again with the tool's result, as after any call");
    }

    [Fact]
    public async Task DecoratedClient_ACallWrittenAsText_IsRefusedByTheGate_LikeAStructuredCall()
    {
        var ran = false;
        var tool = AIFunctionFactory.Create((string path) => { ran = true; return "ok"; }, "write_file");
        var client = Decorate(new TextThenDoneChatClient(TextWrittenCall), FilterWith(PermissionAction.Deny));

        await client.GetResponseAsync("save", new ChatOptions { Tools = [tool] }, TestContext.Current.CancellationToken);

        ran.Should().BeFalse("recovering the call does not bypass the permission rules");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecoratedClient_UnderToolModeNone_ACallWrittenAsText_IsNotRun_AndOnlyTheProseIsTheAnswer(bool streaming)
    {
        // A turn sent with toolMode "none" (a last «answer now» round): the model writes a call anyway.
        var ran = false;
        var tool = AIFunctionFactory.Create((string path) => { ran = true; return "ok"; }, "write_file");
        var inner = new TextThenDoneChatClient(TextWrittenCall);
        var client = Decorate(inner, FilterWith(PermissionAction.Allow));
        var options = new ChatOptions { Tools = [tool], ToolMode = ChatToolMode.None };

        ChatResponse response;
        if (streaming)
        {
            var updates = new List<ChatResponseUpdate>();
            await foreach (var update in client.GetStreamingResponseAsync("answer now", options, TestContext.Current.CancellationToken))
            {
                updates.Add(update);
            }

            response = updates.ToChatResponse();
        }
        else
        {
            response = await client.GetResponseAsync("answer now", options, TestContext.Current.CancellationToken);
        }

        ran.Should().BeFalse("the turn allowed no call");
        inner.Requests.Should().Be(1, "no call was made, so the turn ends on this round");
        response.Text.Should().Be("Saving it.");
    }

    /// <summary>Answers the first request with <paramref name="text"/> and every later one with «done».</summary>
    private sealed class TextThenDoneChatClient(string text) : IChatClient
    {
        public int Requests { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Requests == 1 ? text : "done")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            // In small pieces, as a server streams: the markup arrives split.
            foreach (var piece in response.Text.Chunk(7))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, new string(piece));
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static IChatClient Decorate(IChatClient inner, IToolCallPolicy filter) =>
        HostChatPipeline.Decorate(
            inner, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(filter, approvalService: null, loggerFactory: null));

    private static IToolCallPolicy FilterWith(PermissionAction verdict)
    {
        var filter = Substitute.For<IToolCallPolicy>();
        filter.Evaluate(Arg.Any<string>(), Arg.Any<IDictionary<string, object?>?>())
            .Returns(verdict == PermissionAction.Allow
                ? RiskAssessment.Safe
                : RiskAssessment.Risky(RiskLevel.High, "not in this test", verdict: verdict));
        return filter;
    }

    /// <summary>Throws what M.E.AI's marshaller throws when a required parameter is missing.</summary>
    private sealed class MissingPathFunction : AIFunction
    {
        public int Invocations { get; private set; }

        public override string Name => "read_file";

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            Invocations++;
            throw new ArgumentException(MarshallerMissingPathMessage, paramName: MarshallerParamName);
        }
    }

    /// <summary>
    /// Answers the first <paramref name="times"/> requests with the same tool call (a fresh call id each time) and every
    /// later one with text; <see cref="ToolResults"/> holds the tool results of the last request, in order.
    /// </summary>
    private sealed class ScriptedChatClient(FunctionCallContent call, int times = 1) : IChatClient
    {
        private int _calls;

        public List<FunctionResultContent> ToolResults { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ToolResults.Clear();
            ToolResults.AddRange(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
            if (_calls >= times)
            {
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
            }

            _calls++;
            var next = new FunctionCallContent($"{call.CallId}{_calls}", call.Name, call.Arguments) { Exception = call.Exception };
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [next])));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
