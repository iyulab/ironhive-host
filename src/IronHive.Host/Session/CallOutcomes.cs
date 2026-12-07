using IronHive.Agent.Mode;
using IronHive.Host.Protocol;

namespace IronHive.Host.Session;

// What a refusal says about whether the call ran, in the words of CallOutcomeCodes
internal static class CallOutcomes
{
    public static string Of(ToolCallRefusalKind kind) => kind switch
    {
        ToolCallRefusalKind.Denied or ToolCallRefusalKind.ApprovalUnavailable or ToolCallRefusalKind.Rejected
            or ToolCallRefusalKind.InvalidArguments or ToolCallRefusalKind.RepeatedCall or ToolCallRefusalKind.UnknownTool
            or ToolCallRefusalKind.AwaitingApproval => CallOutcomeCodes.NotRun,
        ToolCallRefusalKind.ResultWithheld or ToolCallRefusalKind.RepeatedResult => CallOutcomeCodes.Finished,
        ToolCallRefusalKind.RepeatedError => CallOutcomeCodes.Failed,
        // TimedOut, and any kind added later: nothing says whether it acted
        _ => CallOutcomeCodes.Unconfirmed,
    };
}
