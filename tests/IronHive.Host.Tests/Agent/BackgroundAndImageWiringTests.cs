using AwesomeAssertions;
using IndexThinking.Agents;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Extensions.AI;
using IronHive.Host.Config;
using IronHive.Host.Providers;
using IronHive.Host.Tests.Mocks;
using IronHive.Providers.Declarations;
using IronHive.Providers.OpenAI;
using IronHive.Providers.OpenAI.Compatible;
using Microsoft.Extensions.AI;
using NSubstitute;

namespace IronHive.Host.Tests.Agent;

/// <summary>
/// What the CLI's loop hands the built-in tools: commands that stay running until the process ends, and images for a provider and
/// model that take them.
/// </summary>
public sealed class BackgroundAndImageWiringTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("host-bg-").FullName;

    // A 1x1 PNG.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    public void Dispose() => Directory.Delete(_dir, true);

    private static AgentLoopFactory Factory(IChatClient client, ShellHostConfig? shell = null)
    {
        var clients = Substitute.For<IronHive.Agent.Providers.IChatClientFactory>();
        clients.CreateAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(client));
        return new AgentLoopFactory(clients, Substitute.For<IThinkingTurnManager>(), shell: shell);
    }

    private async Task<IReadOnlyDictionary<string, AIFunction>> ToolsOf(AgentLoopFactory factory, string? model = null)
    {
        var created = await factory.CreateWithPipelineAsync(
            new AgentLoopFactoryOptions { Model = model, WorkingDirectory = _dir }, TestContext.Current.CancellationToken);
        return created.Loop.Tools.OfType<AIFunction>().ToDictionary(t => t.Name);
    }

    private static async Task<object?> Call(AIFunction tool, Dictionary<string, object?> arguments) =>
        await tool.InvokeAsync(new AIFunctionArguments(arguments), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_command_left_running_ends_with_the_factory()
    {
        var factory = Factory(new MockChatClient());
        var tools = await ToolsOf(factory);
        var command = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";
        await Call(tools["ExecuteCommand"], new() { ["command"] = command, ["background"] = true });
        (await Call(tools["ReadCommandOutput"], new() { ["id"] = "cmd-1", ["waitMs"] = 0 }))!.ToString().Should().Contain("running");

        factory.Dispose();

        (await Call(tools["ReadCommandOutput"], new() { ["id"] = "cmd-1", ["waitMs"] = 0 }))!.ToString().Should().NotContain("still running");
    }

    [Fact]
    public async Task With_background_commands_switched_off_the_model_is_not_offered_them()
    {
        var tools = await ToolsOf(Factory(new MockChatClient(), new ShellHostConfig { BackgroundCommands = false }));

        tools.Keys.Should().Contain("ExecuteCommand").And.NotContain("ReadCommandOutput").And.NotContain("StopCommand");
        tools["ExecuteCommand"].JsonSchema.GetRawText().Should().NotContain("background");
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(true, "gpt-3.5-turbo", false)] // the catalog says this model reads no images
    public async Task ReadFile_returns_an_image_when_the_provider_carries_it_and_the_model_reads_it(bool carried, string? model, bool shown)
    {
        await File.WriteAllBytesAsync(Path.Combine(_dir, "chart.png"), Convert.FromBase64String(Png), TestContext.Current.CancellationToken);
        IChatClient client = new MockChatClient();
        var tools = await ToolsOf(Factory(carried ? ToolImages.Carrying(client) : client), model);

        Func<Task<object?>> read = () => Call(tools["ReadFile"], new() { ["path"] = "chart.png" });

        if (shown)
        {
            (await read()).Should().BeAssignableTo<IEnumerable<AIContent>>().Which.OfType<DataContent>().Should().ContainSingle();
        }
        else
        {
            (await read.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("image");
        }
    }

    [Fact]
    public async Task A_delegated_agent_whose_own_model_is_not_known_here_is_shown_no_image()
    {
        await File.WriteAllBytesAsync(Path.Combine(_dir, "chart.png"), Convert.FromBase64String(Png), TestContext.Current.CancellationToken);
        var tools = await ToolsOf(Factory(ToolImages.Carrying(new MockChatClient())));
        using var scope = IronHive.Agent.Delegation.DelegationScope.Enter("research");

        Func<Task<object?>> read = () => Call(tools["ReadFile"], new() { ["path"] = "chart.png" });

        await read.Should().ThrowAsync<Exception>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_chat_completions_provider_carries_images_only_where_it_is_configured_to(bool configured)
    {
        var generator = new OpenAICompatibleMessageGenerator(new OpenAICompatibleConfig { BaseUrl = "http://localhost:1/v1/" });
        var provider = new IronhiveChatClientProvider(generator, "local", "some-vision-model", catalog: null, carriesToolImages: configured);

        ToolImages.AreShown(await provider.GetChatClientAsync(cancellationToken: TestContext.Current.CancellationToken), "some-vision-model").Should().Be(configured);
    }

    [Fact]
    public void The_responses_api_carries_them_by_itself()
    {
        var client = new ChatClientAdapter(new OpenAIMessageGenerator(new IronHive.Providers.OpenAI.OpenAIConfig { ApiKey = "k" }), "gpt-5.4");

        ToolImages.AreShown(client, "gpt-5.4").Should().BeTrue();
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(null, true, true)]
    public async Task A_declared_provider_reads_the_models_setting_before_its_own(bool? forProvider, bool? forModel, bool shown)
    {
        var provider = new DeclaredChatClientProvider(new ProviderDeclaration
        {
            Id = "gate",
            BaseUrl = "http://localhost:1/v1/",
            Wire = WireFormat.OpenAIChatCompletions,
            ApiKey = "k",
            Settings = new ServerSettings { CarryImageToolResultsAsUserMessage = forProvider },
            Models = new Dictionary<string, ModelDeclaration>
            {
                ["m"] = new() { Settings = new ServerSettings { CarryImageToolResultsAsUserMessage = forModel } },
            },
        }, "m");

        ToolImages.AreShown(await provider.GetChatClientAsync(cancellationToken: TestContext.Current.CancellationToken), "m").Should().Be(shown);
    }

    [Fact]
    public void Always_approve_tells_a_command_in_the_background_from_the_same_one_in_front()
    {
        string? KeyOf(object? background) => BuiltInApprovalScopes.For(new ApprovalRequest
        {
            ToolName = "ExecuteCommand",
            Arguments = new Dictionary<string, object?> { ["command"] = "npm start", ["background"] = background },
            RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?"),
        }, _dir)?.Items[0].Key;

        KeyOf(false).Should().Be(KeyOf(null));
        KeyOf(true).Should().NotBeNull().And.NotBe(KeyOf(null));
    }
}
