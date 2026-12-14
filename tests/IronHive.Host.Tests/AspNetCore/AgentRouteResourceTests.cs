using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using IronHive.Host.AspNetCore;
using IronHive.Host.Protocol;
using IronHive.Host.Tests.Mocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace IronHive.Host.Tests.AspNetCore;

/// <summary>
/// A route about one resource (<c>/boards/{id}/assistant</c>): refusing a caller for that resource before the body, offering
/// the page's tools this caller may use, a setup failure that is the app's rather than the model's, and a page that ends a
/// waiting turn itself. Each fact has its control - the same request that the rule does not catch goes through.
/// </summary>
public sealed class AgentRouteResourceTests : IAsyncDisposable
{
    private WebApplication? _app;
    private string _address = "";

    private async Task Start(IChatClient model, Action<AgentRouteOptions>? tweak = null, Action<IEndpointConventionBuilder>? route = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        var mapped = _app.MapIronHiveAgent("/boards/{id}/assistant", o =>
        {
            o.ChatClient = _ => model;
            o.AllowAnonymous = true;
            o.History = AgentRouteHistory.ClientHeld;
            tweak?.Invoke(o);
        });
        route?.Invoke(mapped);
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _address = _app.Urls.First();
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Post(string board, string json)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_address}/boards/{board}/assistant");
        request.Content = new StringContent(json, Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Origin", _address);
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private const string ReadBoard = """{"name":"read_board","description":"Reads the board.","input_schema":{"type":"object"}}""";
    private const string MoveCard = """{"name":"move_card","description":"Moves a card.","input_schema":{"type":"object"}}""";

    [Fact]
    public async Task AnEndpointFilter_RefusesTheResource_BeforeTheBodyIsRead()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.Says("Hello."), ScriptedChatClient.Says("Hello."));
        await Start(model, o => o.MaxRequestBodyBytes = 256, route: r => r.AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.Request.RouteValues["id"] as string == "theirs"
                ? Results.Json(new AgentRouteError("not_found", "No such board."), statusCode: StatusCodes.Status404NotFound)
                : await next(ctx)));
        var tooLarge = $$"""{"content":"{{new string('x', 300)}}"}""";

        // Larger than the route reads: had the body been read, the answer would be 413
        var (refused, error) = await Post("theirs", tooLarge);
        var (control, _) = await Post("mine", tooLarge);
        var (allowed, _) = await Post("mine", """{"content":"Hi"}""");

        refused.Should().Be(HttpStatusCode.NotFound);
        error!["code"]!.GetValue<string>().Should().Be("not_found");
        control.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        allowed.Should().Be(HttpStatusCode.OK);
        model.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task ATool_RemovedInTheSetup_IsNotOfferedToTheModel()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.Says("ok"), ScriptedChatClient.Says("ok"));
        await Start(model, o => o.ConfigureTurn = turn =>
        {
            if (turn.HttpContext.Request.RouteValues["id"] as string == "view-only")
            {
                var move = turn.HostTools.Single(t => t.Name == "move_card");
                turn.HostTools.Remove(move);
            }

            return ValueTask.CompletedTask;
        });
        var body = $$"""{"content":"Tidy the board","host_tools":[{{ReadBoard}},{{MoveCard}}]}""";

        var (viewOnly, _) = await Post("view-only", body);
        var (editor, _) = await Post("editable", body);

        viewOnly.Should().Be(HttpStatusCode.OK);
        editor.Should().Be(HttpStatusCode.OK);
        model.OfferedTools[0]!.Select(t => t.Name).Should().BeEquivalentTo(["read_board"]);
        model.OfferedTools[1]!.Select(t => t.Name).Should().BeEquivalentTo(["read_board", "move_card"]);
    }

    [Fact]
    public async Task AnAnswer_ToACallOfARemovedTool_IsRefused_BeforeTheModel()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.Says("Moved."));
        await Start(model, o => o.ConfigureTurn = turn =>
        {
            if (turn.HttpContext.Request.RouteValues["id"] as string == "view-only")
            {
                turn.HostTools.Remove(turn.HostTools.Single(t => t.Name == "move_card"));
            }

            return ValueTask.CompletedTask;
        });
        var answer = $$"""
            {"history":[{"role":"user","text":"Move the card"},{"role":"assistant","calls":[{"call_id":"c1","tool":"move_card"}]}],
             "results":[{"call_id":"c1","output":"moved"}],
             "host_tools":[{{ReadBoard}},{{MoveCard}}]}
            """;

        var (refused, error) = await Post("view-only", answer);
        model.Requests.Should().BeEmpty();
        var (control, _) = await Post("editable", answer);

        refused.Should().Be(HttpStatusCode.BadRequest);
        error!["code"]!.GetValue<string>().Should().Be(ErrorCodes.InvalidHistory);
        control.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ATwiceDeclaredTool_IsRefused_BeforeTheSetupSeesIt()
    {
        var setups = 0;
        var model = new ScriptedChatClient(ScriptedChatClient.Says("Moved."));
        await Start(model, o => o.ConfigureTurn = turn =>
        {
            setups++;
            turn.HostTools.Remove(turn.HostTools.First(t => t.Name == "move_card"));
            return ValueTask.CompletedTask;
        });

        var (twice, body) = await Post("b1", $$"""{"content":"Move it","host_tools":[{{MoveCard}},{{MoveCard}}]}""");
        var (unnamed, _) = await Post("b1", """{"content":"Move it","host_tools":[{"input_schema":{"type":"object"}}]}""");

        twice.Should().Be(HttpStatusCode.BadRequest);
        body!["code"]!.GetValue<string>().Should().Be("invalid_host_tools");
        unnamed.Should().Be(HttpStatusCode.BadRequest);
        setups.Should().Be(0, "a removal the setup makes once must not leave the twin offered");
        model.Requests.Should().BeEmpty();
        var (control, _) = await Post("b1", $$"""{"content":"Move it","host_tools":[{{MoveCard}}]}""");
        control.Should().Be(HttpStatusCode.OK);
        setups.Should().Be(1);
    }

    [Fact]
    public async Task TheSetup_KnowsAnAnswerFromANewTurn()
    {
        var seen = new List<bool>();
        var model = new ScriptedChatClient(ScriptedChatClient.Calls(("c1", "read_board")), ScriptedChatClient.Says("It is tidy."));
        await Start(model, o => o.ConfigureTurn = turn =>
        {
            seen.Add(turn.IsAnswer);
            return ValueTask.CompletedTask;
        });

        var (_, waiting) = await Post("b1", $$"""{"content":"Is it tidy?","host_tools":[{{ReadBoard}}]}""");
        await Post("b1", $$"""{"history":{{waiting!["history"]!.ToJsonString()}},"results":[{"call_id":"c1","output":"3 cards"}],"host_tools":[{{ReadBoard}}]}""");

        seen.Should().Equal(false, true);
    }

    [Fact]
    public async Task ASetupThatThrows_IsTheAppsFailure_NotTheModelServices()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.Says("never"));
        await Start(model, o => o.ConfigureTurn = turn =>
            turn.HttpContext.Request.RouteValues["id"] as string == "broken"
                ? throw new InvalidOperationException("The board store is down.")
                : ValueTask.CompletedTask);

        var (failed, body) = await Post("broken", """{"content":"Hi"}""");

        failed.Should().Be(HttpStatusCode.InternalServerError, "the route answered 502 with a model-service failure class before");
        body.Should().BeNull("the app's exception handling answers, not the route");
        model.Requests.Should().BeEmpty();
        var (control, _) = await Post("fine", """{"content":"Hi"}""");
        control.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task APage_EndsAWaitingTurnItself_AndTheNextTurnReadsItsWords()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.Says("Anything else?"));
        await Start(model);
        // The page answered move_card itself and wrote its own closing words into the history it holds; no request for that
        const string history = """
            [{"role":"user","text":"Move the card"},
             {"role":"assistant","calls":[{"call_id":"c1","tool":"move_card"}]},
             {"role":"tool","results":[{"call_id":"c1","output":"moved"}]},
             {"role":"assistant","text":"Done - I moved the card."}]
            """;

        var (status, _) = await Post("b1", $$"""{"history":{{history}},"content":"Thanks"}""");

        status.Should().Be(HttpStatusCode.OK);
        model.Requests.Should().ContainSingle();
        model.Requests[0].Should().Contain(m => m.Role == ChatRole.Assistant && m.Text == "Done - I moved the card.");
    }
}
