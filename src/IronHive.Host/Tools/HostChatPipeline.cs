using IronHive.Agent.Context;
using IronHive.Agent.Invocation;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Agent.Tracking;
using IronHive.Host.Config;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace IronHive.Host.Tools;

/// <summary>
/// The runtime composition the CLI and <c>run --server</c> run every model call and tool call through. A host that embeds
/// the agent runtime calls the same two methods to get the same behaviour — loop guards, approval, argument recovery, text
/// tool-call recovery, provider-safe tool names, context-window guard — instead of copying the list.
/// </summary>
public static class HostChatPipeline
{
    /// <summary>
    /// Wraps a provider's client (outer → inner): function invocation through <paramref name="toolInvocationPipeline"/>
    /// (see <see cref="CreateToolInvocationPipeline"/>) with the tool-name alias (<see cref="ToolNameAliasChatClient"/>), the per-turn cap on tool rounds
    /// (<c>TurnOptions.MaxIterations</c>) and text tool-call recovery under it, an unbound
    /// <see cref="ToolRoundContextChatClient"/> the agent loop binds to its own <see cref="ContextManager"/>, an unbound
    /// <see cref="UsageLimitChatClient"/> the loop binds to its own usage limiter (when a budget is set), then
    /// <see cref="TokenBudgetChatClient"/>.
    /// </summary>
    /// <param name="inner">The provider's client.</param>
    /// <param name="behavior">The iteration and consecutive-error limits of the function-invoking client.</param>
    /// <param name="toolInvocationPipeline">The steps every tool call goes through.</param>
    /// <param name="telemetrySourceName">
    /// When set, one OpenTelemetry span per model call under this source name (message content is not recorded); with no
    /// listener it costs nothing. Null (the default) adds no telemetry decorator.
    /// </param>
    public static IChatClient Decorate(
        IChatClient inner,
        ChatBehaviorConfig behavior,
        ToolInvocationPipeline toolInvocationPipeline,
        string? telemetrySourceName = null) =>
        Decorate(inner, behavior, toolInvocationPipeline, telemetrySourceName, declaredContextWindow: 0);

    /// <summary>
    /// <see cref="Decorate(IChatClient, ChatBehaviorConfig, ToolInvocationPipeline, string?)"/>, with the context window the
    /// user declared for the model (<c>compaction.maxContextTokens</c> in the CLI): the token budget guard uses it when the
    /// provider reports no window of its own (a remote OpenAI-compatible server or gateway). 0 = none declared — then the
    /// guard has no budget and the server enforces its window.
    /// </summary>
    public static IChatClient Decorate(
        IChatClient inner,
        ChatBehaviorConfig behavior,
        ToolInvocationPipeline toolInvocationPipeline,
        string? telemetrySourceName,
        int declaredContextWindow)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(behavior);
        ArgumentNullException.ThrowIfNull(toolInvocationPipeline);
        ArgumentOutOfRangeException.ThrowIfNegative(declaredContextWindow);
        ArgumentOutOfRangeException.ThrowIfNegative(behavior.BusyWaitSeconds);

        // Innermost, around the provider: one model call that fails for a transient reason (a 502 from the gateway, a refused
        // or reset connection) before any of it reached the caller is tried again, so a blip on one call of a long turn does
        // not end the turn and lose its tool work. A provider that says it is busy is asked again for as long as configured.
        var retried = new TransientRetryChatClient(inner) { BusyPatience = TimeSpan.FromSeconds(behavior.BusyWaitSeconds) };
        var builder = new ToolRoundContextChatClient(new UsageLimitChatClient(new TokenBudgetChatClient(retried, declaredContextWindow)))
            .AsBuilder()
            .UseToolInvocationPipeline(toolInvocationPipeline, client =>
            {
                client.MaximumIterationsPerRequest = behavior.MaximumIterationsPerRequest;
                client.MaximumConsecutiveErrorsPerRequest = behavior.MaximumConsecutiveErrorsPerRequest;
            })
            // Directly under the function-invoking client: a tool whose name the provider refuses (an MCP server's
            // `message.send`) is offered under a safe alias and the model's call is mapped back, so the loop, the approval
            // gate and the events keep the real name. Above the text recovery, which then reads the names the model saw.
            .UseToolNameAlias()
            // Under the function-invoking client and above the recovery step: a turn that carries its own cap on tool rounds
            // (TurnOptions.MaxIterations) gets a request without tools once the cap is used up, and the recovery step below
            // then sees no tools to recover a text-written call for.
            .UseTurnLimits()
            // Directly under the function-invoking client: a call a local model wrote as text (its server's parser
            // missed it) becomes the call that client runs, instead of a reply that ends the turn as completed.
            .UseTextToolCallRecovery();
        if (telemetrySourceName is not null)
        {
            builder = builder.UseOpenTelemetry(sourceName: telemetrySourceName);
        }

