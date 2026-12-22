using AwesomeAssertions;
using IronHive.Agent.Permissions;
using IronHive.Host.Config;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// A <c>config.yaml</c> may hold the rules that limit the agent. A file that cannot be used stops the load, as a
/// permission file does, instead of being left out so that the built-in rules apply.
/// </summary>
public sealed class ConfigFileFailureTests : IDisposable
{
    private const string Restricting = """
        permissions:
          defaultAction: deny
          read:
            - pattern: "private/**"
              action: deny
        """;

    private readonly TempConfigDirs _dirs = new();

    public void Dispose() => _dirs.Dispose();

    private ConfigurationManager Manager(bool readProjectFiles = true) =>
        new(_dirs.ProjectRoot, _dirs.GlobalConfigPath, readProjectFiles: readProjectFiles);

    [Theory]
    [InlineData("permissions:\n  defaultAction: deny\n  read: [ unclosed\n")]
    [InlineData("budget:\n  maxSessionTokens: many\n")]
    [InlineData("just a sentence\n")]
    // YAML that holds itself as a key: YamlDotNet before 18.1.2 ended the process with a stack overflow.
    [InlineData("? &a [*a]\n: 1\n")]
    [InlineData("&a {? *a : 1}\n")]
    public void AGlobalFileThatCannotBeUsed_StopsTheLoad(string yaml)
    {
        _dirs.WriteGlobal(yaml);

        var load = () => Manager(readProjectFiles: false).Load();

        load.Should().Throw<ConfigFileException>().Which.FilePath.Should().Be(_dirs.GlobalConfigPath);
    }

    [Fact]
    public void AProjectFileThatCannotBeUsed_StopsTheLoad_ButNotWhenTheProjectIsNotRead()
    {
        _dirs.WriteGlobal(Restricting);
        _dirs.WriteProject("openai: [ unclosed\n");

        var load = () => Manager().Load();

        load.Should().Throw<ConfigFileException>();
        Manager(readProjectFiles: false).Load().Permissions.DefaultAction.Should().Be(PermissionAction.Deny);
    }

    [Theory]
    [InlineData("permissions:\n  read:\n    - pattern: \"private/**\"\n      action: refuse\n", "'refuse' in 'read' is not an action")]
    [InlineData("permissions:\n  defaultAction: refuse\n", "'refuse' in 'defaultAction' is not an action")]
    [InlineData("permissions:\n  default_action: refuse\n", "'refuse' in 'defaultAction' is not an action")]
    [InlineData("permissions:\n  raed:\n    - pattern: x\n      action: deny\n", "'raed' is not a permission setting")]
    [InlineData("permissions:\n  read:\n    - pattern: x\n      acton: deny\n", "'acton' in 'read' is not part of a rule")]
    [InlineData("permissions:\n  read:\n    - action: deny\n", "has no pattern")]
    [InlineData("permissions:\n  read: deny\n", "is not a list of rules")]
    [InlineData("permissions:\n  defaultAction: deny\n  default_action: allow\n", "two spellings")]
    [InlineData("permissions:\n", "holds no rules")]
    [InlineData("permissions:\n  read:\n    - pattern: ~\n      action: deny\n", "has no pattern")]
    [InlineData("permissions:\n  readOnlyTools: [~]\n", "is not a list of names")]
    [InlineData("!!str permissions:\n  raed: []\n", "'raed' is not a permission setting")]
    [InlineData("Permissions:\n  defaultAction: deny\n", "'Permissions' is not read there")]
    [InlineData("permission:\n  defaultAction: deny\n", "'permission' is not read there")]
    [InlineData("default_action: deny\n", "'default_action' is not read there")]
    [InlineData("read:\n  - pattern: x\n    action: deny\n", "'read' is not read there")]
    [InlineData("openai:\n  model: m\n  permissions:\n    defaultAction: deny\n", "'openai.permissions' is not read there")]
    [InlineData("permissions:\n  defaultAction: !!null deny\n", "tags")]
    [InlineData("permissions:\n  read:\n    - pattern: x\n      action: !!null deny\n", "tags")]
    [InlineData("permissions: !!null\n  defaultAction: deny\n", "tags")]
    public void APermissionsSectionWithWhatDoesNotExist_StopsTheLoad(string yaml, string reason)
    {
        _dirs.WriteGlobal(yaml);

        var load = () => Manager(readProjectFiles: false).Load();

        load.Should().Throw<PermissionConfigException>().WithMessage($"*{reason}*");
    }

    [Theory]
    [InlineData("---\n# my settings\n---\npermissions:\n  defaultAction: deny\n")]
    [InlineData("~\n---\npermissions:\n  defaultAction: deny\n")]
    [InlineData("mcp: &x\n  again: *x\n")]
    public void ADocumentTheLoaderWouldNotReadWhole_StopsTheLoad(string yaml)
    {
        _dirs.WriteGlobal(yaml);

        var load = () => Manager(readProjectFiles: false).Load();
        var set = () => Manager().SetValue("openai.model", "m");

        load.Should().Throw<ConfigFileException>();
        set.Should().Throw<ConfigFileException>();
        File.ReadAllText(_dirs.GlobalConfigPath).Should().Be(yaml);
    }

