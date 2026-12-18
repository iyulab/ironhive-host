using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using IronHive.Agent.ErrorRecovery;
using IronHive.Agent.Invocation;
using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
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

    // The argument check and the loop guards, as the CLI and the protocol server run them
    private readonly ToolInvocationPipeline _toolInvocation = options.ToolInvocation ?? ToolInvocationPipeline.CreateDefault();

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
            // The serializer's own text names the server's types; the page gets the field, in its own spelling
            await RefuseAsync(context, StatusCodes.Status400BadRequest, AgentRouteErrorCodes.InvalidRequest, DescribeBodyError(ex));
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
        var toolFailures = new ToolFailureWitness();
        IChatClient client;
        try
        {
            client = options.ChatClient!(context).AsBuilder().UseToolInvocationPipeline(new ToolInvocationPipeline(
                [toolFailures, .. _toolInvocation.InvocationMiddleware], _toolInvocation.ResultMiddleware, _toolInvocation.Options)).Build();
            if (setup.Context.Count > 0)
            {
                client = new TurnContextChatClient(client, [.. setup.Context]);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var answer = new TurnAnswer(context, WantsStream(context.Request));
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
                await answer.AddAsync(evt, cancellationToken);
            }
        }
        catch (InvalidHostToolsException ex)
        {
            await answer.FailAsync(StatusCodes.Status400BadRequest, ErrorCodes.InvalidHostTools, ex.Message);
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
                await answer.FailAsync(failure.StatusCode, failure.Code, failure.Message ?? $"The turn failed ({failure.Code}).");
                return;
            }

            if (toolFailures.Threw(ex))
            {
                // The function invoker gave up on a server tool that kept throwing: the model service is not at fault
                LogTurnFailed(logger, ErrorCodes.ToolExecution, ex);
                await answer.FailAsync(StatusCodes.Status500InternalServerError, ErrorCodes.ToolExecution,
                    $"A server tool kept failing, so the turn was stopped ({ErrorCodes.ToolExecution}).");
                return;
            }

            var code = TurnFailures.ToErrorEvent(ex, Classifier).Code ?? ErrorCodes.Unknown;
            LogTurnFailed(logger, code, ex);
            await answer.FailAsync(StatusFor(code), code, $"The model service failed ({code}).");
            return;
        }

        await answer.CompleteAsync(ClientHistory.FromChatMessages(loop.History), cancellationToken);
    }

    // A page asks for the turn's events as they happen with Accept: text/event-stream
    internal static bool WantsStream(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(a => string.Equals(a.MediaType.Value, "text/event-stream", StringComparison.OrdinalIgnoreCase));

    // The turn's answer: one JSON body at the end, or - when the page asked for a stream - each event as it happens and a
    // closing frame. Until the first event is written a failure answers as the JSON route does (a status and the error body):
    // nothing has been streamed yet, so the status line can still say it.
    private sealed class TurnAnswer(HttpContext context, bool streaming)
    {
        private static readonly byte[] FrameStart = "data: "u8.ToArray();
        private static readonly byte[] FrameEnd = "\n\n"u8.ToArray();
        private readonly List<ServerEvent> _events = [];
        private bool _started;

        public async Task AddAsync(ServerEvent evt, CancellationToken cancellationToken)
        {
            if (!streaming)
            {
                _events.Add(evt);
                return;
            }

            Start();
            await WriteFrameAsync<ServerEvent>(evt, cancellationToken);
        }

        public async Task FailAsync(int status, string code, string message)
        {
            if (_started)
            {
                await WriteFrameAsync(new AgentRouteFailed(code, message), context.RequestAborted);
                return;
            }

            await RefuseAsync(context, status, code, message);
        }

        public async Task CompleteAsync(IReadOnlyList<HistoryMessage> history, CancellationToken cancellationToken)
        {
            if (!streaming)
            {
                context.Response.StatusCode = StatusCodes.Status200OK;
                await context.Response.WriteAsJsonAsync(new AgentRouteResponse(_events, history), JsonOptions, cancellationToken);
                return;
            }

            // A turn that produced no event still streams, so the page reads one shape for every successful turn
            Start();
            await WriteFrameAsync(new AgentRouteDone(history), cancellationToken);
        }

        private void Start()
        {
            if (_started)
            {
                return;
            }

            _started = true;
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
        }

        private async Task WriteFrameAsync<T>(T frame, CancellationToken cancellationToken)
        {
            var body = context.Response.Body;
            await body.WriteAsync(FrameStart, cancellationToken);
            await JsonSerializer.SerializeAsync(body, frame, JsonOptions, cancellationToken);
            await body.WriteAsync(FrameEnd, cancellationToken);
            await body.FlushAsync(cancellationToken);
        }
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

    // Outermost step of a request's tool calls: remembers what a server tool threw, so a turn the function invoker ends by
    // rethrowing it is not read as the model service's failure
    private sealed class ToolFailureWitness : IToolInvocationMiddleware
    {
        private readonly ConcurrentDictionary<Exception, byte> _thrown = new(ReferenceEqualityComparer.Instance);

        public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, ToolInvocationNext next, CancellationToken cancellationToken)
        {
            try
            {
                return await next(context, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _thrown.TryAdd(ex, 0);
                throw;
            }
        }

        public bool Threw(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (_thrown.ContainsKey(current))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal static string DescribeBodyError(JsonException exception)
    {
        if (exception.Path is not { Length: > 1 } path || !path.StartsWith('$'))
        {
            return "The body is not a request this route takes.";
        }

        var field = path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path[1..];
        return IsUnknownField(path)
            ? $"The body has a field this route does not take: '{field}'."
            : $"The body is not a request this route takes: the value of '{field}' is not valid.";
    }

    // Walks the request's own JSON contract along the path: the last name is unknown when the object it sits in has no
    // property of that name. A path the contract cannot follow is not called unknown.
    private static bool IsUnknownField(string path)
    {
        var typeInfo = JsonOptions.GetTypeInfo(typeof(AgentRouteRequest));
        var segments = PathSegment().Matches(path);
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var last = i == segments.Count - 1;
            if (segment.Groups["index"].Success)
            {
                if (typeInfo.Kind != JsonTypeInfoKind.Enumerable || typeInfo.ElementType is null)
                {
                    return false;
                }

                typeInfo = JsonOptions.GetTypeInfo(typeInfo.ElementType);
                continue;
            }

            if (typeInfo.Kind != JsonTypeInfoKind.Object)
            {
                return false;
            }

            var name = segment.Groups["name"].Success ? segment.Groups["name"].Value : segment.Groups["quoted"].Value.Replace("''", "'", StringComparison.Ordinal);
            var property = typeInfo.Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            if (property is null)
            {
                return last;
            }

            typeInfo = JsonOptions.GetTypeInfo(property.PropertyType);
        }

        return false;
    }

    [GeneratedRegex(@"\.(?<name>[^.\[]+)|\[(?<index>\d+)\]|\['(?<quoted>(?:[^']|'')*)'\]")]
    private static partial Regex PathSegment();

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
