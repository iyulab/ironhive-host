using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;

namespace IronHive.Host.Server;

/// <summary>
/// The protocol spellings of the loop's stop reasons and tool refusals, as <see cref="AgentResponseMapper"/> sends them: a
/// host that builds its own events uses these instead of a copy of the switch.
/// </summary>
public static class TurnWireNames
{
    /// <summary>The protocol spelling of a stop reason (snake_case, stable across renames of the enum).</summary>
    public static string Of(TurnStopReason reason) => reason switch
    {
        TurnStopReason.Completed => StopReasons.Completed,
        TurnStopReason.OutputLimit => StopReasons.OutputLimit,
        TurnStopReason.ContentFilter => StopReasons.ContentFilter,
        TurnStopReason.ToolTerminated => StopReasons.ToolTerminated,
        TurnStopReason.AwaitingHostTools => StopReasons.AwaitingHostTools,
        TurnStopReason.StepLimit => StopReasons.StepLimit,
        TurnStopReason.WrappedUp => StopReasons.WrappedUp,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "A stop reason without a wire name."),
    };

    /// <summary>The protocol spelling of a tool refusal (<see cref="ToolRefusalCodes"/>).</summary>
    public static string Of(ToolCallRefusalKind kind) => kind switch
    {
        ToolCallRefusalKind.Denied => ToolRefusalCodes.Denied,
        ToolCallRefusalKind.ApprovalUnavailable => ToolRefusalCodes.ApprovalUnavailable,
        ToolCallRefusalKind.Rejected => ToolRefusalCodes.Rejected,
        ToolCallRefusalKind.ResultWithheld => ToolRefusalCodes.ResultWithheld,
        ToolCallRefusalKind.InvalidArguments => ToolRefusalCodes.InvalidArguments,
        ToolCallRefusalKind.RepeatedCall => ToolRefusalCodes.RepeatedCall,
        ToolCallRefusalKind.RepeatedError => ToolRefusalCodes.RepeatedError,
        ToolCallRefusalKind.RepeatedResult => ToolRefusalCodes.RepeatedResult,
        ToolCallRefusalKind.TimedOut => ToolRefusalCodes.TimedOut,
        ToolCallRefusalKind.AwaitingApproval => ToolRefusalCodes.AwaitingApproval,
        ToolCallRefusalKind.UnknownTool => ToolRefusalCodes.UnknownTool,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A tool refusal without a wire name."),
    };
}
