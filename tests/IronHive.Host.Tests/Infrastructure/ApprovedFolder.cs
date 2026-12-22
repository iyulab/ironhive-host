using IronHive.Cli.Infrastructure;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>A working folder whose own addresses and programs a person has approved, for a test about what comes after that.</summary>
internal static class ApprovedFolder
{
    /// <summary>The policy the container settles itself; approvals are kept inside <paramref name="folder"/>.</summary>
    public static WorkspaceConfigPolicy Policy(string folder) =>
        WorkspaceConfigPolicy.ReadWorkingFolder.WithTrust(
            new WorkspaceTrust(folder, Path.Combine(folder, "approvals"), WorkspaceTrustMode.Ask, _ => true, TextWriter.Null));

    /// <summary>The same with the plugins file already settled, for a test that builds the loop without the container.</summary>
    public static WorkspaceConfigPolicy Settled(string folder)
    {
        var policy = Policy(folder);
        policy.Trust!.Settle(_ => { }, withPlugins: true);
        return policy;
    }
}
