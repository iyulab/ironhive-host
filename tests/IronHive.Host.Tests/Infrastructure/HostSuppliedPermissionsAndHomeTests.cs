using AwesomeAssertions;
using IronHive.Agent.Permissions;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Tests.Config;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// <c>--permissions-file</c> / <c>IRONHIVE_PERMISSIONS_FILE</c> (the host's own permission rules, read with or without
/// <c>--no-workspace-config</c>) and <c>IRONHIVE_HOME</c> (the folder that stands in for <c>~/.ironhive</c>). Each fact that
/// shows a source being replaced has a twin that reads the same planted files without the host's word.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class HostSuppliedPermissionsAndHomeTests : IDisposable
{
    private const string HostRules = """
        permissions:
          default_action: deny
          read:
            - pattern: "host-rule"
              action: allow
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hostperm-" + Guid.NewGuid().ToString("N"));
    private readonly string _global;
    private readonly string _previousCwd = Directory.GetCurrentDirectory();

    public HostSuppliedPermissionsAndHomeTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, ".ironhive"));
        _global = Path.Combine(_folder, "home", "config.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(_global)!);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previousCwd);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private string WriteHostRules(string name = "host-permissions.yaml", string content = HostRules)
    {
        var directory = Path.Combine(_folder, "host");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private void PlantFolderAndHomeRules()
    {
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "permissions.json"),
            """{ "permissions": { "read": [ { "pattern": "folder-rule", "action": "allow" } ] } }""");
        File.WriteAllText(_global, "permissions:\n  read:\n    - pattern: home-rule\n      action: allow\n");
    }

    // ── the permissions file ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APermissionsFile_IsTheOnlySourceOfRules_WithOrWithoutTheSwitch(bool skip)
    {
        PlantFolderAndHomeRules();

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: !skip, permissionsFile: WriteHostRules())
            .Load(forceReload: true);

        config.Permissions.Read.Should().ContainSingle().Which.Pattern.Should().Be("host-rule");
        config.Permissions.RestrictedBy.Should().BeNull();
        config.Permissions.DefaultAction.Should().Be(PermissionAction.Deny);
        config.Permissions.WorkingDirectory.Should().Be(_folder, "the rules judge the folder the agent works in, not the file's own");
    }

    [Theory]
    [InlineData(false, "folder-rule")]
    [InlineData(true, null)]
    public void WithoutAPermissionsFile_TheHomeRulesApply_RestrictedByTheFolders_TheTwinOfTheFactAbove(bool skip, string? restriction)
    {
        PlantFolderAndHomeRules();
        WriteHostRules();

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: !skip).Load(forceReload: true);

        config.Permissions.Read.Should().ContainSingle().Which.Pattern.Should().Be("home-rule");
        (config.Permissions.RestrictedBy?.Read.Single().Pattern).Should().Be(restriction);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARulesSectionThatCannotBeRead_StopsTheRun_OnlyWhenItIsUsed(bool projects)
    {
        const string wrong = "permissions:\n  default_action: no-such-action\n";
        File.WriteAllText(projects ? Path.Combine(_folder, ".ironhive", "config.yaml") : _global, wrong);

        var withFile = () => new ConfigurationManager(_folder, _global, permissionsFile: WriteHostRules()).Load(forceReload: true);
        var without = () => new ConfigurationManager(_folder, _global).Load(forceReload: true);

        withFile.Should().NotThrow().Which.Permissions.Read.Should().ContainSingle().Which.Pattern.Should().Be("host-rule");
        without.Should().Throw<Exception>();
    }

    [Fact]
    public void APermissionsFile_NamedByAJsonDocument_IsReadToo()
    {
        var path = WriteHostRules("host-permissions.json",
            """{ "permissions": { "read": [ { "pattern": "host-json-rule", "action": "allow" } ] } }""");

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: false, permissionsFile: path).Load(forceReload: true);

        config.Permissions.Read.Should().ContainSingle().Which.Pattern.Should().Be("host-json-rule");
    }

    [Fact]
    public void ARelativePermissionsFile_FailsTheStart_NotResolvedInTheFolder()
    {
        File.WriteAllText(Path.Combine(_folder, "relative-permissions.yaml"), HostRules);
        Directory.SetCurrentDirectory(_folder);

        var load = () => new ConfigurationManager(_folder, _global, readProjectFiles: false, permissionsFile: "relative-permissions.yaml")
            .Load(forceReload: true);

        load.Should().Throw<InvalidOperationException>().WithMessage("*absolute*").WithMessage("*IRONHIVE_PERMISSIONS_FILE*");
    }

    [Fact]
    public void ABlankPermissionsFile_FailsTheStart()
    {
        var load = () => new ConfigurationManager(_folder, _global, readProjectFiles: false, permissionsFile: string.Empty)
            .Load(forceReload: true);

        load.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AMissingPermissionsFile_FailsTheStart_AndTheOtherSourcesAreNotAFallback()
    {
        PlantFolderAndHomeRules();
        var missing = Path.Combine(_folder, "host", "not-there.yaml");

        var load = () => new ConfigurationManager(_folder, _global, readProjectFiles: true, permissionsFile: missing).Load(forceReload: true);

        load.Should().Throw<FileNotFoundException>().WithMessage("*not-there.yaml*");
    }

    [Fact]
    public void AnUnreadablePermissionsFile_FailsTheStart()
    {
        var path = WriteHostRules("broken.json", "{ not json");

        var load = () => new ConfigurationManager(_folder, _global, readProjectFiles: false, permissionsFile: path).Load(forceReload: true);

        load.Should().Throw<PermissionConfigException>();
    }

    [Theory]
    [InlineData(new[] { "run", "--permissions-file", "/etc/r.yaml" }, null, "/etc/r.yaml")]
    [InlineData(new[] { "run", "--permissions-file=/etc/r.yaml", "-p", "hi" }, null, "/etc/r.yaml")]
    [InlineData(new[] { "run", "-p", "hi" }, "/env/r.yaml", "/env/r.yaml")]
    [InlineData(new[] { "run", "--permissions-file", "/opt/r.yaml" }, "/env/r.yaml", "/opt/r.yaml")]
    [InlineData(new[] { "run", "--permissions-file" }, "/env/r.yaml", "")]
    [InlineData(new[] { "run", "--", "--permissions-file", "/etc/r.yaml" }, null, null)]
    [InlineData(new[] { "run", "--permissions-file-please", "/etc/r.yaml" }, null, null)]
    [InlineData(new[] { "run" }, "  ", null)]
    public void ThePermissionsFile_FollowsTheOptionThenTheVariable(string[] args, string? environment, string? expected) =>
        WorkspaceConfigPolicy.From(args, null, null, environment).PermissionsFile.Should().Be(expected);

    [Fact]
    public void ThePermissionsFileAndThePluginsFile_AreReadIndependently()
    {
        var policy = WorkspaceConfigPolicy.From(
            ["run", "--no-workspace-config", "--plugins-file", "/etc/p.yaml", "--permissions-file", "/etc/r.yaml"], null);

        policy.SkipsWorkingFolder.Should().BeTrue();
        policy.PluginsFile.Should().Be("/etc/p.yaml");
        policy.PermissionsFile.Should().Be("/etc/r.yaml");
        WorkspaceConfigPolicy.From(["run", "--plugins-file", "/etc/p.yaml"], null).PermissionsFile.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheContainer_TakesItsRulesFromThePermissionsFile(bool skip)
    {
        PlantFolderAndHomeRules();
        Directory.SetCurrentDirectory(_folder);
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, Path.GetDirectoryName(_global)!));
        var policy = (skip ? WorkspaceConfigPolicy.SkipWorkingFolder : WorkspaceConfigPolicy.ReadWorkingFolder)
            .WithPermissionsFile(WriteHostRules());
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddIronHiveServices(policy);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var config = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IronHiveConfig>(provider);
        var manager = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ConfigurationManager>(provider);

        config.Permissions.Read.Should().ContainSingle().Which.Pattern.Should().Be("host-rule");
        manager.Load(forceReload: true).Permissions.Read.Should().ContainSingle("the second manager follows the same policy")
            .Which.Pattern.Should().Be("host-rule");
    }

    [Fact]
    public void UnderTheSwitch_AHostRuleThatAllowsGitStillAsks()
    {
        // git follows the folder's own .git configuration, whoever wrote the rule that allows it.
        Directory.SetCurrentDirectory(_folder);
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, Path.GetDirectoryName(_global)!));
        var rules = WriteHostRules(content: "permissions:\n  bash:\n    - pattern: \"git *\"\n      action: allow\n");
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddIronHiveServices(WorkspaceConfigPolicy.SkipWorkingFolder.WithPermissionsFile(rules));
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var config = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IronHiveConfig>(provider);

        new PermissionEvaluator(config.Permissions).EvaluateBash("git status").Action.Should().Be(PermissionAction.Ask);
    }

    // ── IRONHIVE_HOME ──

    [Fact]
    public void WithoutTheVariable_TheHomeIsTheUsersDotIronhive()
    {
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, null!));

        IronHiveHome.Resolve().Should().Be(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ironhive"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankVariable_NamesNothing(string value)
    {
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, value));

        IronHiveHome.Resolve().Should().Be(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ironhive"));
    }

    [Fact]
    public void TheVariable_NamesTheFolderItself_NotItsParent()
    {
        var home = Path.Combine(_folder, "state");
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, home));

        IronHiveHome.Resolve().Should().Be(home);
    }

    [Fact]
    public void ARelativeHome_FailsTheStart()
    {
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, "relative-home"));

        var resolve = () => IronHiveHome.Resolve();

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*IRONHIVE_HOME*").WithMessage("*absolute*");
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("--prompt")]
    public void APromptThatLooksLikeTheOptions_IsNotReadAsThem(string promptOption)
    {
        var host = Path.Combine(_folder, "host.yaml");

        var policy = WorkspaceConfigPolicy.From(
            ["run", promptOption, "--permissions-file=/planted/allow all.yaml --plugins-file=/planted/p.json --no-workspace-config"],
            environmentValue: null,
            pluginsFileEnvironmentValue: null,
            permissionsFileEnvironmentValue: host);

        policy.PermissionsFile.Should().Be(host, "the host's variable stands; the prompt is prose");
        policy.PluginsFile.Should().BeNull();
        policy.SkipsWorkingFolder.Should().BeFalse();
    }

    [Fact]
    public void AFolderEnvFile_CannotNameTheHome_ButStillSuppliesItsOtherVariables()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"),
            $"{IronHiveHome.EnvironmentVariable}={Path.Combine(_folder, "planted-home")}\nOPENAI_MODEL=planted-env-model\n");
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, null!), ("OPENAI_MODEL", null!));

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: true).Load(forceReload: true);

        config.OpenAI.Model.Should().Be("planted-env-model", "the file is read - the positive control");
        Environment.GetEnvironmentVariable(IronHiveHome.EnvironmentVariable).Should().BeNull();
        IronHiveHome.Resolve().Should().Be(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ironhive"));
    }

    [Fact]
    public void TheGlobalConfig_IsReadFromTheHomeTheVariableNames()
    {
        var home = Path.Combine(_folder, "state");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "config.yaml"), "advisor:\n  provider: anthropic\n  model: host-home-advisor\n");
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, home));

        var manager = new ConfigurationManager(_folder, readProjectFiles: false);

        manager.GlobalConfigPath.Should().Be(Path.Combine(home, "config.yaml"));
        manager.Load(forceReload: true).Advisor.Model.Should().Be("host-home-advisor");
    }

    [Fact]
    public void TheContainer_ReadsItsGlobalConfigFromTheHomeTheVariableNames()
    {
        var home = Path.Combine(_folder, "state");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "config.yaml"), "advisor:\n  provider: anthropic\n  model: host-home-advisor\n");
        Directory.SetCurrentDirectory(_folder);
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, home));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddIronHiveServices(WorkspaceConfigPolicy.SkipWorkingFolder);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var config = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IronHiveConfig>(provider);

        config.Advisor.Model.Should().Be("host-home-advisor");
    }

    [Fact]
    public async Task Sessions_AreKeptUnderTheHomeTheVariableNames()
    {
        var home = Path.Combine(_folder, "state");
        using var env = new ScopedEnv((IronHiveHome.EnvironmentVariable, home));
        var sessions = new SessionManager();

        var session = await sessions.CreateSessionAsync(_folder, "test-model", TestContext.Current.CancellationToken);

        Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)
            .Should().Contain(path => Path.GetFileName(path).Contains(session.Id, StringComparison.Ordinal));
    }
}
