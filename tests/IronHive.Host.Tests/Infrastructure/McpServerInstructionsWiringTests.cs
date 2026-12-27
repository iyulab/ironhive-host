using AwesomeAssertions;
using IronHive.Agent.Context;
using IronHive.Agent.Mcp;
using IronHive.Cli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// The CLI assembles its services without <c>AddIronHiveAgent</c>, so what a connected MCP server says about itself reaches the
/// model only if the CLI registers the contributor over its own plugin manager.
/// </summary>
[Collection("ProcessWorkingDirectoryScope")]
public sealed class McpServerInstructionsWiringTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ironhive-mcp-instructions-" + Guid.NewGuid().ToString("N"));
    private readonly string _previous = Directory.GetCurrentDirectory();

    public McpServerInstructionsWiringTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, ".ironhive"));
        File.WriteAllText(Path.Combine(_folder, ".ironhive", "config.yaml"), "openai:\n  model: m\n");
        Directory.SetCurrentDirectory(_folder);
    }

    [Fact]
    public async Task TheCli_RegistersTheServerInstructions_OverItsPluginManager()
    {
        var services = new ServiceCollection();
        services.AddIronHiveServices();
        await using var provider = services.BuildServiceProvider();

        var contributors = provider.GetServices<ISystemInstructionContributor>().ToList();

        contributors.Should().ContainSingle(c => c is McpServerInstructions);
        provider.GetRequiredService<IMcpPluginManager>().Should().BeOfType<McpPluginManager>();
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
