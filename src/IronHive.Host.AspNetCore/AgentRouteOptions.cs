using IronHive.Agent.Invocation;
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
    /// invocation for the tools <see cref="ConfigureTurn"/> registers (through <see cref="ToolInvocation"/>), so a client
    /// that already invokes functions would run them twice.
    /// </summary>
    public Func<HttpContext, IChatClient>? ChatClient { get; set; }

    /// <summary>
    /// The steps every call of a server tool runs through. Null uses <see cref="ToolInvocationPipeline.CreateDefault"/>:
    /// a call whose arguments do not bind is answered with what is missing or wrong instead of running the tool, and a
    /// call that keeps failing the same way, repeating itself or returning the same result ends the turn with the stop
    /// reason <c>tool_terminated</c>. Pass a pipeline to change the limits (<see cref="ToolInvocationOptions"/>) or to add
    /// steps of your own, such as an approval gate. Shared by every request; the built-in steps keep no state between calls.
    /// </summary>
    public ToolInvocationPipeline? ToolInvocation { get; set; }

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

    /// <summary>
    /// Names the failure of a turn whose model connection threw: the code and status the page gets. Asked before the route's
    /// own classes; null leaves the exception to them. For a <see cref="ChatClient"/> with a policy of its own - a guard that
    /// refuses a request, a limit it enforces - whose exceptions would read as <c>unknown</c> otherwise. The exception is
    /// logged either way. Not asked when the page went away, or for the host's own code
    /// (<see cref="ConfigureTurn"/>, the <see cref="ChatClient"/> factory), whose exceptions reach the app.
    /// </summary>
    public Func<Exception, AgentRouteFailure?>? ClassifyFailure { get; set; }

    /// <summary>The largest request body the route reads, in bytes; a larger one is refused with 413.</summary>
    public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;

    /// <summary>The bounds on the conversation a page sends.</summary>
    public ClientHistoryLimits HistoryLimits { get; set; } = new();
}

/// <summary>How a failed turn is answered (<see cref="AgentRouteOptions.ClassifyFailure"/>).</summary>
public sealed record AgentRouteFailure
{
    /// <summary>Creates the answer to a failed turn.</summary>
    /// <param name="code">The code the page reads: one of <see cref="ErrorCodes"/> or <see cref="AgentRouteErrorCodes"/>
    /// (<see cref="AgentRouteErrorCodes.Refused"/> for a refusal by the host's policy), or the host's own.</param>
    /// <param name="statusCode">The HTTP status, 400 to 599.</param>
    /// <param name="message">A text for the page; null for the route's general one. It is sent as it is, so keep the model
    /// service's own words out of it.</param>
    public AgentRouteFailure(string code, int statusCode, string? message = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);
        Code = code;
        StatusCode = statusCode;
        Message = message;
    }

    /// <summary>The code the page reads.</summary>
    public string Code { get; }

    /// <summary>The HTTP status.</summary>
    public int StatusCode { get; }

    /// <summary>A text for the page, or null for the route's general one.</summary>
    public string? Message { get; }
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

    /// <summary>
    /// What the host shows the model for this turn - the current state of the resource the route is about. The model reads it
    /// as one user message in front of the conversation, after the system text, in every call of the turn. It is data, not
    /// instructions: text other people wrote belongs here and not in the system text. The conversation the page gets back does
    /// not hold it, so add the current state on every request, an answer (<see cref="IsAnswer"/>) included.
    /// </summary>
    public IList<AIContent> Context { get; } = [];

    /// <summary>The request answers open calls (<c>results</c>) rather than starting a turn (<c>content</c>).</summary>
    public bool IsAnswer { get; }
}
