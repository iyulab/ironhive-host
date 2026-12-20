using AwesomeAssertions;
using IndexThinking.Agents;
using IndexThinking.Extensions;
using IronHive.Agent.Loop;
using IronHive.Agent.Mcp;
using IronHive.Agent.Permissions;
using IronHive.Agent.Providers;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>A tool the permission rules let no call of pass is left out of the request; one that a call may pass stays.</summary>
public sealed class RefusedToolsNotOfferedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "refused-tools-" + Guid.NewGuid().ToString("N"));
    private readonly List<ChatOptions?> _requests = [];
    private string _instructions = "";

    public RefusedToolsNotOfferedTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task RulesThatAllowOnlyMcpTools_OfferOnlyThem()
    {
        var offered = await OfferedAsync(new PermissionConfig
        {
            WorkingDirectory = _root,
            DefaultAction = PermissionAction.Deny,
            Bash = [new() { Pattern = "*", Action = PermissionAction.Deny }],
            Edit = [new() { Pattern = "**/*", Action = PermissionAction.Deny }],
            McpTools = [new() { Pattern = "*", Action = PermissionAction.Allow }],
        });

        offered.Should().Equal("search_orders");
        _instructions.Should().NotContain("## Web Search").And.Contain("## MCP Plugins");
    }

    [Fact]
    public async Task OneAllowedPath_KeepsTheFileTools()
    {
        var offered = await OfferedAsync(new PermissionConfig
        {
            WorkingDirectory = _root,
            DefaultAction = PermissionAction.Deny,
            Read = [new() { Pattern = "docs/**", Action = PermissionAction.Allow }],
            McpTools = [new() { Pattern = "other_*", Action = PermissionAction.Allow }],
        });

        offered.Should().Equal("ReadFile");
    }

    [Fact]
    public async Task TheDefaultRules_OfferEveryTool()
    {
        var permissions = PermissionConfig.CreateDefault();
        permissions.WorkingDirectory = _root;

        var offered = await OfferedAsync(permissions);

        offered.Should().Contain(["ReadFile", "WriteFile", "ExecuteCommand", "WebSearch", "search_orders"]);
        _instructions.Should().Contain("## Web Search");
    }

    private async Task<IEnumerable<string>> OfferedAsync(PermissionConfig permissions)
    {
        var pluginsFile = Path.Combine(_root, "plugins.json");
        await File.WriteAllTextAsync(pluginsFile, """{ "plugins": {} }""", TestContext.Current.CancellationToken);

        var mcp = Substitute.For<IMcpPluginManager>();
        mcp.ConnectedPlugins.Returns(["orders"]);
        mcp.IsMcpTool("search_orders").Returns(true);
        mcp.GetToolsAsync("orders", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<AITool>>([AIFunctionFactory.Create(() => "", "search_orders")]));

        var client = Substitute.For<IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _instructions = string.Join("\n", call.Arg<IEnumerable<ChatMessage>>().Select(m => m.Text)) + call.Arg<ChatOptions?>()?.Instructions;
                _requests.Add(call.Arg<ChatOptions?>());
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
            });
        var clients = Substitute.For<IChatClientFactory>();
        clients.CreateAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(client);

        var services = new ServiceCollection();
        services.AddIndexThinkingAgents();
        services.AddIndexThinkingInMemoryStorage();
        var loops = new AgentLoopFactory(
            clients, services.BuildServiceProvider().GetRequiredService<IThinkingTurnManager>(),
            webSearchTool: new WebSearchTool(new WebLookup.WebSearchClient(), new WebLookup.SiteExplorer()), mcpPluginManager: mcp,
            workspace: WorkspaceConfigPolicy.From(["--no-workspace-config", "--plugins-file", pluginsFile], null),
            permissions: permissions, toolCallPolicy: IronHive.Cli.Infrastructure.ServiceCollectionExtensions.CreateToolCallPolicy(permissions, mcp));

        var loop = await loops.CreateAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await loop.RunAsync("hello", TestContext.Current.CancellationToken);

        return _requests.Should().ContainSingle().Which!.Tools!.Select(tool => tool.Name);
    }
}
