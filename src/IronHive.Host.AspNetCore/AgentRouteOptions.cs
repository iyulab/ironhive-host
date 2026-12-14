using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;

namespace IronHive.Host.AspNetCore;

/// <summary>Where the conversation of an agent route is kept. The host picks one; there is no default.</summary>
public enum AgentRouteHistory
{
    /// <summary>Not chosen: the route refuses to map.</summary>
    Unset = 0,

    /// <summary>
    /// The page holds the conversation and sends it with every turn; the response returns it grown. The server keeps nothing
    /// and checks what it receives as untrusted input (<see cref="ClientHistory"/>).
    /// </summary>
    ClientHeld = 1,
}

/// <summary>
/// What a host gives an agent route (<see cref="AgentRouteExtensions.MapIronHiveAgent"/>): the model, who may call it, how
/// each turn's agent is set up and where the conversation is kept. Everything a request could use to change the model, its
/// key, its limits or its system text is here and nowhere in the request.
/// </summary>
public sealed class AgentRouteOptions
{
    /// <summary>The 1 MiB default of <see cref="MaxRequestBodyBytes"/>.</summary>
    public const long DefaultMaxRequestBodyBytes = 1024 * 1024;

    /// <summary>
    /// The model service for a request. Required. Pass the client as it reaches the provider: the route adds function
    /// invocation for the tools <see cref="ConfigureTurn"/> registers, so a client that already invokes functions would
    /// run them twice.
    /// </summary>
    public Func<HttpContext, IChatClient>? ChatClient { get; set; }

    /// <summary>The authorization policy a caller must satisfy. Required unless <see cref="AllowAnonymous"/> is set.</summary>
    public string? AuthorizationPolicy { get; set; }

    /// <summary>Lets callers without a signed-in identity use the route. Off; set it only on purpose.</summary>
    public bool AllowAnonymous { get; set; }

    /// <summary>Where the conversation is kept. Required.</summary>
    public AgentRouteHistory History { get; set; }

    /// <summary>
    /// Sets up each turn (<see cref="AgentTurnSetup"/>): the agent's system text, model id, output limit, reasoning and the
    /// tools the server runs, and which of the page's declared tools this caller is offered. Runs once per request after the
    /// body is read and before the conversation is checked, so an answer to a call of a tool removed here is refused. An
    /// exception it throws is not a failed turn: it reaches the app's own exception handling. To refuse a caller before the
    /// body is read, add an endpoint filter to the route (see the README).
    /// </summary>
    public Func<AgentTurnSetup, ValueTask>? ConfigureTurn { get; set; }

    /// <summary>The largest request body the route reads, in bytes; a larger one is refused with 413.</summary>
    public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;

    /// <summary>The bounds on the conversation a page sends.</summary>
    public ClientHistoryLimits HistoryLimits { get; set; } = new();
}

/// <summary>What <see cref="AgentRouteOptions.ConfigureTurn"/> sets up for one request.</summary>
public sealed class AgentTurnSetup
{
    internal AgentTurnSetup(HttpContext httpContext, AgentOptions agent, List<HostToolDeclaration> hostTools, bool isAnswer)
    {
        HttpContext = httpContext;
        Agent = agent;
        HostTools = hostTools;
        IsAnswer = isAnswer;
    }

    /// <summary>The request: its caller, its route values (the resource a route is about) and its services.</summary>
    public HttpContext HttpContext { get; }

    /// <summary>The turn's agent: system text, model id, output limit, reasoning and the tools the server runs.</summary>
    public AgentOptions Agent { get; }

    /// <summary>
    /// The tools the page declared for this turn. Remove one and the model is not offered it - and an answer to an open call
    /// of it is refused (<c>invalid_history</c>). This narrows what the model may ask the page to do; it does not authorize
    /// what the page itself does, which its own endpoints still check.
    /// </summary>
    public IList<HostToolDeclaration> HostTools { get; }

    /// <summary>The request answers open calls (<c>results</c>) rather than starting a turn (<c>content</c>).</summary>
    public bool IsAnswer { get; }
}
