using AwesomeAssertions;
using IronHive.Agent.Mcp;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Tests.Config;
using Microsoft.Extensions.DependencyInjection;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// The environment a stdio MCP server is really started with by the CLI's own services, read from a program that writes its own
/// to a file: the provider keys the host reads are absent, as they are for the shell tool's commands.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class McpServerEnvironmentWiringTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mcp-env-wiring").FullName;
    private readonly string _previous = Directory.GetCurrentDirectory();
    private readonly string _plain = "IRONHIVE_MCP_PLAIN_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    public McpServerEnvironmentWiringTests() => Directory.SetCurrentDirectory(_folder);

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task AServer_DoesNotSeeAProviderKey_ButSeesTheRest()
    {
        var seen = await EnvironmentOfServer(config: "openai:\n  model: m\n");

        seen.Should().NotContain(line => line.StartsWith("OPENAI_API_KEY=", StringComparison.OrdinalIgnoreCase));
        seen.Should().Contain($"{_plain}=plain-value");
    }

    [Fact]
    public async Task AServer_ThatNamesTheKeyInItsEntry_GetsIt()
    {
        var seen = await EnvironmentOfServer("openai:\n  model: m\n", inherited: ["OPENAI_API_KEY"]);

        seen.Should().Contain("OPENAI_API_KEY=sk-host-key");
    }

    [Fact]
    public async Task TheShellSection_DecidesForServersToo()
    {
        var seen = await EnvironmentOfServer(
            $"openai:\n  model: m\nshell:\n  environment:\n    remove: [{_plain}]\n    passthrough: [OPENAI_API_KEY]\n");

        seen.Should().Contain("OPENAI_API_KEY=sk-host-key");
        seen.Should().NotContain($"{_plain}=plain-value");
    }

    private async Task<string[]> EnvironmentOfServer(string config, string[]? inherited = null)
    {
        using var env = new ScopedEnv(("OPENAI_API_KEY", "sk-host-key"), (_plain, "plain-value"));
        var home = Path.Combine(_folder, "home");
        Directory.CreateDirectory(home);
        var global = Path.Combine(home, "config.yaml");
        await File.WriteAllTextAsync(global, config, TestContext.Current.CancellationToken);
        using var homeVariable = new ScopedEnv(("IRONHIVE_HOME", home));

        var services = new ServiceCollection();
        services.AddIronHiveServices(WorkspaceConfigPolicy.SkipWorkingFolder);
        await using var provider = services.BuildServiceProvider();

        var windows = OperatingSystem.IsWindows();
        var output = Path.Combine(_folder, "environment.txt");
        var script = Path.Combine(_folder, windows ? "print-env.cmd" : "print-env.sh");
        await File.WriteAllTextAsync(script, windows ? $"@set > \"{output}\"\r\n" : $"env > '{output}'\n", TestContext.Current.CancellationToken);
        // The program ends after writing, so the handshake fails: only the file matters.
        var connect = () => provider.GetRequiredService<IMcpPluginManager>().ConnectAsync("env", new McpPluginConfig
        {
            Command = windows ? "cmd.exe" : "/bin/sh",
            Arguments = windows ? ["/c", script] : [script],
            InheritedEnvironment = inherited,
            AutoReconnect = false,
        }, TestContext.Current.CancellationToken);
        await connect.Should().ThrowAsync<Exception>();
        return await File.ReadAllLinesAsync(output, TestContext.Current.CancellationToken);
    }
}
