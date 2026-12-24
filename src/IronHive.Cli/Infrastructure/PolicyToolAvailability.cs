using IronHive.Agent.Context;
using IronHive.Agent.Permissions;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// What a tool search may reach, decided by the host's permission rules: a tool that a rule <b>by tool name</b> denies (a deny rule
/// in <c>permissions.tools</c>, or in <c>permissions.mcpTools</c> for an MCP tool) is withheld - never offered, and named as not
/// permitted here - instead of being offered a tool whose every call would be refused. Everything else is available, including
/// a tool whose verdict depends on the call (a shell command, a path, a file the rules close): the approval gate and the policy
/// decide those per call, with the arguments, exactly as for any tool. Only a rule that speaks about the name counts; the
/// config's default action does not.
/// </summary>
internal sealed class PolicyToolAvailability(IPermissionEvaluator evaluator, Func<string, bool>? isMcpTool = null) : IToolAvailability
{
    /// <inheritdoc />
    public ToolAvailability Check(AITool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var name = tool.Name;
        var byName = isMcpTool?.Invoke(name) == true || name.StartsWith("mcp__", StringComparison.Ordinal)
            ? evaluator.EvaluateMcpTool(name)
            : evaluator.EvaluateTool(name);
        return byName.MatchedRule is not null && byName.Action == PermissionAction.Deny
            ? ToolAvailability.Withheld("a permission rule of this host denies it")
            : ToolAvailability.Available;
    }
}
