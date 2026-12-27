using AwesomeAssertions;
using IronHive.Agent.Providers;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// The program as it is assembled and dispatched over a working folder whose configuration names a provider that cannot be
/// used: what each command does then.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class ProviderStartupProgramTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Variable = "IRONHIVE_TEST_ROTATING_KEY";

    private const string IncompleteEntry = "providers:\n  - id: gw\n    wire: Anthropic\n    baseUrl: https://gw.example.com\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("ironhive-startup-").FullName;
    private readonly string _previous = Directory.GetCurrentDirectory();
    private readonly ScopedEnv _env = new(
        ("IRONHIVE_UPDATE_CHECK", "false"), (Variable, string.Empty), ("OPENAI_API_KEY", string.Empty), ("OPENAI_MODEL", string.Empty),
        ("ANTHROPIC_API_KEY", string.Empty), ("ANTHROPIC_MODEL", string.Empty), ("GOOGLE_API_KEY", string.Empty),
        ("GPUSTACK_ENDPOINT", string.Empty), ("OPENAI_COMPATIBLE_ENDPOINT", string.Empty), ("LMSUPPLY_ENABLED", string.Empty));

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        Directory.Delete(_folder, recursive: true);
        _env.Dispose();
    }

    // A command that only reads the configuration runs, and a session that cannot get its provider ends with exit code 1
    // without leaving a session behind - whatever the provider is refused for.
    [Theory]
    [InlineData("openai:\n  model: m\n  apiKey: k\n  apiKeySource: env:" + Variable + "\n")]
    [InlineData("openai:\n  model: m\n  apiKey: k\n  endpoint: api.example.com/v1\n")]
    public async Task ASessionThatCannotStart_EndsWithExitCodeOne_AndLeavesNoSession(string yaml)
    {
        var sessions = Path.Combine(_folder, "sessions");
        var services = Assemble(yaml);
        services.AddSingleton<ISessionManager>(new SessionManager(sessions));
        var app = new CommandApp<DefaultCommand>(new TypeRegistrar(services));
        app.Configure(c => c.AddCommand<ConfigCommand>("config"));

        (await app.RunAsync(["config", "show"], Ct)).Should().Be(0);
        (await app.RunAsync(["-p", "hi"], Ct)).Should().Be(1);

        Directory.Exists(sessions).Should().BeFalse("nothing is written for a session that never started");
    }

    [Theory]
    [InlineData("claude-x", true)]
    [InlineData(null, false)]
    public async Task AProviderWithAKeyAndNoModel_IsUsable_WhenTheCommandLineNamesTheModel(string? model, bool usable)
    {
        await using var services = Assemble("anthropic:\n  apiKey: k\n", new ProviderSelection("anthropic", model)).BuildServiceProvider();

        (services.GetRequiredService<IronHiveConfig>().Anthropic.Model == model).Should().BeTrue();
        var use = () => services.GetRequiredService<IChatClientFactory>().CreateAsync("anthropic", model, Ct);
        if (usable)
        {
            (await use()).Should().NotBeNull();
        }
        else
        {
            await use.Should().ThrowAsync<ArgumentException>();
        }
    }

    [Fact]
    public async Task NamingARejectedEntry_SaysWhatTheConfigurationLacks()
    {
        await using var services = Assemble(IncompleteEntry).BuildServiceProvider();
        var factory = services.GetRequiredService<IChatClientFactory>();

        var use = () => factory.CreateAsync("gw", null, Ct);

        (await use.Should().ThrowAsync<InvalidOperationException>()).WithMessage("config.yaml: providers[0] needs id, baseUrl and model.");
    }

    [Fact]
    public async Task AnEntryWhoseKeySourceGivesNothing_ListsNoModels_UntilItDoes()
    {
        await using var services = Assemble(
            $"providers:\n  - id: gw\n    wire: Anthropic\n    baseUrl: https://gw.example.com\n    model: m\n    apiKeySource: env:{Variable}\n")
            .BuildServiceProvider();
        var factory = services.GetRequiredService<IChatClientFactory>();

        (await factory.GetAllAvailableModelsAsync(Ct)).Should().NotContain(m => m.Provider == "gw");
        Environment.SetEnvironmentVariable(Variable, "key-1");

        (await factory.GetAllAvailableModelsAsync(Ct)).Should().Contain(m => m.Provider == "gw");
    }

    [Fact]
    public async Task Doctor_UnderARefusedConfiguration_DoesNotConcludeThatLocalInferenceIsInUse()
    {
        var (exit, text) = await DoctorAsync(Assemble(IncompleteEntry));

        exit.Should().Be(1);
        text.Should().Contain("providers[0] needs id, baseUrl and model");
        text.Should().NotContain("Using local inference only").And.NotContain("No provider configured").And.NotContain("openai.apiKey");
    }

    // A key alone is not a provider in use; the doctor names the provider and what it lacks.
    [Fact]
    public async Task Doctor_NamesTheProviderWhoseKeyIsSetWithoutAModel()
    {
        using var env = new ScopedEnv(("OPENAI_API_KEY", "k"), ("LMSUPPLY_ENABLED", "false"));

        var (_, text) = await DoctorAsync(Assemble("{}\n"));

        text.Should().Contain("openai has an API key but is not used").And.Contain("OPENAI_MODEL").And.NotContain("All checks passed");
    }

    private static async Task<(int Exit, string Text)> DoctorAsync(ServiceCollection services)
    {
        var app = new CommandApp<DefaultCommand>(new TypeRegistrar(services));
        app.Configure(c => c.AddCommand<DoctorCommand>("doctor"));
        var console = AnsiConsole.Console;
        using var written = new StringWriter();
        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
                Out = new AnsiConsoleOutput(written),
            });
            AnsiConsole.Profile.Width = 1000;

            return (await app.RunAsync(["doctor"], Ct), written.ToString());
        }
        finally
        {
            AnsiConsole.Console = console;
        }
    }

    // An empty list item, or `providers:` with nothing under it, is a problem to report - not a reason for no command to run.
    [Theory]
    [InlineData("providers:\n  -\n", "providers[0] needs id, baseUrl and model")]
    [InlineData("providers:\nopenai:\n  model: m\n", null)]
    public void AnEmptyProvidersList_OrItem_LoadsAndIsReported(string yaml, string? problem)
    {
        var global = Path.Combine(_folder, "global.yaml");
        File.WriteAllText(global, yaml);

        var config = new ConfigurationManager(_folder, global, readProjectFiles: false).Load();

        ProviderBlocks.Problems(config).Should().Equal(problem is null ? [] : [problem]);
    }

    private ServiceCollection Assemble(string yaml, ProviderSelection? selection = null)
    {
        Directory.CreateDirectory(Path.Combine(_folder, ".ironhive"));
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "config.yaml"), yaml);
        Directory.SetCurrentDirectory(_folder);
        var services = new ServiceCollection();
        services.AddIronHiveServices(ApprovedFolder.Policy(_folder), selection);
        return services;
    }
}
