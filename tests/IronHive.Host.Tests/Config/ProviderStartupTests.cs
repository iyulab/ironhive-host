using AwesomeAssertions;
using IronHive.Agent.Providers;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using Microsoft.Extensions.DependencyInjection;
using CliServices = IronHive.Cli.Infrastructure.ServiceCollectionExtensions;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// A provider that cannot be built - a key source with nothing to give, a configuration problem - fails the use that needs
/// it, with the reason, and leaves the program able to start: <c>config</c>, <c>set</c>, <c>unset</c> and <c>doctor</c> are
/// how it is found and repaired.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public class ProviderStartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Variable = "IRONHIVE_TEST_ROTATING_KEY";

    [Fact]
    public async Task ASourceWithNoValue_FailsTheUseWithTheReason_AndTheNextUseAsksAgain()
    {
        using var env = new ScopedEnv((Variable, string.Empty));
        await using var services = Register($"openai:\n  model: m\n  apiKeySource: env:{Variable}");
        var provider = services.GetRequiredService<IChatClientProvider>();
        var reason = $"openai.apiKeySource (env:{Variable}) gave no value.";

        services.GetRequiredService<ProviderStartup>().Failures.Should().ContainKey("openai").WhoseValue.Should().Be(reason);
        provider.ProviderName.Should().Be("openai", "the block stays the default; nothing else is picked in its place");
        var use = () => provider.GetChatClientAsync(null, Ct);
        (await use.Should().ThrowAsync<InvalidOperationException>()).WithMessage(reason);

        Environment.SetEnvironmentVariable(Variable, "key-1");

        (await provider.GetChatClientAsync(null, Ct)).Should().NotBeNull("a failed build is not kept");
    }

    [Theory]
    [InlineData("openai:\n  model: m\n  apiKey: k\n  apiKeySource: env:X", "openai.apiKey and openai.apiKeySource are both set; set one")]
    [InlineData("providers:\n  - id: a\n    wire: Anthropic\n    baseUrl: https://a.example.com", "providers[0] needs id, baseUrl and model")]
    public async Task AConfigurationProblem_RefusesTheUseWithTheProblem(string yaml, string problem)
    {
        await using var services = Register(yaml);
        var provider = services.GetRequiredService<IChatClientProvider>();

        services.GetRequiredService<ProviderStartup>().Failures.Values.Should().Equal($"config.yaml: {problem}.");
        var use = () => provider.GetChatClientAsync(null, Ct);
        (await use.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"config.yaml: {problem}.");
    }

    // A declared entry makes its client per model at first use; what that client cannot be made with is still known at start-up.
    [Theory]
    [InlineData("", "*apiKeySource*gave no value*")]
    [InlineData("\n    keyHeader: x-api-key", "*x-api-key*")]
    public async Task ADeclaredEntryThatCannotMakeItsClient_IsReported_AndTheUseFails(string extra, string reason)
    {
        using var env = new ScopedEnv((Variable, extra.Length == 0 ? string.Empty : "key-1"));
        await using var services = Register(
            $"providers:\n  - id: gw\n    wire: Anthropic\n    baseUrl: https://a.example.com\n    model: m\n    apiKeySource: env:{Variable}{extra}");

        services.GetRequiredService<ProviderStartup>().Failures.Should().ContainKey("gw").WhoseValue.Should().Match(reason);
        var use = () => services.GetRequiredService<IChatClientProvider>().GetChatClientAsync(null, Ct);
        (await use.Should().ThrowAsync<Exception>()).WithMessage(reason);
    }

    [Fact]
    public void AContainerHoldingAProvider_CanBeDisposedSynchronously()
    {
        var services = Register("openai:\n  model: m\n  apiKey: k");
        _ = services.GetRequiredService<IChatClientProvider>();

        services.Invoking(s => s.Dispose()).Should().NotThrow();
    }

    [Fact]
    public async Task AProviderThatBuilds_ReportsNothing()
    {
        await using var services = Register("openai:\n  model: m\n  apiKey: k");

        services.GetRequiredService<ProviderStartup>().Failures.Should().BeEmpty();
        (await services.GetRequiredService<IChatClientProvider>().GetChatClientAsync(null, Ct)).Should().NotBeNull();
    }

    // How a both-set block is repaired from the command line: `unset` edits the file without needing any provider.
    [Fact]
    public void UnsettingTheSource_RepairsABlockThatSetsBoth()
    {
        var folder = Directory.CreateTempSubdirectory("ironhive-startup-").FullName;
        try
        {
            var global = Path.Combine(folder, "config.yaml");
            File.WriteAllText(global, "openai:\n  model: m\n  apiKey: k\n  apiKeySource: env:X\n");
            var manager = new ConfigurationManager(folder, global, readProjectFiles: false);

            manager.UnsetValue("openai.apiKeySource").Should().BeTrue();

            var repaired = manager.Load(forceReload: true);
            ProviderBlocks.Problems(repaired).Should().BeEmpty();
            repaired.OpenAI.ApiKey.Should().Be("k");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static ServiceProvider Register(string yaml)
    {
        var services = new ServiceCollection();
        CliServices.RegisterProviders(services, YamlConfigSerializer.Deserialize<IronHiveConfig>(yaml)!);
        return services.BuildServiceProvider();
    }
}