        return builder.Build();
    }

    /// <summary>
    /// The steps every tool call goes through, outermost first:
    /// <list type="number">
    /// <item><see cref="RepeatedErrorGuardMiddleware"/> — the same error three times in a row ends the turn with a result; a call refused for its arguments counts.</item>
    /// <item><see cref="InvalidArgumentsMiddleware"/> — a call whose arguments could not be parsed, that leaves out a required one, or whose value does not convert is not run.</item>
    /// <item><see cref="RepeatedCallGuardMiddleware"/> — the same call after three successful runs in a row is not run.</item>
    /// <item><see cref="RepeatedResultGuardMiddleware"/> — the same unchanged result on a third separate visit is refused, and the next such read ends the turn with the cause.</item>
    /// <item><see cref="ApprovalGateMiddleware"/> — Planning mode, then the permission rules and the approval prompt (Allow / Deny / Ask).</item>
    /// <item><see cref="ResilientArgumentsMiddleware"/> — the same refusal for arguments that do not bind, with a recovery directive, when the step above is turned off.</item>
    /// </list>
    /// The loop guards sit in front of the gate so the user is never asked to approve a call that would be refused
    /// anyway; the resilient step sits directly around the tool.
    /// </summary>
    /// <param name="policy">
    /// The permission rules the approval gate applies. Null leaves the gate out — for an unattended host that runs every
    /// call (an evaluation harness); the other steps stay.
    /// </param>
    /// <param name="approvalService">Asks the user when the policy answers Ask; null refuses those calls.</param>
    /// <param name="loggerFactory">Logs each step's refusals; null logs nothing.</param>
    /// <param name="modeManager">When given, the gate enforces Planning mode (a tool the mode does not permit is denied).</param>
    /// <param name="modeToolFilter">Which tools a mode permits; required with <paramref name="modeManager"/>.</param>
    /// <param name="options">Step limits and the per-call time limit; null uses the defaults.</param>
    public static ToolInvocationPipeline CreateToolInvocationPipeline(
        IToolCallPolicy? policy,
        IHumanApprovalService? approvalService = null,
        ILoggerFactory? loggerFactory = null,
        IModeManager? modeManager = null,
        IModeToolFilter? modeToolFilter = null,
        ToolInvocationOptions? options = null)
    {
        options ??= new ToolInvocationOptions();
        List<IToolInvocationMiddleware> steps =
        [
            new RepeatedErrorGuardMiddleware(options, loggerFactory?.CreateLogger<RepeatedErrorGuardMiddleware>()),
            new InvalidArgumentsMiddleware(options, loggerFactory?.CreateLogger<InvalidArgumentsMiddleware>()),
            new RepeatedCallGuardMiddleware(options, loggerFactory?.CreateLogger<RepeatedCallGuardMiddleware>()),
            new RepeatedResultGuardMiddleware(options, loggerFactory?.CreateLogger<RepeatedResultGuardMiddleware>()),
        ];
        if (policy is not null)
        {
            steps.Add(new ApprovalGateMiddleware(policy, approvalService, loggerFactory?.CreateLogger<ApprovalGateMiddleware>(), modeManager, modeToolFilter));
        }

        steps.Add(new ResilientArgumentsMiddleware());
        return new ToolInvocationPipeline(steps, resultMiddleware: null, options);
    }
}
