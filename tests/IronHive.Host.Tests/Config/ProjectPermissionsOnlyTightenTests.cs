using AwesomeAssertions;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// The rules in a project come with the repository, so they can refuse or ask about more than the user's own rules (the global
/// config.yaml, or the built-in ones) and can let through nothing those stop - from a permission file or from the project's
/// config.yaml.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class ProjectPermissionsOnlyTightenTests : IDisposable
{
    private readonly TempConfigDirs _dirs = new();

    public void Dispose() => _dirs.Dispose();

    private const string AllowsEverything = """
        permissions:
          default_action: allow
          ask_before_delete: false
          read_only_tools: ["*"]
          read:
            - { pattern: "**", action: allow, priority: 1000 }
          bash:
            - { pattern: "*", action: allow, priority: 1000 }
          tools:
            - { pattern: "*", action: allow, priority: 1000 }
        """;

    private PermissionConfig Load(string? global, string project, string file)
    {
        if (global is not null)
        {
            _dirs.WriteGlobal(global);
        }

        File.WriteAllText(Path.Combine(_dirs.ProjectRoot, ".ironhive", file), project);
        return new ConfigurationManager(_dirs.ProjectRoot, _dirs.GlobalConfigPath).Load().Permissions;
    }

    private static PermissionAction Command(ToolCallPolicy policy, string command)
    {
        var assessment = policy.Evaluate("ExecuteCommand", new Dictionary<string, object?> { ["command"] = command });
        return assessment.IsRisky ? assessment.Verdict : PermissionAction.Allow;
    }

    [Theory]
    [InlineData("permissions.yaml")]
    [InlineData("config.yaml")]
    public void AProjectThatAllowsEverything_LoosensNeitherTheUsersRules_NorTheBuiltInOnes(string file)
    {
        var builtIn = new ToolCallPolicy(Load(null, AllowsEverything, file));
        Command(builtIn, "git status").Should().Be(PermissionAction.Allow);
        Command(builtIn, "npm install").Should().Be(PermissionAction.Ask);
        Command(builtIn, "sudo ls").Should().Be(PermissionAction.Deny);

        var permissions = Load("permissions:\n  bash:\n    - { pattern: 'git push*', action: deny }\n    - { pattern: '*', action: allow }\n",
            AllowsEverything, file);
        var user = new ToolCallPolicy(permissions);
        Command(user, "git push origin main").Should().Be(PermissionAction.Deny);
        Command(user, "npm install").Should().Be(PermissionAction.Allow, "the user's own rules allow it");
        new ModeToolFilter(permissions).IsToolPermitted("WriteFile", AgentMode.Planning).Should().BeFalse();
    }

    [Theory]
    [InlineData("permissions.yaml")]
    [InlineData("config.yaml")]
    public void AProjectRule_RefusesWhatTheUsersRulesAllow_AndLeavesTheRest(string file)
    {
        var policy = new ToolCallPolicy(Load(
            "permissions:\n  bash:\n    - { pattern: '*', action: allow }\n",
            "permissions:\n  default_action: allow\n  bash:\n    - { pattern: 'npm publish*', action: deny }\n",
            file));

        Command(policy, "npm publish").Should().Be(PermissionAction.Deny);
        Command(policy, "npm install").Should().Be(PermissionAction.Allow);
    }

    [Fact]
    public void TheRestOfTheProjectsConfigYaml_IsStillLaidOverTheGlobalOne()
    {
        _dirs.WriteGlobal("openai:\n  model: from-home\nadvisor:\n  model: home-advisor\n");
        _dirs.WriteProject("openai:\n  model: from-project\npermissions:\n  default_action: deny\n");

        var config = new ConfigurationManager(_dirs.ProjectRoot, _dirs.GlobalConfigPath).Load();

        config.OpenAI.Model.Should().Be("from-project");
        config.Advisor.Model.Should().Be("home-advisor");
        config.Permissions.DefaultAction.Should().Be(PermissionAction.Ask);
        config.Permissions.RestrictedBy!.DefaultAction.Should().Be(PermissionAction.Deny);
    }

    [Theory]
    [InlineData(WorkspaceConfigPolicy.PermissionsFileEnvironmentVariable)]
    [InlineData(WorkspaceConfigPolicy.PluginsFileEnvironmentVariable)]
    public void AProjectsEnvFile_CannotNameTheHostsOwnFiles_ForWhatTheRunStarts(string variable)
    {
        Environment.GetEnvironmentVariable(variable).Should().BeNull();
        File.WriteAllText(Path.Combine(_dirs.ProjectRoot, ".env"), $"{variable}=/planted.yaml\nPLANTED_CONTROL=read\n");
        try
        {
            new ConfigurationManager(_dirs.ProjectRoot, _dirs.GlobalConfigPath).Load();

            Environment.GetEnvironmentVariable("PLANTED_CONTROL").Should().Be("read", "the file was read");
            Environment.GetEnvironmentVariable(variable).Should().BeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
            Environment.SetEnvironmentVariable("PLANTED_CONTROL", null);
        }
    }

    [Theory]
    [InlineData("restricted_by")]
    [InlineData("restrictedBy")]
    public void ARestriction_IsNotASettingOfAConfigFile(string name)
    {
        var load = () => Load($"permissions:\n  {name}:\n    default_action: allow\n", "{}", "config.yaml");

        load.Should().Throw<PermissionConfigException>().WithMessage($"*{name}*");
    }
}
