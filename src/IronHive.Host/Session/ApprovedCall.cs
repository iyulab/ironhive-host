using System.Text.Json;
using IronHive.Agent.Invocation;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

/// <summary>
/// Runs a call whose approval was answered outside its turn - a wait a previous process left (<see cref="SuspendedTurnResumer"/>)
/// or a deferred one (<see cref="DeferredApprovalTurn"/>) - through the loop's tool pipeline, with the answer given to the
/// bridge in advance so the gate, the guards and the tool behave as in a live turn.
/// </summary>
internal static class ApprovedCall
{
    private const string Approved = "ironhive.approvedCall";

    /// <summary>Whether this is a call a person has already answered for, with exactly these arguments.</summary>
    public static bool IsRunning(FunctionInvocationContext context) => context.Arguments.Context?.ContainsKey(Approved) == true;

    private static readonly InvalidArgumentsMiddleware ArgumentCheck = new();

    // Unconfirmed: the call failed in a way that leaves open what it did - a time limit, a lost connection
    public sealed record Ran(
        object? Result, string Output, bool IsError, bool AwaitingInput = false, ToolCallRefusalKind? Refusal = null,
        bool Unconfirmed = false);

    public static async Task<Ran> RunAsync(
        ApprovalWaitEntry wait,
        HitlResponseRequest answer,
        HitlBridge bridge,
        IReadOnlyList<AITool> tools,
        ToolInvocationPipeline? pipeline,
        CancellationToken cancellationToken)
    {
        var function = tools.OfType<AIFunction>().FirstOrDefault(t => string.Equals(t.Name, wait.Tool, StringComparison.Ordinal));
        if (function is null)
        {
            var missing = $"Error: the tool '{wait.Tool}' is not available here; the call did not run.";
            return new Ran(missing, missing, true, Refusal: ToolCallRefusalKind.UnknownTool);
        }

        var arguments = Arguments(wait.Arguments);
        var context = new FunctionInvocationContext
        {
            Function = function,
            Arguments = new AIFunctionArguments(arguments) { Context = new Dictionary<object, object?> { [Approved] = true } },
            CallContent = new FunctionCallContent(wait.ToolUseId, wait.Tool, arguments),
        };
        try
        {
            object? result;
            if (!answer.Approved)
            {
                // Not given to the pipeline: its gate asks only when the rules still say to ask, so a call they now allow
                // would run against the person's "no" (or with no answer at all)
                result = new ToolCallRefusal(ToolCallRefusalKind.Rejected, answer.Reason ?? "the operator declined");
            }
            else if (pipeline is not null)
            {
                // The gate asks the bridge as in a live turn and gets the answer the client gave to the re-offered request
                using var known = bridge.Preanswer(wait.ToolUseId, answer);
                // ... and the tool sees this call as a live one: an MCP call that is released while its server's question is
                // open is then known by the model's call id
                using var live = LiveInvocation.Enter(context);
                result = await pipeline.InvokeAsync(context, cancellationToken);
            }
            else
            {
                var approved = answer.ModifiedArguments is { Count: > 0 } edited
                    ? edited.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal)
                    : arguments;
                context.Arguments = new AIFunctionArguments(approved);
                using var live = LiveInvocation.Enter(context);
                // No pipeline to refuse arguments the tool cannot take: without this the marshaller's exception would read as
                // a call that ran and failed
                result = await ArgumentCheck.InvokeAsync(
                    context, (call, token) => function.InvokeAsync(call.Arguments, token), cancellationToken);
            }

            // The call may have been released while the server's question to the person was open: what came back is then a
            // placeholder, not the tool's result
            var released = bridge.IsAwaitingInput(wait.ToolUseId);
            // Judged as the loop judges a live call: a failure can also come back as a value (an MCP result with isError, or
            // whatever the host's FailureOf recognises)
            var failed = ToolCallResultFactory.Extract(
                [context.CallContent], [new FunctionResultContent(wait.ToolUseId, result)], pipeline?.Options)[0].Success == false;
            return new Ran(result, Describe(result), released || failed, released, (result as ToolCallRefusal)?.Kind);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = $"Error: {ex.Message}";
            return new Ran(error, error, true, Unconfirmed: MayHaveActed(ex));
        }
    }

    // Cut off on the way - a time limit, a transport - rather than refused or failed by the work itself
    private static bool MayHaveActed(Exception ex) => (ex is ToolFailedException told ? told.InnerException : ex)
        is TimeoutException or OperationCanceledException or HttpRequestException
        or (IOException and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException));

    // FunctionInvokingChatClient.CurrentContext is what tools read to learn which model call they serve. A call that runs
    // here is outside that client's loop, so it is set for the length of the call. Only a derived type may set it; this one is
    // never constructed.
    private sealed class LiveInvocation : FunctionInvokingChatClient
    {
        private LiveInvocation(IChatClient innerClient)
            : base(innerClient)
        {
        }

        public static IDisposable Enter(FunctionInvocationContext context)
        {
            var previous = CurrentContext;
            CurrentContext = context;
            return new Restore(previous);
        }

        private sealed class Restore(FunctionInvocationContext? previous) : IDisposable
        {
            public void Dispose() => CurrentContext = previous;
        }
    }

    private static Dictionary<string, object?> Arguments(JsonElement? arguments)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (arguments is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (var property in obj.EnumerateObject())
            {
                map[property.Name] = property.Value.Clone();
            }
        }

        return map;
    }

    private static string Describe(object? result) => result switch
    {
        null => string.Empty,
        string text => text,
        ToolCallRefusal refusal => refusal.ToString(),
        JsonElement element => element.ToString(),
        _ => JsonSerializer.Serialize(result),
    };
}

/// <summary>A tool's failure with something said about it after the tool's own message; the failure itself is the inner exception.</summary>
internal sealed class ToolFailedException(string message, Exception inner) : Exception(message, inner);
