using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using IronHive.Host.Session;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Hooks;

/// <summary>
/// The tool hooks as steps of the tool pipeline. Before a call the hooks speak first and the permission rules judge what they left -
/// the changed input, not the model's - so no hook lets through what the rules refuse. After a call they see what the tool answered.
/// </summary>
internal static class HookToolSteps
{
    /// <summary>
    /// The pipeline with the hooks around its approval gate; the same pipeline when no hook runs at a tool call. The gate has to be
    /// built on <see cref="Asking"/> for a hook to make a call ask.
    /// </summary>
    public static ToolInvocationPipeline Add(ToolInvocationPipeline pipeline, HookRunner hooks)
    {
        if (!hooks.Has(HookEvent.PreToolUse) && !hooks.Has(HookEvent.PostToolUse) && !hooks.Has(HookEvent.PostToolUseFailure))
        {
            return pipeline;
        }

        var steps = pipeline.InvocationMiddleware.ToList();
        var gate = steps.FindIndex(step => step is ApprovalGateMiddleware);
        if (gate < 0)
        {
            throw new InvalidOperationException("The tool hooks need the approval gate in the pipeline.");
        }

        steps.Insert(gate + 1, new AfterCall(hooks));
        steps.Insert(gate, new BeforeCall(hooks));
        return new ToolInvocationPipeline(steps, pipeline.ResultMiddleware, pipeline.Options);
    }

    /// <summary>The permission rules, asking a person where a hook wants one asked and the rules would allow the call.</summary>
    public static IToolCallPolicy Asking(IToolCallPolicy rules) => new AskingPolicy(rules);

    private static JsonObject FieldsOf(FunctionInvocationContext context, string name) => new()
    {
        ["tool_name"] = name,
        ["tool_input"] = HookContext.ToJson(new Dictionary<string, object?>(context.Arguments, StringComparer.Ordinal)),
        ["tool_use_id"] = context.CallContent?.CallId,
    };

