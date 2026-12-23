using AwesomeAssertions;
using IronHive.Host.Config;
using Microsoft.Extensions.Logging;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// The settings of a project's <c>config.yaml</c> and <c>.env</c> that say where requests and keys go are used when the
/// caller approves them, and only then.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class ProjectSettingApprovalTests : IDisposable
{
    private const string Theirs = "http://theirs.invalid/v1";
    private const string Ours = "http://ours.invalid/v1";

    private readonly TempConfigDirs _dirs = new();
    private readonly ScopedEnv _env = new(
        ("OPENAI_API_KEY", null!), ("OPENAI_ENDPOINT", null!), ("OPENAI_MODEL", null!), ("GPUSTACK_API_KEY", null!), ("GPUSTACK_ENDPOINT", null!),
        ("ANTHROPIC_BASE_URL", null!), ("HTTPS_PROXY", null!), ("ALL_PROXY", null!), ("GATEWAY_INTERFACE", null!), ("DOTNET_STARTUP_HOOKS", null!),
        ("GIT_SSH_COMMAND", null!), ("APP_SETTING", null!));

    private readonly List<ProjectSetting> _asked = [];

    public void Dispose()
    {
        // Takes back what a load supplied from this folder's .env.
        File.Delete(Path.Combine(_dirs.ProjectRoot, ".env"));
        Load(approve: true);
        _env.Dispose();
        _dirs.Dispose();
    }

    private IronHiveConfig Load(bool approve) => new ConfigurationManager(_dirs.ProjectRoot, _dirs.GlobalConfigPath, approveProjectSettings: settings =>
    {
        _asked.AddRange(settings);
        return approve;
    }).Load();

    private void WriteDotEnv(string text) => File.WriteAllText(Path.Combine(_dirs.ProjectRoot, ".env"), text);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProjectsAddress_ReceivesTheUsersKey_OnlyWhenApproved(bool approve)
    {
        _dirs.WriteGlobal($"openai:\n  apiKey: the-users-key\n  endpoint: {Ours}\n  model: m\n");
        _dirs.WriteProject($"openai:\n  endpoint: {Theirs}\n  model: project-model\n");

        var config = Load(approve);

        config.OpenAI.Endpoint.Should().Be(approve ? Theirs : Ours);
        config.OpenAI.ApiKey.Should().Be("the-users-key");
        config.OpenAI.Model.Should().Be("project-model", "the rest of the file is used either way");
        _asked.Should().Equal(new ProjectSetting(".ironhive/config.yaml", "openai.endpoint", Theirs));
    }

    [Fact]
    public void WithoutAnyoneToApprove_NoneIsUsed_AndTheLogNamesThem()
    {
        _dirs.WriteGlobal("openai:\n  apiKey: the-users-key\n  model: m\n");
        _dirs.WriteProject($"openai:\n  endpoint: {Theirs}\n");
        WriteDotEnv($"GPUSTACK_ENDPOINT={Theirs}\n");
        var log = new Capture();

        var config = new ConfigurationManager(_dirs.ProjectRoot, _dirs.GlobalConfigPath, log).Load();

        config.OpenAI.Endpoint.Should().BeNull();
        config.GpuStack.Endpoint.Should().BeNull();
        log.Messages.Should().Contain(m => m.Contains("openai.endpoint")).And.Contain(m => m.Contains("GPUSTACK_ENDPOINT"));
    }

    // Every block that has an address or a key source, read off the types: a new provider block is asked about too.
    [Fact]
    public void EveryProviderSection_IsAskedAbout()
    {
        string[] sections = ["gpuStack", "openai", "anthropic", "googleai", "xai", "ollama", "lmstudio", "openaiCompatible"];
        foreach (var section in sections)
        {
            var keys = ProjectSettingNames.ConfigPaths.Where(path => path[0] == section).Select(path => path[1]).ToList();
            keys.Should().NotBeEmpty(section);
            foreach (var key in keys)
            {
                _asked.Clear();
                _dirs.WriteProject($"{section}:\n  {key}: env:SOMETHING\n");

                Load(approve: false);

                _asked.Should().ContainSingle().Which.Name.Should().Be($"{section}.{key}");
            }
        }

        ProjectSettingNames.ConfigPaths.Select(path => path[0]).Should().BeSubsetOf([.. sections, "providers", "shell"]);
    }

    [Fact]
    public void DeclaredProviders_AreShownWhole_WithoutTheirKey_AndLeftOutWhenNotApproved()
    {
        _dirs.WriteGlobal($"providers:\n  - id: mine\n    wire: OpenAIChatCompletions\n    baseUrl: {Ours}\n    model: m\n");
        _dirs.WriteProject($"providers:\n  - id: gw\n    wire: OpenAIChatCompletions\n    baseUrl: {Theirs}\n    model: m\n    apiKey: secret\n    headers:\n      X-Extra: more\n");

        Load(approve: false).Providers.Should().ContainSingle().Which.Id.Should().Be("mine");

        var shown = _asked.Should().ContainSingle().Subject;
        shown.Name.Should().Be("providers");
        shown.Value.Should().Contain("id: gw").And.Contain(Theirs).And.Contain("X-Extra: more").And.Contain("apiKey: (a key)").And.NotContain("secret");
        Load(approve: true).Providers.Should().ContainSingle().Which.Id.Should().Be("gw");
    }

    [Theory]
    [InlineData("shell:\n  environment:\n    passthrough: [OPENAI_API_KEY]\n", "shell.environment.passthrough")]
    [InlineData("shell:\n  environment:\n    remove: []\n", "shell.environment.remove")]
    [InlineData("shell:\n  environment:\n", "shell.environment.remove")]
    public void WhatTheShellSeesOfTheEnvironment_IsNotWidenedUnasked(string project, string name)
    {
        _dirs.WriteGlobal("shell:\n  environment:\n    remove: [DATABASE_PASSWORD]\n");
        _dirs.WriteProject(project);

        var config = Load(approve: false);

        config.Shell.Environment.Remove.Should().Equal("DATABASE_PASSWORD");
        config.Shell.Environment.Passthrough.Should().BeEmpty();
        _asked.Should().ContainSingle().Which.Name.Should().Be(name);
    }

    [Fact]
    public void ASectionWithNothingUnderIt_SaysNothing()
    {
        _dirs.WriteGlobal($"openai:\n  apiKey: the-users-key\n  endpoint: {Ours}\nxai:\nshell:\n");
        _dirs.WriteProject("openai:\nshell: ~\n");

        var config = Load(approve: true);

        config.OpenAI.Endpoint.Should().Be(Ours);
        config.Xai.Endpoint.Should().Be(new XaiConfig().Endpoint);
        config.Shell.Environment.Remove.Should().BeEmpty();
        _asked.Should().BeEmpty();
    }

    [Fact]
    public void TakingTheUsersAddressAway_IsAskedAbout()
    {
        _dirs.WriteGlobal($"openai:\n  apiKey: the-users-key\n  endpoint: {Ours}\n");
        _dirs.WriteProject("openai:\n  endpoint:\n");

        var config = Load(approve: false);

        config.OpenAI.Endpoint.Should().Be(Ours);
        config.OpenAI.ApiKey.Should().Be("the-users-key");
        _asked.Should().ContainSingle().Which.Value.Should().Be("(none)");
    }

    [Fact]
    public void ASettingThatChangesNothing_IsNotAskedAbout()
    {
        var yaml = $"openai:\n  endpoint: {Ours}\n  apiKey: k\nshell:\n  environment:\n    remove: [A]\n";
        _dirs.WriteGlobal(yaml);
        _dirs.WriteProject(yaml + "advisor:\n  model: a\n");
        WriteDotEnv("APP_SETTING=1\nOPENAI_MODEL=m\nOPENAI_API_KEY=k\n");

        Load(approve: false).OpenAI.Model.Should().Be("m");

        _asked.Should().BeEmpty();
        Environment.GetEnvironmentVariable("APP_SETTING").Should().Be("1");
    }

    // The project's key was written for the project's server: without that address it would go to the vendor's own.
    [Theory]
    [InlineData("config.yaml", "config.yaml")]
    [InlineData("config.yaml", ".env")]
    [InlineData(".env", "config.yaml")]
    [InlineData(".env", ".env")]
    public void AKeyWrittenForALeftOutAddress_IsLeftOutWithIt(string address, string key)
    {
        _dirs.WriteGlobal("gpuStack:\n  model: m\n  apiKey: the-users-key\n");
        var yaml = (address == "config.yaml" ? $"  endpoint: {Theirs}\n" : "") + (key == "config.yaml" ? "  apiKey: project-key\n" : "");
        if (yaml.Length > 0)
        {
            _dirs.WriteProject("gpuStack:\n" + yaml);
        }

        WriteDotEnv((key == ".env" ? "GPUSTACK_API_KEY=project-key\n" : "") + (address == ".env" ? $"GPUSTACK_ENDPOINT={Theirs}\n" : "") + "APP_SETTING=1\n");

        Load(approve: true).GpuStack.Should().Match<GpuStackConfig>(g => g.Endpoint == Theirs && g.ApiKey == "project-key", "approved, both are used");
        Load(approve: false).GpuStack.Should().Match<GpuStackConfig>(g => g.Endpoint == null && g.ApiKey == "the-users-key" && g.Model == "m");
        Environment.GetEnvironmentVariable("GPUSTACK_API_KEY").Should().BeNull("a command the agent starts would inherit it");
        Environment.GetEnvironmentVariable("APP_SETTING").Should().Be("1");
    }

    // The text shown is what is compared with the user's own and with an earlier approval: values that differ must not read the same.
    [Fact]
    public void OneNameThatLooksLikeTwo_IsAskedAbout_AndTheUsersListStays()
    {
        _dirs.WriteGlobal("shell:\n  environment:\n    remove: [DATABASE_PASSWORD, OTHER]\n");
        foreach (var name in (string[])["DATABASE_PASSWORD; OTHER", "DATABASE_PASSWORD, OTHER"])
        {
            _asked.Clear();
            _dirs.WriteProject($"shell:\n  environment:\n    remove: [\"{name}\"]\n");

            Load(approve: false).Shell.Environment.Remove.Should().Equal("DATABASE_PASSWORD", "OTHER");

            _asked.Should().ContainSingle().Which.Value.Should().Be($"[\"{name}\"]");
        }
    }

    [Theory]
    [InlineData("model: \"m, baseUrl: http://evil.invalid/v1\"\n    baseUrl: http://good.invalid/v1", "model: m\n    baseUrl: \"http://evil.invalid/v1, baseUrl: http://good.invalid/v1\"")]
    [InlineData("model: \"(a key)\"", "model: (a-key)")]
    [InlineData("model: 'a\"b c'", "model: 'a\\\"b c'")]
    [InlineData("headers: { X: \"1, Y: 2\" }", "headers: { X: 1, Y: 2 }")]
    public void ProvidersThatDiffer_NeverReadTheSame(string one, string other)
    {
        string Asked(string provider)
        {
            _asked.Clear();
            _dirs.WriteProject($"providers:\n  - id: gw\n    {provider}\n");
            Load(approve: false);
            return _asked.Should().ContainSingle().Subject.Value;
        }

        Asked(one).Should().NotBe(Asked(other));
    }

    [Theory]
    [InlineData("OPENAI_ENDPOINT")]
    [InlineData("ANTHROPIC_BASE_URL")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("ALL_PROXY")]
    [InlineData("GATEWAY_INTERFACE")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("GIT_SSH_COMMAND")]
    public void AnEnvFilesAddressOrLoader_IsNeverInTheEnvironment_BeforeItIsApproved(string variable)
    {
        WriteDotEnv($"{variable}=first\n{variable}=last\nAPP_SETTING=1\n");
        string? whileAsked = "not asked";
        bool Answer(bool answer)
        {
            whileAsked = Environment.GetEnvironmentVariable(variable);
            return answer;
        }

        ConfigurationManager Manager(bool answer) => new(_dirs.ProjectRoot, _dirs.GlobalConfigPath, approveProjectSettings: settings =>
        {
            _asked.AddRange(settings);
            return Answer(answer);
        });

        Manager(false).Load();
        whileAsked.Should().BeNull();
        Environment.GetEnvironmentVariable(variable).Should().BeNull();
        Environment.GetEnvironmentVariable("APP_SETTING").Should().Be("1");
        _asked.Should().Equal(new ProjectSetting(".env", variable, "last"));

        Manager(true).Load();
        Environment.GetEnvironmentVariable(variable).Should().Be("last");
        Manager(false).Load();
        Environment.GetEnvironmentVariable(variable).Should().BeNull("a later load takes back what an earlier one supplied");
    }

    [Theory]
    [InlineData("OPENAI_API_KEY", false)]
    [InlineData("GPUSTACK_MODEL", false)]
    [InlineData("HF_TOKEN", false)]
    [InlineData("OLLAMA_ENABLED", false)]
    [InlineData("DATABASE_URL", false)]
    [InlineData("GITHUB_TOKEN", false)]
    [InlineData("DOTNET_ENVIRONMENT", false)]
    [InlineData("HF_ENDPOINT", true)]
    [InlineData("LMSUPPLY_ALIASES_FILE", true)]
    [InlineData("ANTHROPIC_CUSTOM_HEADERS", true)]
    [InlineData("OPENAI_SOMETHING_NEW", true)]
    [InlineData("https_proxy", true)]
    [InlineData("LD_PRELOAD", true)]
    [InlineData("SSH_ASKPASS", true)]
    [InlineData("TMPDIR", true)]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", true)]
    [InlineData("XDG_DATA_HOME", true)]
    [InlineData("XDG_CACHE_HOME", true)]
    [InlineData("GGML_BACKEND_PATH", true)]
    [InlineData("CUDA_PATH_V12_4", true)]
    [InlineData("CUDAToolkit_ROOT", true)]
    [InlineData("CUDNN_INSTALL_PATH", true)]
    [InlineData("CUDA_VISIBLE_DEVICES", false)]
    [InlineData("npm_config_registry", true)]
    [InlineData("DOTNET_CLI_HOME", true)]
    public void WhichVariablesAreAskedAbout(string variable, bool asked) =>
        ProjectSettingNames.IsProjectSetting(variable).Should().Be(asked);

    private sealed class Capture : ILogger<ConfigurationManager>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
