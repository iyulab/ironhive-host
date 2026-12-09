using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace IronHive.Host.AspNetCore;

/// <summary>Maps an agent route for a browser page.</summary>
public static class AgentRouteExtensions
{
    /// <summary>
    /// Maps a POST route at <paramref name="pattern"/> that runs one agent turn per request for a page of this site. It refuses
    /// a caller the authorization policy does not admit, a request from another site, a body that is not JSON or is too large,
    /// and a request or conversation that does not fit - none of which reaches the model.
    /// </summary>
    /// <param name="endpoints">The app's routes.</param>
    /// <param name="pattern">The route's path.</param>
    /// <param name="configure">Sets the route's <see cref="AgentRouteOptions"/>.</param>
    /// <returns>The route's builder, for further conventions.</returns>
    /// <exception cref="InvalidOperationException">No chat client, no history choice, or neither an authorization policy nor
    /// <see cref="AgentRouteOptions.AllowAnonymous"/> (or both).</exception>
    public static IEndpointConventionBuilder MapIronHiveAgent(
        this IEndpointRouteBuilder endpoints, string pattern, Action<AgentRouteOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AgentRouteOptions();
        configure(options);
        if (options.ChatClient is null)
        {
            throw new InvalidOperationException("An agent route needs a ChatClient.");
        }

        if (options.History == AgentRouteHistory.Unset)
        {
            throw new InvalidOperationException("An agent route needs a History choice; there is no default.");
        }

        var hasPolicy = !string.IsNullOrEmpty(options.AuthorizationPolicy);
        if (hasPolicy == options.AllowAnonymous)
        {
            throw new InvalidOperationException(
                "An agent route needs exactly one of an AuthorizationPolicy and AllowAnonymous; there is no anonymous default.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxRequestBodyBytes, 1, nameof(AgentRouteOptions.MaxRequestBodyBytes));
        ArgumentNullException.ThrowIfNull(options.HistoryLimits, nameof(AgentRouteOptions.HistoryLimits));

        var endpoint = new AgentRouteEndpoint(options);
        var builder = endpoints.MapPost(pattern, endpoint.HandleAsync);
        return options.AllowAnonymous ? builder.AllowAnonymous() : builder.RequireAuthorization(options.AuthorizationPolicy!);
    }
}
