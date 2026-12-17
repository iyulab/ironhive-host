using System.Text.Json;
using System.Text.Json.Serialization;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IronHive.Host.AspNetCore;

/// <summary>
/// The route's request handling, in the order a refusal must come: the site, the media type, the size, the request's shape
/// (with the page's tool declarations), the host's setup, the conversation - and only then a turn. Authorization runs before all of it, in the app's middleware.
/// </summary>
internal sealed partial class AgentRouteEndpoint(AgentRouteOptions options)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowOutOfOrderMetadataProperties = true,
        // A field the route does not take is refused, not dropped: a page that sends `model` must not believe it chose one
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly IErrorRecoveryService Classifier = new ErrorRecoveryService();

    public async Task HandleAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger<AgentRouteEndpoint>()
            ?? (ILogger)NullLogger.Instance;
        var cancellationToken = context.RequestAborted;

        if (!IsSameSite(context.Request))
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, AgentRouteErrorCodes.CrossSite,
                "The request did not come from this site.");
            return;
        }

        if (!context.Request.HasJsonContentType())
        {
            await RefuseAsync(context, StatusCodes.Status415UnsupportedMediaType, AgentRouteErrorCodes.NotJson,
                "The body must be application/json.");
            return;
        }

        var body = await ReadBoundedAsync(context.Request, options.MaxRequestBodyBytes, cancellationToken);
        if (body is null)
        {
            await RefuseAsync(context, StatusCodes.Status413PayloadTooLarge, AgentRouteErrorCodes.BodyTooLarge,
                $"The body is larger than {options.MaxRequestBodyBytes} bytes.");
            return;
        }

        AgentRouteRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<AgentRouteRequest>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, AgentRouteErrorCodes.InvalidRequest,
                $"The body is not a request this route takes: {ex.Message}");
            return;
        }

        var answering = (request?.Results ?? []).Count > 0;
        var asking = !string.IsNullOrEmpty(request?.Content);
        if (request is null || asking == answering)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, AgentRouteErrorCodes.InvalidRequest,
                "A request carries exactly one of content (a new turn) and results (the answer to the open calls).");
            return;
        }

        // The host's setup sees declarations already checked (named, unique, within the limits): a duplicate it removed once
        // must not stay offered under its twin, and a null name must not reach the host's code
        try
        {
            _ = HostToolDeclarations.Build(request.HostTools, []);
        }
        catch (InvalidHostToolsException ex)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.InvalidHostTools, ex.Message);
            return;
        }

        // The host's setup runs outside the turn's failure handling: its exception is the app's, not the model service's
        var agentOptions = new AgentOptions();
        var setup = new AgentTurnSetup(context, agentOptions, [.. request.HostTools ?? []], answering);
        try
        {
            if (options.ConfigureTurn is { } configure)
            {
                await configure(setup);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The page went away while the host was setting up: nobody reads an answer
            return;
        }

        var declarations = setup.HostTools.Where(t => t is not null).ToArray();
        IReadOnlyList<ChatMessage> messages;
        try
        {
            messages = ClientHistory.ToChatMessages(request.History, options.HistoryLimits, request.Results,
                [.. declarations.Select(t => t.Name)]);
        }
        catch (InvalidClientHistoryException ex)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.InvalidHistory, ex.Message);
            return;
        }

        // The client factory, like the setup, is the app's code; it runs once the conversation is accepted
        IChatClient client;
        try
        {
            client = options.ChatClient!(context).AsBuilder().UseFunctionInvocation().Build();
            if (setup.Context.Count > 0)
            {
                client = new TurnContextChatClient(client, [.. setup.Context]);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var events = new List<ServerEvent>();
        IAgentLoop loop;
        try
        {
            loop = new AgentLoop(client, agentOptions);
            await loop.InitializeHistoryAsync(messages, cancellationToken);

            var turns = new HostToolTurns(loop, (chunks, token) => chunks.ToServerEvents(logger: null, token));
            var turnOptions = new TurnOptions { HostTools = declarations };
            var turn = asking
                ? turns.RunAsync(new UserMessageRequest(request.Content!, Options: turnOptions), cancellationToken)
                : turns.ResumeAsync(turnOptions, cancellationToken);
            await foreach (var evt in turn.WithCancellation(cancellationToken))
            {
                events.Add(evt);
            }
        }
        catch (InvalidHostToolsException ex)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.InvalidHostTools, ex.Message);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The page went away: nobody reads an answer
            return;
        }
        catch (Exception ex)
        {
            // The class reaches the page; the service's own words (which may name it, its keys' scope, its limits) stay here
            AgentRouteFailure? failure;
            try
            {
                failure = options.ClassifyFailure?.Invoke(ex);
            }
            catch
            {
                // The host's classification failed: its exception goes to the app, and the one it was asked about to the log
                LogTurnFailed(logger, ErrorCodes.Unknown, ex);
                throw;
            }

            if (failure is not null)
            {
                LogTurnFailed(logger, failure.Code, ex);
                await RefuseAsync(context, failure.StatusCode, failure.Code, failure.Message ?? $"The turn failed ({failure.Code}).");
                return;
            }

            var code = TurnFailures.ToErrorEvent(ex, Classifier).Code ?? ErrorCodes.Unknown;
            LogTurnFailed(logger, code, ex);
            await RefuseAsync(context, StatusFor(code), code, $"The model service failed ({code}).");
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        await context.Response.WriteAsJsonAsync(
            new AgentRouteResponse(events, ClientHistory.FromChatMessages(loop.History)), JsonOptions, cancellationToken);
    }

    // Same-site by the browser's own word (Sec-Fetch-Site), or else by Origin against the request's own scheme and host.
    // Neither header: not a browser page of this site, refused.
    internal static bool IsSameSite(HttpRequest request)
    {
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length > 0)
        {
            return string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase);
        }

        var origin = request.Headers.Origin.ToString();
        return origin.Length > 0
            && string.Equals(origin, $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);
    }

    // Reads at most `limit` bytes; null when the body is larger. Counts what arrives, so a chunked body without a
    // Content-Length is held to the same bound.
    private static async Task<byte[]?> ReadBoundedAsync(HttpRequest request, long limit, CancellationToken cancellationToken)
    {
        if (request.ContentLength is { } declared && declared > limit)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static int StatusFor(string code) => code switch
    {
        ErrorCodes.RateLimit => StatusCodes.Status429TooManyRequests,
        ErrorCodes.Timeout => StatusCodes.Status504GatewayTimeout,
        _ => StatusCodes.Status502BadGateway,
    };

    private static async Task RefuseAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new AgentRouteError(code, message), JsonOptions, context.RequestAborted);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent route turn failed with {Code}")]
    private static partial void LogTurnFailed(ILogger logger, string code, Exception exception);
}
