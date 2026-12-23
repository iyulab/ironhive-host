using AwesomeAssertions;
using IronHive.Agent.Context;
using IronHive.Agent.Skills;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Tests.Config;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace IronHive.Host.Tests.Plugins;

/// <summary>What <c>ironhive plugin install</c> left in the home reaches a run.</summary>
[Collection("ProcessWorkingDirectoryScope")]
public sealed class PluginWiringTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PluginFolder _folder = new();
    private readonly ScopedEnv _env;
    private readonly string _previous = Directory.GetCurrentDirectory();

    public PluginWiringTests()
    {
        _env = new ScopedEnv((IronHiveHome.EnvironmentVariable, _folder.Home));
        Directory.SetCurrentDirectory(_folder.Work);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        _env.Dispose();
        _folder.Dispose();
    }

    private static ServiceProvider Run(params string[] arguments) =>
        new ServiceCollection().AddIronHiveServices(WorkspaceConfigPolicy.From(arguments, null)).BuildServiceProvider();

    [Theory]
    [InlineData()]
    [InlineData("--no-workspace-config")]
    public async Task ARun_HasTheServers_TheHooksAndTheSkills(params string[] arguments)
    {
        await _folder.Actions.InstallAsync(_folder.Hub(), null, null, ["server_url=http://hub"], Ct);

        await using var provider = Run(["run", .. arguments]);
        var workspace = provider.GetRequiredService<WorkspaceConfigPolicy>();
        workspace.ReadPlugins()!.Plugins.Should().ContainKey("plugin:hub:hub");
        workspace.ReadHooks(_folder.Home).SelectMany(file => file.Content.Rules).Should().ContainSingle();
        provider.GetServices<ISystemInstructionContributor>().Select(one => one.GetInstructions()).Should().ContainMatch("*hub:handover*");

        var load = workspace.Installed.Reading(provider.GetRequiredService<SkillsLoader>().LoadTool);
        var text = (await load.InvokeAsync(new AIFunctionArguments { ["name"] = "hub:handover" }, Ct))!.ToString();
        text.Should().StartWith("Ask http://hub and read ").And.EndWith("/notes.md. ${session_id} stays.").And.NotContain("CLAUDE_PLUGIN_ROOT");
        load.Name.Should().Be("load_skill");
    }

    [Fact]
    public async Task ARunWhoseHostNamesItsServers_HasNoneOfThePlugins()
    {
        await _folder.Actions.InstallAsync(_folder.Hub(), null, null, ["server_url=http://hub"], Ct);
        var file = _folder.Write("host.json", """{ "mcpServers": { "own": { "command": "x" } } }""");

        await using var provider = Run("run", "--plugins-file", file);

        var workspace = provider.GetRequiredService<WorkspaceConfigPolicy>();
        workspace.ReadPlugins()!.Plugins.Keys.Should().Equal("own");
        workspace.ReadHooks(_folder.Home).Should().BeEmpty();
        provider.GetService<SkillsLoader>().Should().BeNull();
    }

    [Fact]
    public async Task ASkillThePersonExcludes_IsNotOffered()
    {
        await _folder.Actions.InstallAsync(_folder.Hub(), null, null, ["server_url=http://hub"], Ct);
        File.WriteAllText(Path.Combine(_folder.Home, "config.yaml"), "skills:\n  exclude: [\"hub:handover\"]\n");

        await using var provider = Run("run");

        provider.GetRequiredService<SkillsLoader>().Skills.Should().BeEmpty();
    }
}
