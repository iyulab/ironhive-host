using System.Runtime.CompilerServices;
using IronHive.Agent.Loop;
using IronHive.Host.Config;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// What the host's real chat pipeline does with a model round that calls tools the client runs (declaration-only) -
/// alone and mixed with a tool the server runs. Pins the behaviour the <c>tool_result</c> request is built on, so a
/// change in the function-invoking client shows up here and not on a user's wire.
/// </summary>
public class HostRunToolsRoundTests
{
    private sealed class ScriptedChatClient(params ChatResponse[] script) : IChatClient
    {
        private readonly Queue<ChatResponse> _script = new(script);

        public List<List<ChatMessage>> Requests { get; } = [];

        public List<IList<AITool>?> OfferedTools { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add([.. messages]);
            OfferedTools.Add(options?.Tools is null ? null : [.. options.Tools]);
            return Task.FromResult(_script.Count > 0 ? _script.Dequeue() : throw new InvalidOperationException("The script is used up."));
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

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }

    private static ChatResponse Calls(params (string Id, string Name)[] calls) =>
        new(new ChatMessage(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.Id, c.Name, new Dictionary<string, object?>()))]));

    private static (AgentLoop Loop, ScriptedChatClient Model, List<string> ServerRuns, ChatOptions Turn) Build(params ChatResponse[] script)
    {
        var serverRuns = new List<string>();
        var serverTool = AIFunctionFactory.Create(() => { serverRuns.Add("server_tool"); return "server answer"; }, "server_tool", "Runs on the server.");
        var hostTool = AIFunctionFactory.CreateDeclaration("host_tool", "Runs on the client.", System.Text.Json.JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement);

        var model = new ScriptedChatClient(script);
        var pipeline = HostChatPipeline.CreateToolInvocationPipeline(policy: null);
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), pipeline);
        var loop = new AgentLoop(client, new AgentOptions { Tools = [serverTool] });

        // What the host builds for a turn that declares a client-run tool: the registered tools plus the declaration.
        var turn = new ChatOptions { Tools = [serverTool, hostTool] };
        return (loop, model, serverRuns, turn);
    }

    [Fact]
    public async Task ARoundOfOnlyHostRunCalls_StopsAwaitingHostTools_AndTheStreamedTurnSaysSo()
    {
        var (loop, model, serverRuns, turn) = Build(Calls(("c1", "host_tool")));

        AgentResponseChunk? last = null;
        await foreach (var chunk in loop.RunStreamingAsync("read the page", turn, TestContext.Current.CancellationToken))
        {
            last = chunk;
        }

        Assert.Equal(TurnStopReason.AwaitingHostTools, last?.Turn?.StopReason);
        Assert.Empty(serverRuns);
        Assert.Single(model.Requests); // the model was asked once; the loop did not invent an answer
    }

    /// <summary>
    /// Measured 2026-11-20 (the probe that preceded this fact printed exactly this): a round that mixes a call the server
    /// runs with a call the client runs is returned whole - the function-invoking client runs <b>neither</b>, the turn
    /// ends <c>StepLimit</c> (not <c>AwaitingHostTools</c>: the pending calls are not all client-run), and the history
    /// ends on an assistant message with <b>both</b> calls unanswered. A client cannot answer the server-run one, so the
    /// turn cannot be finished from outside - the host has to close such a round itself (see the mixed-round handling).
    /// </summary>
    [Fact]
    public async Task AMixedRound_IsReturnedWhole_NeitherCallRuns_AndBothStayUnanswered()
    {
        var (loop, model, serverRuns, turn) = Build(Calls(("s1", "server_tool"), ("h1", "host_tool")));

        AgentResponseChunk? last = null;
        await foreach (var chunk in loop.RunStreamingAsync("do both", turn, TestContext.Current.CancellationToken))
        {
            last = chunk;
        }

        Assert.Equal(TurnStopReason.StepLimit, last?.Turn?.StopReason);
        Assert.Empty(serverRuns);
        Assert.Single(model.Requests);
        var lastMessage = loop.History[^1];
        Assert.Equal(ChatRole.Assistant, lastMessage.Role);
        Assert.Equal(["s1", "h1"], lastMessage.Contents.OfType<FunctionCallContent>().Select(c => c.CallId).ToArray());
        Assert.DoesNotContain(loop.History, m => m.Contents.OfType<FunctionResultContent>().Any());
    }
}
