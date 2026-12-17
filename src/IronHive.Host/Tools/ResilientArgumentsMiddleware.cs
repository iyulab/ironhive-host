using System.Text.Json;
using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tools;

/// <summary>
/// A tool invocation step that answers a call whose arguments do not bind to the tool's parameters with a refusal
/// (<see cref="ToolCallRefusalKind.InvalidArguments"/>) that tells the model how to recover, instead of an exception — the <see cref="IToolInvocationMiddleware"/> form of
/// <see cref="ResilientFunctionInvoker"/> (both share this implementation).
/// </summary>
/// <remarks>
/// <para>
/// <b>What it handles:</b> the exceptions raised when the tool is invoked with arguments it cannot bind, in which case the
/// tool did not run: an <see cref="ArgumentException"/> saying a required parameter is missing (typically from an empty
/// arguments object), and a value that does not convert to its parameter's type
/// (<see cref="ToolArgumentConversion.FindUnconvertible"/> tells it apart). For a missing parameter the model receives a
/// numbered procedure naming it, where to look for its value, and what to do instead of retrying with the same arguments.
/// Every other exception passes through unchanged — also a <see cref="JsonException"/> or an
/// <see cref="ArgumentException"/> the tool's own body throws: that call ran, and failed.
/// </para>
/// <para>
/// <b>Relation to <see cref="InvalidArgumentsMiddleware"/>:</b> that step acts first, before the permission gate. It
/// refuses a call whose arguments text could not be parsed (<see cref="FunctionCallContent.Exception"/> is set), that
/// leaves out a parameter the tool's schema marks required, or whose value does not convert to the parameter's type. Behind it, this step has nothing left to answer.
/// With <see cref="ToolInvocationOptions.RefuseInvalidArguments"/>
/// off, or under a plain <c>UseFunctionInvocation</c> client, such a call reaches the tool, and this step answers the
/// marshaller's error.
/// </para>
/// <para>
/// <b>Placement:</b> register it last, so it sits directly around the tool. <see cref="RepeatedErrorGuardMiddleware"/>
/// placed before it counts the refusal, and ends the request when the model keeps sending the same arguments.
/// </para>
/// <para>
/// <b>Directive shape:</b> a numbered procedure rather than a single .NET-flavoured retry sentence. A one-sentence
/// retry hint does not change the behaviour of small quantized models, even with strengthened tool descriptions; the
/// procedural form shifts the burden from "interpret a stack-trace fragment" to "follow a procedure," which small
/// instruction-tuned models handle better.
/// </para>
/// <para>
/// <b>Reference:</b> https://learn.microsoft.com/dotnet/ai/how-to/handle-invalid-tool-input (canonical Microsoft
/// pattern).
/// </para>
/// </remarks>
public sealed class ResilientArgumentsMiddleware : IToolInvocationMiddleware
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, ToolInvocationNext next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        try
        {
            return await next(context, cancellationToken);
        }
        catch (ArgumentException ex) when (ex.ParamName == "arguments" && TryExtractMissingParameterName(ex.Message) is not null)
        {
            return new ToolCallRefusal(
                ToolCallRefusalKind.InvalidArguments,
                BuildMissingParameterDirective(context.Function.Name, TryExtractMissingParameterName(ex.Message)!));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException
            && ToolArgumentConversion.FindUnconvertible(context.Function, context.Arguments) is { Count: > 0 })
        {
            var mismatches = ToolArgumentConversion.FindUnconvertible(context.Function, context.Arguments);
            return new ToolCallRefusal(
                ToolCallRefusalKind.InvalidArguments,
                BuildUnconvertibleDirective(context.Function.Name, mismatches));
        }
    }

    /// <summary>
    /// Procedural recovery directive for the "required parameter missing" case.
    /// Numbered steps + an explicit "do NOT retry with empty arguments" clause +
    /// two named escape hatches. Optimized for small instruction-tuned models that
    /// respond better to procedures than to stack-trace fragments.
    /// </summary>
    private static string BuildMissingParameterDirective(string toolName, string paramName) =>
        $"Tool '{toolName}' rejected the call because required parameter '{paramName}' was not provided.\n" +
        "\n" +
        "To recover:\n" +
        $"1. Look at the user's most recent message and any earlier context for the value of '{paramName}'. " +
        $"If you find it, repeat the call to '{toolName}' with '{paramName}' set to that value.\n" +
        $"2. If '{paramName}' is genuinely unknown, do NOT call '{toolName}' again with empty arguments. " +
        $"Either ask the user to provide '{paramName}', or pick a different tool that fits the user's intent.\n" +
        "\n" +
        $"Do NOT retry '{toolName}' with the same empty arguments — that will fail again the same way.";

    /// <summary>Recovery directive for values that do not convert to their parameters' types.</summary>
    private static string BuildUnconvertibleDirective(string toolName, IReadOnlyList<ToolArgumentMismatch> mismatches) =>
        $"Tool '{toolName}' rejected the call because it cannot take the value given for " +
        $"{string.Join(", ", mismatches.Select(m => $"'{m.Name}' ({m.Type})"))}. " +
        $"Repeat the call to '{toolName}' with values of the types its schema declares. " +
        "If you cannot determine a value, ask the user instead of retrying with the same arguments.";

    /// <summary>
    /// Attempts to extract the parameter name from M.E.AI's marshaller error message.
    /// Format: "The arguments dictionary is missing a value for the required parameter 'X'."
    /// </summary>
    private static string? TryExtractMissingParameterName(string message)
    {
        const string Marker = "required parameter '";
        var start = message.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += Marker.Length;
        var end = message.IndexOf('\'', start);
        if (end <= start)
        {
            return null;
        }

        return message[start..end];
    }
}
