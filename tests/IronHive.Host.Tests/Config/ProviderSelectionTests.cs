using AwesomeAssertions;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;

namespace IronHive.Host.Tests.Config;

/// <summary>The provider and model of the command line, read before the providers are registered.</summary>
public sealed class ProviderSelectionTests
{
    [Theory]
    [InlineData("run", "--provider", "anthropic", "-m", "claude-x", "-p", "hi")]
    [InlineData("run", "--server", "--provider=anthropic", "--model=claude-x")]
    [InlineData("--model", "claude-x", "--provider:anthropic")]
    public void From_ReadsEveryFormTheParserAccepts(params string[] arguments) =>
        ProviderSelection.From(arguments).Should().Be(new ProviderSelection("anthropic", "claude-x"));

    [Theory]
    [InlineData("run", "-p", "-m is an option", "--provider", "anthropic")]
    [InlineData("run", "-p", "-m", "--provider", "anthropic")]
    [InlineData("run", "--provider", "anthropic", "--", "-m", "x")]
    public void From_DoesNotReadAPrompt_OrWhatFollowsTheBareDashes(params string[] arguments) =>
        ProviderSelection.From(arguments).Should().Be(new ProviderSelection("anthropic", null));

    [Theory]
    [MemberData(nameof(BlockNames))]
    public void Complete_GivesABlockWithoutAModel_TheOneOfTheCommandLine(string name)
    {
        var config = new IronHiveConfig();

        new ProviderSelection(name, "given").Complete(config);

        var block = ProviderBlocks.Find(name)!;
        // Two blocks have a model of their own by default; it stays.
        block.Model(config).Should().Be(string.IsNullOrWhiteSpace(block.Model(new IronHiveConfig())) ? "given" : block.Model(new IronHiveConfig()));
        ProviderBlocks.All.Where(other => other.Name != block.Name).Should().OnlyContain(other => other.Model(config) == other.Model(new IronHiveConfig()));
    }

    public static TheoryData<string> BlockNames() => [.. ProviderBlocks.All.SelectMany(b => b.Aliases.Prepend(b.Name))];

    [Fact]
    public void Complete_LeavesAConfiguredModel_AndARunWithoutAProviderOrAModel_AsTheyAre()
    {
        var config = new IronHiveConfig { Anthropic = { Model = "configured" } };

        new ProviderSelection("anthropic", "given").Complete(config);
        new ProviderSelection("openai", null).Complete(config);
        new ProviderSelection(null, "given").Complete(config);
        new ProviderSelection("no-such-provider", "given").Complete(config);

        config.Anthropic.Model.Should().Be("configured");
        config.OpenAI.Model.Should().BeNullOrEmpty();
    }
}