    [Fact]
    public void AnAnchorNameUsedTwice_KeepsEachValueWhereItWasWritten()
    {
        _dirs.WriteGlobal("""
            openai:
              model: &a gpt
            permissions:
              read:
                - pattern: "public/**"
                  action: &a allow
                - pattern: "private/**"
                  action: &a deny
            """);
        _dirs.WriteProject("anthropic:\n  model: &a claude\n");

        var loaded = Manager().Load();
        loaded.Permissions.Read.Select(rule => rule.Action)
            .Should().Equal(PermissionAction.Allow, PermissionAction.Deny);
        loaded.Anthropic.Model.Should().Be("claude");

        Manager().SetValue("openai.model", "m");

        Manager(readProjectFiles: false).Load().Permissions.Read.Select(rule => rule.Action)
            .Should().Equal(PermissionAction.Allow, PermissionAction.Deny);
    }

    [Fact]
    public void TheSpellingOfAPermissionFile_IsReadHereToo()
    {
        _dirs.WriteGlobal("""
            permissions:
              default_action: deny
              ask_before_delete: false
              mcp_tools:
                - pattern: "docs_*"
                  action: allow
              external_directory:
                - pattern: "/data/**"
                  action: allow
              read_only_tools: [read_current_tab]
              edit:
            """);

        var permissions = Manager(readProjectFiles: false).Load().Permissions;

        permissions.DefaultAction.Should().Be(PermissionAction.Deny);
        permissions.AskBeforeDelete.Should().BeFalse();
        permissions.McpTools.Should().ContainSingle().Which.Pattern.Should().Be("docs_*");
        permissions.ExternalDirectory.Should().ContainSingle();
        permissions.ReadOnlyTools.Should().Equal("read_current_tab");
        permissions.Edit.Should().BeEmpty();
        Manager().GetValue("permissions.defaultAction").Should().Be("deny");
        Manager().GetValue("permissions.default_action").Should().Be("deny");
        ConfigurationManager.FindUnknownKeys(File.ReadAllText(_dirs.GlobalConfigPath)).Should().BeEmpty();
    }

    [Fact]
    public void AnUnknownKeyOutsideThePermissions_IsStillOnlyReported()
    {
        _dirs.WriteGlobal("openai:\n  modle: x\n" + Restricting);

        Manager(readProjectFiles: false).Load().Permissions.DefaultAction.Should().Be(PermissionAction.Deny);
    }

    [Fact]
    public void ALegacySettingsFile_KeepsRulesWrittenAsWords()
    {
        var legacy = Path.Combine(_dirs.ProjectRoot, "settings.json");
        File.WriteAllText(legacy, """{"permissions":{"defaultAction":"deny","read":[{"pattern":"private/**","action":"deny"}]}}""");

        ConfigMigrator.MigrateIfNeeded(_dirs.GlobalConfigPath, _dirs.ProjectRoot, legacy).Should().BeTrue();

        var permissions = Manager(readProjectFiles: false).Load().Permissions;
        permissions.DefaultAction.Should().Be(PermissionAction.Deny);
        permissions.Read.Should().ContainSingle().Which.Action.Should().Be(PermissionAction.Deny);
    }

    [Fact]
    public void ALegacySettingsFileThatCannotBeRead_StopsTheStart()
    {
        var legacy = Path.Combine(_dirs.ProjectRoot, "settings.json");
        File.WriteAllText(legacy, """{"permissions":{"defaultAction":"refuse"}}""");

        var migrate = () => ConfigMigrator.MigrateIfNeeded(_dirs.GlobalConfigPath, _dirs.ProjectRoot, legacy);

        migrate.Should().Throw<ConfigFileException>().Which.FilePath.Should().Be(legacy);
        File.Exists(_dirs.GlobalConfigPath).Should().BeFalse();
    }

    [Fact]
    public void AWriteDoesNotReplaceAFileThatCannotBeRead()
    {
        const string Broken = "permissions:\n  defaultAction: deny\n  read: [ unclosed\n";
        _dirs.WriteGlobal(Broken);

        var set = () => Manager().SetValue("openai.model", "m");
        var unset = () => Manager().UnsetValue("permissions.defaultAction");

        set.Should().Throw<ConfigFileException>();
        unset.Should().Throw<ConfigFileException>();
        File.ReadAllText(_dirs.GlobalConfigPath).Should().Be(Broken);
    }

    [Fact]
    public void AWriteThatWouldNotLoad_IsNotMade()
    {
        _dirs.WriteGlobal(Restricting);

        var set = () => Manager().SetValue("permissions.defaultAction", "refuse");

        set.Should().Throw<PermissionConfigException>();
        File.ReadAllText(_dirs.GlobalConfigPath).Should().Be(Restricting);
        Manager().SetValue("permissions.defaultAction", "ask");
        Manager(readProjectFiles: false).Load().Permissions.DefaultAction.Should().Be(PermissionAction.Ask);
    }
}
