using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Tests.Mocks;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// Tools the client runs, over the wire: JSON lines into the stdio runner, the events out, with
/// <see cref="HostToolTurns"/> behind the handlers exactly as <c>run --server</c> wires it.
/// </summary>
public class HostToolsWireTests
{
    private const string Declare =
        """{"type":"user_message","content":"read the page","options":{"host_tools":[{"name":"read_page","description":"Reads one tab.","input_schema":{"type":"object","properties":{}}}]}}""";

    private static (AgentServerRunner Runner, ScriptedChatClient Model) Wire(params ChatResponse[] script)
    {
        var model = new ScriptedChatClient(script);
        var client = HostChatPipeline.Decorate(model, new ChatBehaviorConfig(), HostChatPipeline.CreateToolInvocationPipeline(policy: null));
        var serverTool = AIFunctionFactory.Create(() => "server answer", "server_tool", "Runs on the server.");
        var loop = new AgentLoop(client, new AgentOptions { Tools = [serverTool] });
        var turns = new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token));
        var runner = new AgentServerRunner((msg, token) => turns.RunAsync(msg, token), NullLogger<AgentServerRunner>.Instance)
        {
            HostToolResultTurn = (request, token) => turns.ContinueAsync(request, token),
            HostToolCancelTurn = token => turns.CancelAsync(token),
        };
        return (runner, model);
    }

    private static async Task<List<ServerEvent>> Drive(AgentServerRunner runner, params string[] lines)
    {
        using var input = new StringReader(string.Join('\n', lines) + "\n");
        using var output = new StringWriter();
        await runner.RunAsync(input, output, TestContext.Current.CancellationToken);
        return [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonSerializer.Deserialize<ServerEvent>(line, AgentServerRunner.DefaultJsonOpts)!)];
    }

    // Lines are handed over in order, each one only once the output satisfies its gate - a client that cancels does so after it
    // has read the turn_end, which a reader that has every line ready would not model.
    private sealed class GatedReader(IReadOnlyList<(string Line, Func<string, bool> Gate)> lines, StringWriter output) : TextReader
    {
        private int _next;

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (_next >= lines.Count)
            {
                return null;
            }

            var (line, gate) = lines[_next++];
            var waited = 0;
            while (!gate(output.ToString()) && waited++ < 500)
            {
                await Task.Delay(10, cancellationToken);
            }

            return line;
        }

        public override string? ReadLine() => ReadLineAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override Task<string?> ReadLineAsync() => ReadLineAsync(CancellationToken.None).AsTask();
    }

    private static async Task<List<ServerEvent>> DriveGated(AgentServerRunner runner, params (string Line, Func<string, bool> Gate)[] lines)
    {
        using var output = new StringWriter();
        using var input = new GatedReader(lines, output);
        await runner.RunAsync(input, output, TestContext.Current.CancellationToken);
        return [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonSerializer.Deserialize<ServerEvent>(line, AgentServerRunner.DefaultJsonOpts)!)];
    }

    private static bool Always(string _) => true;

    private static bool TurnAwaiting(string output) => output.Contains("awaiting_host_tools", StringComparison.Ordinal);

    private const string Shutdown = """{"type":"shutdown"}""";

    [Fact]
    public async Task ARoundTrip_OverJsonLines_FinishesTheTurnWithTheClientsResult()
    {
        var (runner, model) = Wire(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("The page says hello."));

        var events = await Drive(runner,
            Declare,
            """{"type":"tool_result","results":[{"call_id":"c1","output":"hello page"}]}""",
            Shutdown);

        events.OfType<ToolStartEvent>().Should().ContainSingle().Which.Should().Match<ToolStartEvent>(e => e.HostRun && e.CallId == "c1");
        var ends = events.OfType<TurnEndEvent>().ToList();
        ends.Select(e => e.StopReason).Should().Equal(StopReasons.AwaitingHostTools, StopReasons.Completed);
        events.OfType<TextDeltaEvent>().Select(e => e.Content).Should().Equal("The page says hello.");
        events.OfType<ErrorEvent>().Should().BeEmpty();
        model.Requests[1].SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Should().ContainSingle().Which.Result!.ToString().Should().Be("hello page");
    }

    [Fact]
    public async Task AToolResultWithNothingWaiting_IsRefusedThroughTheHandler()
    {
        var (runner, model) = Wire();

        var events = await Drive(runner, """{"type":"tool_result","results":[{"call_id":"c1","output":"x"}]}""", Shutdown);

        events.OfType<ErrorEvent>().Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.NoPendingHostTools);
        model.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AUserMessageWhileWaiting_IsRefused_AndTheWaitSurvivesForTheAnswer()
    {
        var (runner, model) = Wire(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("done"));

        var events = await Drive(runner,
            Declare,
            """{"type":"user_message","content":"never mind"}""",
            """{"type":"tool_result","results":[{"call_id":"c1","output":"late answer"}]}""",
            Shutdown);

        events.OfType<ErrorEvent>().Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.HostToolsPending);
        // The refused message ends like any failed message - a turn_end without a stop reason after its error.
        events.OfType<TurnEndEvent>().Select(e => e.StopReason).Should().Equal(StopReasons.AwaitingHostTools, null, StopReasons.Completed);
        model.Requests.Should().HaveCount(2, "the refused message never reached the model");
    }

    [Fact]
    public async Task ACancelWhileWaiting_ClosesThePendingCallsAsFailed()
    {
        var (runner, _) = Wire(ScriptedChatClient.Calls(("c1", "read_page")));

        var events = await DriveGated(runner,
            (Declare, Always),
            ("""{"type":"cancel"}""", TurnAwaiting),
            (Shutdown, Always));

        events.OfType<ToolEndEvent>().Should().ContainSingle().Which.Should().Match<ToolEndEvent>(e => e.CallId == "c1" && !e.Success);
        events.OfType<TurnEndEvent>().Select(e => e.StopReason).Should().Equal([StopReasons.AwaitingHostTools], "the cancel closes calls, it is not a turn");
    }

    [Fact]
    public async Task AToolResultAndACancelSentBackToBack_NeverAnswerTheSameCallTwice()
    {
        // Both orders are legitimate - the answer reaches the model, or the cancel closes the call and the answer finds nothing
        // waiting - but a call must never get two results (a provider refuses a history with two). Many rounds, as it is a race.
        var answered = 0;
        var cancelled = 0;
        for (var round = 0; round < 40; round++)
        {
            var (runner, model) = Wire(ScriptedChatClient.Calls(("c1", "read_page")), ScriptedChatClient.Says("done"));

            var events = await DriveGated(runner,
                (Declare, Always),
                ("""{"type":"tool_result","results":[{"call_id":"c1","output":"late answer"}]}""", TurnAwaiting),
                ("""{"type":"cancel"}""", Always),
                (Shutdown, Always));

            foreach (var request in model.Requests)
            {
                request.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).GroupBy(r => r.CallId)
                    .Should().OnlyContain(g => g.Count() == 1, "one result per call in every request the model saw");
            }

            events.OfType<ErrorEvent>().Should().OnlyContain(e => e.Code == ErrorCodes.NoPendingHostTools);
            if (model.Requests.Count > 1)
            {
                answered++;
            }
            else
            {
                cancelled++;
            }
        }

        (answered + cancelled).Should().Be(40);
    }

    [Fact]
    public async Task ACancelWithNothingWaiting_WritesNothingNew()
    {
        var (runner, _) = Wire();

        var events = await Drive(runner, """{"type":"cancel"}""", Shutdown);

        events.Should().BeEmpty("a cancel with no turn and no waiting calls is a no-op, as it was before host tools");
    }

    [Fact]
    public async Task InvalidDeclarations_ReachTheClientCodedInvalidHostTools()
    {
        var (runner, model) = Wire();

        var events = await Drive(runner,
            """{"type":"user_message","content":"x","options":{"host_tools":[{"name":"server_tool","description":"clash","input_schema":{"type":"object"}}]}}""",
            Shutdown);

        events.OfType<ErrorEvent>().Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.InvalidHostTools);
        model.Requests.Should().BeEmpty();
    }
}
