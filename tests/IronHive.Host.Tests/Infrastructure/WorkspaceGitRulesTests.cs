using AwesomeAssertions;
using IronHive.Agent.Permissions;
using IronHive.Cli.Infrastructure;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// Under <c>--no-workspace-config</c> a shell rule that allows a <c>git</c> command asks instead: a plain <c>git status</c>
/// starts programs a copied <c>.git</c> folder names (an fsmonitor hook, a clean filter), so the folder would still decide
/// what runs. Each fact has a twin without the switch, where the rule stays an allow.
/// </summary>
public sealed class WorkspaceGitRulesTests
{
    private static PermissionResult EvaluateGitStatus(WorkspaceConfigPolicy policy, PermissionConfig config)
    {
        policy.AskBeforeGit(config);
        return new PermissionEvaluator(config).EvaluateBash("git status");
    }

    [Fact]
    public void WithoutTheSwitch_TheDefaultGitStatusRuleAllows_PositiveControl() =>
        EvaluateGitStatus(WorkspaceConfigPolicy.ReadWorkingFolder, PermissionConfig.CreateDefault())
            .Action.Should().Be(PermissionAction.Allow);

    [Fact]
    public void WithTheSwitch_TheDefaultGitStatusRuleAsks() =>
        EvaluateGitStatus(WorkspaceConfigPolicy.SkipWorkingFolder, PermissionConfig.CreateDefault())
            .Action.Should().Be(PermissionAction.Ask);

    [Fact]
    public void WithTheSwitch_TheRestrictiveGitStatusRuleAsksToo() =>
        EvaluateGitStatus(WorkspaceConfigPolicy.SkipWorkingFolder, PermissionConfig.CreateRestrictive())
            .Action.Should().Be(PermissionAction.Ask);

    [Theory]
    [InlineData("git")]
    [InlineData("git *")]
    [InlineData("git*")]
    [InlineData("git log *")]
    [InlineData("  git status")]
    public void WithTheSwitch_AnAllowRuleThatNamesGitAsks(string pattern)
    {
        var config = new PermissionConfig { Bash = [new() { Pattern = pattern, Action = PermissionAction.Allow }] };

        WorkspaceConfigPolicy.SkipWorkingFolder.AskBeforeGit(config);

        config.Bash.Single().Action.Should().Be(PermissionAction.Ask);
    }

    [Theory]
    [InlineData("gitk")]
    [InlineData("github-cli *")]
    [InlineData("legit status")]
    [InlineData("dotnet build")]
    public void WithTheSwitch_AnAllowRuleForAnotherProgramStays(string pattern)
    {
        var config = new PermissionConfig { Bash = [new() { Pattern = pattern, Action = PermissionAction.Allow }] };

        WorkspaceConfigPolicy.SkipWorkingFolder.AskBeforeGit(config);

        config.Bash.Single().Action.Should().Be(PermissionAction.Allow);
    }

    [Fact]
    public void WithTheSwitch_ADenyRuleForGitStaysADeny()
    {
        var config = new PermissionConfig { Bash = [new() { Pattern = "git push *", Action = PermissionAction.Deny, Priority = 100 }] };

        WorkspaceConfigPolicy.SkipWorkingFolder.AskBeforeGit(config);

        config.Bash.Single().Action.Should().Be(PermissionAction.Deny);
    }

    [Fact]
    public void TheNotice_SaysGitRulesAsk_AndTheAutoCommitWarningNamesTheFolderGitConfiguration()
    {
        WorkspaceConfigPolicy.Notice.Should().Contain("git");
        WorkspaceConfigPolicy.AutoCommitWarning.Should().Contain("--auto-commit").And.Contain(".git configuration");
    }
}
