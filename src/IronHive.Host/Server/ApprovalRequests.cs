using IronHive.Agent.Mode;
using IronHive.Host.Protocol;

namespace IronHive.Host.Server;

/// <summary>Answers <see cref="ListApprovalsRequest"/> and <see cref="ForgetApprovalsRequest"/>, for both runners.</summary>
internal static class ApprovalRequests
{
    public static ServerEvent Answer(ServerRequest request, ApprovalMemory? approvals)
    {
        var id = request is ForgetApprovalsRequest given ? given.Id : (request as ListApprovalsRequest)?.Id;
        if (approvals is not { } memory)
        {
            return new ErrorEvent("This server remembers no approvals.") { Code = ErrorCodes.NotSupported, Id = id };
        }

        if (request is ForgetApprovalsRequest forget)
        {
            if (forget.Keys is null)
            {
                memory.Clear();
            }
            else
            {
                foreach (var key in forget.Keys)
                {
                    memory.Forget(key);
                }
            }
        }

        return new ApprovalListEvent(id, [.. memory.List().Select(a => new RememberedApprovalItem(a.Key, a.Label, a.At))]);
    }
}
