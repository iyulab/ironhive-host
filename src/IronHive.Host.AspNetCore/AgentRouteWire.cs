using System.Text.Json.Serialization;
using IronHive.Host.Protocol;

namespace IronHive.Host.AspNetCore;

/// <summary>
/// One request to an agent route: either a user turn (<see cref="Content"/>) or the answer to the calls the page's tools
/// left open (<see cref="Results"/>), never both, with the conversation so far. A field not named here is refused - the
/// model, its limits and its system text belong to the host.
/// </summary>
/// <param name="Content">The user's message, for a new turn.</param>
/// <param name="History">The conversation as the last response returned it; empty or absent for the first turn.</param>
/// <param name="Results">One result per call the conversation left open, to go on with that turn.</param>
/// <param name="HostTools">The tools the page runs this turn. Send them with every request that should offer them, the
/// answer to their calls included.</param>
public sealed record AgentRouteRequest(
    string? Content = null,
    IReadOnlyList<HistoryMessage?>? History = null,
    IReadOnlyList<HostToolResult?>? Results = null,
    IReadOnlyList<HostToolDeclaration>? HostTools = null);

/// <summary>A turn's answer: its events in order, and the conversation to send with the next request.</summary>
/// <param name="Events">What the turn did - text, tool starts (a call of a page tool has <c>host_run</c>) and ends, and a
/// closing <c>turn_end</c> whose <c>stop_reason</c> is <c>awaiting_host_tools</c> when the page's tools must answer.</param>
/// <param name="History">The conversation, grown by this turn. When the turn waits for the page's tools it ends on those
/// calls.</param>
public sealed record AgentRouteResponse(IReadOnlyList<ServerEvent> Events, IReadOnlyList<HistoryMessage> History);

/// <summary>
/// The last frame of a streamed turn (<c>Accept: text/event-stream</c>) that ended: <c>{"type":"done","history":[...]}</c>.
/// The history is the conversation to send with the next request, as <see cref="AgentRouteResponse.History"/>.
/// </summary>
/// <param name="History">The conversation, grown by this turn.</param>
public sealed record AgentRouteDone(IReadOnlyList<HistoryMessage> History)
{
    /// <summary>Always <c>done</c>.</summary>
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "done";
}

/// <summary>
/// The last frame of a streamed turn that failed after its first event, when the status line was already sent:
/// <c>{"type":"failed","code":"...","message":"..."}</c> — the same code and text as the <see cref="AgentRouteError"/> body a
/// failure before the first event answers with.
/// </summary>
/// <param name="Code">The failure's code, as <see cref="AgentRouteError.Code"/>.</param>
/// <param name="Message">A text for the page, as <see cref="AgentRouteError.Message"/>.</param>
public sealed record AgentRouteFailed(string Code, string Message)
{
    /// <summary>Always <c>failed</c>.</summary>
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "failed";
}

/// <summary>Why a request was refused or a turn failed.</summary>
/// <param name="Code">A stable code: one of <see cref="AgentRouteErrorCodes"/>, <see cref="ErrorCodes.InvalidHistory"/>,
/// <see cref="ErrorCodes.InvalidHostTools"/>, the failure class of the model service (<see cref="ErrorCodes"/>), or the code the
/// host gave the failure (<see cref="AgentRouteOptions.ClassifyFailure"/>).</param>
/// <param name="Message">A text for the page. It never carries the model service's own message.</param>
public sealed record AgentRouteError(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

/// <summary>The codes an agent route adds to <see cref="ErrorCodes"/>.</summary>
public static class AgentRouteErrorCodes
{
    /// <summary>The request did not come from the route's own site.</summary>
    public const string CrossSite = "cross_site";

    /// <summary>The body is not <c>application/json</c>.</summary>
    public const string NotJson = "not_json";

    /// <summary>The body is larger than <see cref="AgentRouteOptions.MaxRequestBodyBytes"/>.</summary>
    public const string BodyTooLarge = "body_too_large";

    /// <summary>The body is not a request the route takes: malformed JSON, an unknown field, or not exactly one of
    /// <c>content</c> and <c>results</c>.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>The host's own policy refused what was asked; asking in other words can pass, sending it again does not. The route
    /// never answers it by itself: a host's <see cref="AgentRouteOptions.ClassifyFailure"/> does.</summary>
    public const string Refused = "refused";
}