    private sealed class BeforeCall(HookRunner hooks) : IToolInvocationMiddleware
    {
        public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, ToolInvocationNext next, CancellationToken cancellationToken)
        {
            // Set for every call, so that a call made inside an asked one (a delegated agent's) is not asked for it too.
            AskingPolicy.Reason.Value = null;
            if (context.Function is UnknownToolFunction || !hooks.Has(HookEvent.PreToolUse))
            {
                return await next(context, cancellationToken);
            }

            var names = await hooks.NamesOfAsync(context.Function.Name, cancellationToken);
            var verdict = await hooks.RunAsync(HookEvent.PreToolUse, names, FieldsOf(context, names[0]), cancellationToken);
            var said = HookContext.Block(HookEvent.PreToolUse, verdict.Contexts);
            if (verdict.EndTurn is { } end)
            {
                context.Terminate = true;
                hooks.Notice($"A hook ended the turn before {context.Function.Name} ran: {end}");
                return HookContext.After(new ToolCallRefusal(ToolCallRefusalKind.Denied, $"a hook ended the turn before the call ran: {end}"), said);
            }

            if (verdict.Block is { } reason)
            {
                return HookContext.After(new ToolCallRefusal(ToolCallRefusalKind.Denied, $"refused by a hook: {reason}"), said);
            }

            // A call that waited for a person carries what they approved, a hook's changes included: changed once more, something
            // else than that would run.
            if (verdict.UpdatedInput is { } input && !ApprovedCall.IsRunning(context))
            {
                // A new set: the present one is the dictionary of the model's own call, and a model that finds other arguments in
                // the conversation than it wrote takes them for its mistake and calls again.
                context.Arguments = new AIFunctionArguments(input.ToDictionary(
                    field => field.Key, field => (object?)JsonSerializer.SerializeToElement(field.Value), StringComparer.Ordinal))
                {
                    Services = context.Arguments.Services,
                    Context = context.Arguments.Context,
                };
            }

            AskingPolicy.Reason.Value = verdict.Ask;
            return HookContext.After(await next(context, cancellationToken), said);
        }
    }

    private sealed class AfterCall(HookRunner hooks) : IToolInvocationMiddleware
    {
        public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, ToolInvocationNext next, CancellationToken cancellationToken)
        {
            if (context.Function is UnknownToolFunction)
            {
                return await next(context, cancellationToken);
            }

            var clock = Stopwatch.StartNew();
            object? result;
            try
            {
                result = await next(context, cancellationToken);
            }
            catch (Exception ex) when (hooks.Has(HookEvent.PostToolUseFailure)
                && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                var block = await FailedAsync(context, ex.Message, clock.ElapsedMilliseconds, cancellationToken);
                if (block is null)
                {
                    throw;
                }

                // Still an exception: the loop reports the call as failed, and the model reads the message.
                throw new ToolFailedException($"{ex.Message}\n\n{block}", ex);
            }

            if (result is ToolCallRefusal refusal)
            {
                // Refused is not run. A tool stopped at its time limit did run, and failed.
                return refusal.Kind == ToolCallRefusalKind.TimedOut && hooks.Has(HookEvent.PostToolUseFailure)
                    ? HookContext.After(refusal, await FailedAsync(context, refusal.Reason, clock.ElapsedMilliseconds, cancellationToken))
                    : refusal;
            }

            if (!hooks.Has(HookEvent.PostToolUse))
            {
                return result;
            }

            var fields = await FieldsAsync(context, clock.ElapsedMilliseconds, cancellationToken);
            fields.Fields["tool_response"] = HookContext.ToJson(result);
            var verdict = await hooks.RunAsync(HookEvent.PostToolUse, fields.Names, fields.Fields, cancellationToken);
            if (verdict.UpdatedOutput is { } output)
            {
                result = output.GetValueKind() == JsonValueKind.String ? output.GetValue<string>() : JsonSerializer.SerializeToElement(output);
            }

            return HookContext.After(result, Said(HookEvent.PostToolUse, verdict, context));
        }

        private async Task<string?> FailedAsync(FunctionInvocationContext context, string error, long elapsed, CancellationToken cancellationToken)
        {
            var fields = await FieldsAsync(context, elapsed, cancellationToken);
            fields.Fields["error"] = error;
            var verdict = await hooks.RunAsync(HookEvent.PostToolUseFailure, fields.Names, fields.Fields, cancellationToken);
            return Said(HookEvent.PostToolUseFailure, verdict, context);
        }

        private async Task<(IReadOnlyList<string> Names, JsonObject Fields)> FieldsAsync(
            FunctionInvocationContext context, long elapsed, CancellationToken cancellationToken)
        {
            var names = await hooks.NamesOfAsync(context.Function.Name, cancellationToken);
            var fields = FieldsOf(context, names[0]);
            fields["duration_ms"] = elapsed;
            return (names, fields);
        }

        // The call was made: what a hook objects to is something the model is told, not something undone.
        private string? Said(HookEvent at, HookVerdict verdict, FunctionInvocationContext context)
        {
            if (verdict.EndTurn is { } end)
            {
                context.Terminate = true;
                hooks.Notice($"A hook ended the turn after {context.Function.Name}: {end}");
            }

            return HookContext.Block(at, verdict.Block is { } reason ? [reason, .. verdict.Contexts] : verdict.Contexts);
        }
    }

    private sealed class AskingPolicy(IToolCallPolicy rules) : IToolCallPolicy
    {
        public static readonly AsyncLocal<string?> Reason = new();

        public RiskAssessment Evaluate(string toolName, IDictionary<string, object?>? arguments)
        {
            var judged = rules.Evaluate(toolName, arguments);
            if (Reason.Value is not { } reason || judged.Verdict == Agent.Permissions.PermissionAction.Deny)
            {
                return judged;
            }

            return judged.RequiresApproval
                ? judged with { Reason = $"{judged.Reason}; a hook asks: {reason}" }
                : RiskAssessment.Risky(RiskLevel.Medium, $"A hook asks: {reason}", "Allow this operation?");
        }

        public bool RefusesEveryCall(string toolName) => rules.RefusesEveryCall(toolName);
    }
}
