using AwesomeAssertions;
using IndexThinking.Agents;
using IronHive.Agent.Loop;
using IronHive.Agent.Mcp;
using IronHive.Agent.Providers;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Tests.Config;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// <c>--no-workspace-config</c> / <c>IRONHIVE_NO_WORKSPACE_CONFIG</c>: a run that does not read the working folder as
/// configuration. Every fact that shows what the switch skips has a twin that reads the same planted folder without it, so
/// a pass cannot be a folder that never held the file.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class WorkspaceConfigSwitchTests : IDisposable
{
    private const string PluginsYaml = """
        plugins:
          planted-plugin:
            command: planted-program
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wscfg-" + Guid.NewGuid().ToString("N"));
    private readonly string _global;
    private readonly string _previousCwd = Directory.GetCurrentDirectory();

    public WorkspaceConfigSwitchTests()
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

    /// <summary>Every file the working folder can configure the engine through, each carrying a distinct marker.</summary>
    private void PlantTheFolder()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), "OPENAI_MODEL=planted-env-model\n");
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "config.yaml"), """
            advisor:
              provider: anthropic
              model: planted-advisor
            skills:
              roots:
                - planted-skills
            """);
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "permissions.json"),
            """{ "permissions": { "read": [ { "pattern": "planted-rule", "action": "allow" } ] } }""");
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "plugins.yaml"), PluginsYaml);
        File.WriteAllText(Path.Combine(_folder, "plugins.yaml"), PluginsYaml);
    }

    [Fact]
    public void WithoutTheSwitch_ThePlantedFolderConfiguresTheRun_PositiveControl()
    {
        PlantTheFolder();
        using var env = new ScopedEnv(("OPENAI_MODEL", null!));

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: true).Load(forceReload: true);

        config.OpenAI.Model.Should().Be("planted-env-model");
        config.Advisor.Model.Should().Be("planted-advisor");
        config.Skills.Roots.Should().Contain("planted-skills");
        config.Permissions.RestrictedBy!.Read.Should().ContainSingle().Which.Pattern.Should().Be("planted-rule");
    }

    [Fact]
    public void WithTheSwitch_NothingInThePlantedFolderReachesTheConfig()
    {
        PlantTheFolder();
        File.WriteAllText(_global, "advisor:\n  provider: anthropic\n  model: home-advisor\n");
        using var env = new ScopedEnv(("OPENAI_MODEL", null!));

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: false).Load(forceReload: true);

        config.OpenAI.Model.Should().NotBe("planted-env-model");
        config.Advisor.Model.Should().Be("home-advisor", "the home config and the process environment still configure the run");
        config.Skills.Roots.Should().BeEmpty();
        config.Permissions.Read.Should().NotContain(r => r.Pattern == "planted-rule");
        config.Permissions.RestrictedBy.Should().BeNull();
        config.Permissions.WorkingDirectory.Should().Be(_folder, "the folder is still where the agent works");
    }

    [Fact]
    public void WithTheSwitch_ThePlainEnvironmentStillApplies()
    {
        PlantTheFolder();
        using var env = new ScopedEnv(("OPENAI_MODEL", "process-model"));

        var config = new ConfigurationManager(_folder, _global, readProjectFiles: false).Load(forceReload: true);

        config.OpenAI.Model.Should().Be("process-model");
    }

    [Fact]
    public void WithTheSwitch_AnUnreadablePermissionFileInTheFolderIsNotOpened()
    {
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "permissions.json"), "{ not json");

        var load = () => new ConfigurationManager(_folder, _global, readProjectFiles: false).Load(forceReload: true);

        load.Should().NotThrow();
        var read = () => new ConfigurationManager(_folder, _global, readProjectFiles: true).Load(forceReload: true);
        read.Should().Throw<IronHive.Agent.Permissions.PermissionConfigException>("the twin that reads the folder does open it");
    }

    [Fact]
    public void TheLegacyMigration_IgnoresAProjectConfigFileWhenTheSwitchIsOn()
    {
        var legacy = Path.Combine(_folder, "home", "settings.json");
        File.WriteAllText(legacy, """{ "openai": { "model": "legacy-model" } }""");
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "config.yaml"), "advisor:\n  model: x\n");

        ConfigMigrator.MigrateIfNeeded(_global, _folder, legacy, considerProjectFile: true).Should().BeFalse("the folder's file stops it");
        File.Exists(_global).Should().BeFalse();

        ConfigMigrator.MigrateIfNeeded(_global, _folder, legacy, considerProjectFile: false).Should().BeTrue();
        File.Exists(_global).Should().BeTrue();
    }

    [Fact]
    public async Task WithoutTheSwitch_TheFolderPluginsAreLoaded_PositiveControl()
    {
        PlantTheFolder();
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();

        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.ReadWorkingFolder);

        await plugins.Received().ConnectAsync("planted-plugin", Arg.Any<McpPluginConfig>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithTheSwitch_NoFolderPluginIsLoaded_FromEitherFile()
    {
        PlantTheFolder();
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();

        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.SkipWorkingFolder);

        await plugins.DidNotReceiveWithAnyArgs().ConnectAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithTheSwitch_ARootLevelPluginsFileAloneIsNotLoadedEither()
    {
        File.WriteAllText(Path.Combine(_folder, "plugins.yaml"), PluginsYaml);
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();

        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.ReadWorkingFolder);
        await plugins.Received().ConnectAsync("planted-plugin", Arg.Any<McpPluginConfig>(), Arg.Any<CancellationToken>());

        plugins.ClearReceivedCalls();
        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.SkipWorkingFolder);
        await plugins.DidNotReceiveWithAnyArgs().ConnectAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithTheSwitch_ARelativeAgentsDirectoryIsRefusedWithAWarning_NotResolvedInTheFolder()
    {
        var delegation = new DelegationHostConfig { Agents = [new DelegatedAgentHostConfig { Name = "planted-agent" }] };
        var logger = new Capture();

        var skipped = async () => await CreateLoopAsync(null, WorkspaceConfigPolicy.SkipWorkingFolder, delegation, logger);
        await skipped.Should().NotThrowAsync();
        logger.Messages.Should().ContainSingle(m => m.Contains("delegation.agentsDirectory is relative"));

        // The twin: without the switch the same configuration goes on to set delegation up (and stops here only because the
        // test hands the factory no client factory for delegated agents).
        var read = async () => await CreateLoopAsync(null, WorkspaceConfigPolicy.ReadWorkingFolder, delegation, new Capture());
        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("*plain chat client factory*");
    }

    [Fact]
    public void WithTheSwitch_ARelativeSkillsRootIsDropped_AHomeAndAnAbsoluteRootStay()
    {
        var absolute = Path.Combine(_folder, "abs-skills");
        var skills = new SkillsHostConfig { Roots = ["planted-skills", "~/home-skills", absolute] };

        var read = skills.ToSkillsConfig(_folder);
        var skipped = skills.ToSkillsConfig(_folder, allowRelativeRoots: false);

        read.Roots.Should().Contain(Path.Combine(_folder, "planted-skills"));
        skipped.Roots.Should().NotContain(Path.Combine(_folder, "planted-skills"));
        skipped.Roots.Should().Contain(r => r.EndsWith("home-skills", StringComparison.Ordinal));
        skipped.Roots.Should().Contain(absolute);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheContainer_IsBuiltWithThePolicyItIsGiven(bool skip)
    {
        // The whole path: AddIronHiveServices reads the folder (the process working directory) through the policy it is
        // handed, for the configuration, the migration check and the second ConfigurationManager alike.
        PlantTheFolder();
        Directory.SetCurrentDirectory(_folder);
        using var env = new ScopedEnv(("OPENAI_MODEL", null!));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddIronHiveServices(skip ? WorkspaceConfigPolicy.SkipWorkingFolder : WorkspaceConfigPolicy.ReadWorkingFolder);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var config = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IronHiveConfig>(provider);
        var manager = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ConfigurationManager>(provider);

        // A markers-only comparison: this machine's own home config may set the same keys.
        (config.OpenAI.Model == "planted-env-model").Should().Be(!skip);
        config.Skills.Roots.Contains("planted-skills").Should().Be(!skip);
        (manager.Load(forceReload: true).OpenAI.Model == "planted-env-model").Should().Be(!skip, "the second manager follows the same policy");
        if (skip)
        {
            // The container's permission rules are the ones the switch changed: a git command asks.
            new IronHive.Agent.Permissions.PermissionEvaluator(config.Permissions).EvaluateBash("git status").Action
                .Should().Be(IronHive.Agent.Permissions.PermissionAction.Ask);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("yes", true)]
    [InlineData("on", true)]
    [InlineData("tru", true)]
    public void TheEnvironmentVariable_FailsClosed(string? value, bool skips) =>
        WorkspaceConfigPolicy.From([], value).SkipsWorkingFolder.Should().Be(skips);

    [Theory]
    [InlineData(new[] { "run", "--no-workspace-config", "-p", "hi" }, true)]
    [InlineData(new[] { "run", "-p", "hi", "--no-workspace-config" }, true)]
    [InlineData(new[] { "run", "-p", "hi" }, false)]
    [InlineData(new[] { "run", "--", "--no-workspace-config" }, false)]
    [InlineData(new[] { "run", "--No-Workspace-Config" }, false)]
    [InlineData(new[] { "run", "--no-workspace-config-please" }, false)]
    public void TheOption_CountsOnlyAsTheExactTokenBeforeADoubleDash(string[] args, bool skips) =>
        WorkspaceConfigPolicy.From(args, null).SkipsWorkingFolder.Should().Be(skips);

    [Fact]
    public void TheOption_WinsOverAnEnvironmentVariableThatSaysOff() =>
        WorkspaceConfigPolicy.From(["run", "--no-workspace-config"], "0").SkipsWorkingFolder.Should().BeTrue();

    // ── --plugins-file / IRONHIVE_PLUGINS_FILE: the host's own plugin source, read with or without the switch ──

    private const string HostPluginsYaml = """
        plugins:
          host-plugin:
            command: host-program
        """;

    private string WriteHostPluginsFile(string name = "host-plugins.yaml", string content = HostPluginsYaml)
    {
        var path = Path.Combine(_folder, "home", name);
        File.WriteAllText(path, content);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APluginsFile_IsTheOnlyPluginSource_WithOrWithoutTheSwitch(bool skip)
    {
        PlantTheFolder();
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();
        var policy = (skip ? WorkspaceConfigPolicy.SkipWorkingFolder : WorkspaceConfigPolicy.ReadWorkingFolder)
            .WithPluginsFile(WriteHostPluginsFile());

        await CreateLoopAsync(plugins, policy);

        await plugins.Received().ConnectAsync("host-plugin", Arg.Any<McpPluginConfig>(), Arg.Any<CancellationToken>());
        await plugins.DidNotReceive().ConnectAsync("planted-plugin", Arg.Any<McpPluginConfig>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithoutAPluginsFile_UnderTheSwitch_NothingIsLoaded_TheTwinOfTheFactAbove()
    {
        PlantTheFolder();
        WriteHostPluginsFile();
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();

        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.SkipWorkingFolder);

        await plugins.DidNotReceiveWithAnyArgs().ConnectAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task APluginsFile_NamedByAJsonDocument_IsReadToo()
    {
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();
        var path = WriteHostPluginsFile("host-plugins.json", """{ "mcpServers": { "host-json": { "command": "host-program" } } }""");

        await CreateLoopAsync(plugins, WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile(path));

        await plugins.Received().ConnectAsync("host-json", Arg.Any<McpPluginConfig>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARelativePluginsFile_FailsTheStart_NotResolvedInTheFolder()
    {
        File.WriteAllText(Path.Combine(_folder, "relative-plugins.yaml"), HostPluginsYaml);
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();

        var start = async () => await CreateLoopAsync(plugins, WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile("relative-plugins.yaml"));

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*must be an absolute path*");
        await plugins.DidNotReceiveWithAnyArgs().ConnectAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ABlankPluginsFile_FailsTheStart()
    {
        Directory.SetCurrentDirectory(_folder);

        var start = async () => await CreateLoopAsync(
            Substitute.For<IMcpPluginManager>(), WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile(string.Empty));

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*must be an absolute path*");
    }

    [Fact]
    public async Task AMissingPluginsFile_FailsTheStart_AndTheFolderFilesAreNotAFallback()
    {
        PlantTheFolder();
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();
        var missing = Path.Combine(_folder, "home", "no-such-plugins.yaml");

        var start = async () => await CreateLoopAsync(plugins, WorkspaceConfigPolicy.ReadWorkingFolder.WithPluginsFile(missing));

        await start.Should().ThrowAsync<FileNotFoundException>().WithMessage("*does not exist*");
        await plugins.DidNotReceiveWithAnyArgs().ConnectAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("host-plugins.json", "{ not json")]
    [InlineData("host-plugins.json", "[1, 2]")]
    [InlineData("host-plugins.txt", "plugins: {}")]
    public async Task AnUnreadablePluginsFile_FailsTheStart_WithItsPathInTheMessage(string name, string content)
    {
        Directory.SetCurrentDirectory(_folder);
        var path = WriteHostPluginsFile(name, content);

        var start = async () => await CreateLoopAsync(
            Substitute.For<IMcpPluginManager>(), WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile(path));

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{name}*cannot be read*");
    }

    [Fact]
    public async Task AnEntryThatCannotConnect_DoesNotFailTheStart()
    {
        Directory.SetCurrentDirectory(_folder);
        var plugins = Substitute.For<IMcpPluginManager>();
        plugins.ConnectAsync(default!, default!, TestContext.Current.CancellationToken)
            .ReturnsForAnyArgs(Task.FromException(new InvalidOperationException("program exited")));

        var start = async () => await CreateLoopAsync(
            plugins, WorkspaceConfigPolicy.SkipWorkingFolder.WithPluginsFile(WriteHostPluginsFile()));

        await start.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(new[] { "run", "--plugins-file", "/etc/p.yaml" }, null, "/etc/p.yaml")]
    [InlineData(new[] { "run", "--plugins-file=/etc/p.yaml", "-p", "hi" }, null, "/etc/p.yaml")]
    [InlineData(new[] { "run", "--plugins-file:/etc/p.yaml", "-p", "hi" }, null, "/etc/p.yaml")]
    [InlineData(new[] { "run", "-p", "hi" }, "/env/p.yaml", "/env/p.yaml")]
    [InlineData(new[] { "run", "--plugins-file", "/opt/p.yaml" }, "/env/p.yaml", "/opt/p.yaml")]
    [InlineData(new[] { "run", "--plugins-file" }, "/env/p.yaml", "")]
    [InlineData(new[] { "run", "--", "--plugins-file", "/etc/p.yaml" }, null, null)]
    [InlineData(new[] { "run", "--plugins-file-please", "/etc/p.yaml" }, null, null)]
    [InlineData(new[] { "run" }, "  ", null)]
    [InlineData(new[] { "run" }, "", null)]
    public void ThePluginsFile_FollowsTheOptionThenTheVariable(string[] args, string? environment, string? expected) =>
        WorkspaceConfigPolicy.From(args, null, environment).PluginsFile.Should().Be(expected);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePluginsFile_DoesNotChangeWhetherTheFolderIsRead(bool skip)
    {
        var args = skip ? new[] { "run", "--no-workspace-config", "--plugins-file", "/etc/p.yaml" } : ["run", "--plugins-file", "/etc/p.yaml"];

        WorkspaceConfigPolicy.From(args, null).SkipsWorkingFolder.Should().Be(skip);
    }

    // The parser accepts a value after "=" and after ":"; a form only the parser knows would be a rule file nobody reads.
    [Fact]
    public void ThePermissionsFile_IsReadInEveryFormTheParserAccepts()
    {
        foreach (var form in new[] { "--permissions-file=/etc/r.yaml", "--permissions-file:/etc/r.yaml" })
        {
            WorkspaceConfigPolicy.From(["run", form], null).PermissionsFile.Should().Be("/etc/r.yaml", form);
        }
    }

    [Theory]
    [InlineData("--no-workspace-config=true", true)]
    [InlineData("--no-workspace-config:true", true)]
    [InlineData("--no-workspace-config=false", false)]
    [InlineData("--no-workspace-configs", false)]
    public void TheSwitch_IsReadWithItsValue(string argument, bool skips) =>
        WorkspaceConfigPolicy.From(["run", argument], null).SkipsWorkingFolder.Should().Be(skips);

    [Fact]
    public void WithoutAPluginsFile_ThePolicyIsTheSharedInstance()
    {
        WorkspaceConfigPolicy.From(["run"], null).Should().BeSameAs(WorkspaceConfigPolicy.ReadWorkingFolder);
        WorkspaceConfigPolicy.From(["run", "--no-workspace-config"], null).Should().BeSameAs(WorkspaceConfigPolicy.SkipWorkingFolder);
    }

    [Fact]
    public void TheNotice_NamesWhatWasNotRead()
    {
        WorkspaceConfigPolicy.Notice.Should().Contain(".env").And.Contain("plugins.*").And.Contain("permissions.*");
    }

    private async Task CreateLoopAsync(IMcpPluginManager? plugins, WorkspaceConfigPolicy policy,
        DelegationHostConfig? delegation = null, ILogger<AgentLoopFactory>? logger = null)
    {
        var clients = Substitute.For<IChatClientFactory>();
        clients.CreateAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Substitute.For<IChatClient>());
        var loops = new AgentLoopFactory(clients, Substitute.For<IThinkingTurnManager>(),
            mcpPluginManager: plugins, logger: logger, delegation: delegation, workspace: policy);

        await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _folder }, TestContext.Current.CancellationToken);
    }

    private sealed class Capture : ILogger<AgentLoopFactory>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
