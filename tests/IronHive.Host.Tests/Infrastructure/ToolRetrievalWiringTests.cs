using AwesomeAssertions;
using IndexThinking.Agents;
using IndexThinking.Extensions;
using IronHive.Agent.Loop;
using IronHive.Agent.Providers;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>
/// CLI / server loops send the model every registered tool unless <c>toolRetrieval.enabled</c> is <c>true</c>; then each
/// request carries only the tools the retriever selects for the user's request, up to <c>maxTools</c> plus the pinned ones.
/// </summary>
public sealed class ToolRetrievalWiringTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "toolretrieval-wiring-" + Guid.NewGuid().ToString("N"));

    public ToolRetrievalWiringTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void TheToolRetrievalSection_LoadsFromConfigYaml_AndIsARecognisedKey()
    {
        const string yaml = """
            toolRetrieval:
              enabled: true
              maxTools: 4
              minRelevanceScore: 0.2
              minScoredSlots: 2
              alwaysInclude: [read_file]
              stickyToolLimit: 24
              stickyChangeScore: 0.8
            """;
        Directory.CreateDirectory(Path.Combine(_root, ".ironhive"));
        File.WriteAllText(Path.Combine(_root, ".ironhive", "config.yaml"), yaml);

        var config = new ConfigurationManager(_root, Path.Combine(_root, "global.yaml")).Load(forceReload: true);

        config.ToolRetrieval.Enabled.Should().BeTrue();
        config.ToolRetrieval.MaxTools.Should().Be(4);
        config.ToolRetrieval.MinRelevanceScore.Should().Be(0.2f);
        config.ToolRetrieval.MinScoredSlots.Should().Be(2);
        config.ToolRetrieval.AlwaysInclude.Should().Equal("read_file");
        config.ToolRetrieval.StickyToolLimit.Should().Be(24);
        config.ToolRetrieval.StickyChangeScore.Should().Be(0.8f);
        ConfigurationManager.FindUnknownKeys(yaml).Should().BeEmpty();
    }

    [Fact]
    public async Task ByDefault_EveryToolIsSent()
    {
        var (factory, toolCounts) = RecordingFactory();
        var loops = new AgentLoopFactory(factory, TurnManager());

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);

        toolCounts.Should().ContainSingle().Which.Should().Be(created.Loop.Tools.Count);
        created.Loop.Tools.Count.Should().BeGreaterThan(3, "the built-in tool set is what retrieval narrows");
    }

    [Fact]
    public async Task Enabled_EachRequestCarriesAtMostMaxToolsPlusPins()
    {
        var (factory, toolCounts) = RecordingFactory();
        var loops = new AgentLoopFactory(factory, TurnManager(),
            toolRetrieval: new ToolRetrievalHostConfig { Enabled = true, MaxTools = 2, MinRelevanceScore = 0f });

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);

        toolCounts.Should().ContainSingle().Which.Should().BeInRange(1, 2);
    }

    [Fact]
    public async Task StickyToolLimit_KeepsWhatTheConversationAlreadySent_FirstInTheNextRequest()
    {
        var (factory, sent) = RecordingNamesFactory();
        var loops = new AgentLoopFactory(factory, TurnManager(),
            toolRetrieval: new ToolRetrievalHostConfig { Enabled = true, MaxTools = 2, MinRelevanceScore = 0f, StickyToolLimit = 40 });

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("run a shell command that lists processes", TestContext.Current.CancellationToken);

        sent.Should().HaveCount(2);
        sent[0].Should().NotBeEmpty();
        sent[1].Take(sent[0].Count).Should().Equal(sent[0], "the second request keeps the first one's tools as its prefix");
    }

    [Fact]
    public void Disabled_ProducesNoLibraryOptions_AndEnabledMapsEveryField()
    {
        AgentLoopFactory.ToolRetrievalOptionsFrom(null).Should().BeNull();
        AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { MaxTools = 3 }).Should().BeNull();

        var options = AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig
        {
            Enabled = true,
            MaxTools = 7,
            MinRelevanceScore = 0.5f,
            MinScoredSlots = 2,
            AlwaysInclude = ["shell"],
            StickyToolLimit = 24,
            StickyChangeScore = 0.9f,
        })!;

        options.MaxTools.Should().Be(7);
        options.MinRelevanceScore.Should().Be(0.5f);
        options.MinScoredSlots.Should().Be(2);
        options.AlwaysInclude.Should().Equal("shell");
        options.StickyToolLimit.Should().Be(24);
        options.StickyChangeScore.Should().Be(0.9f);

        var defaults = AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true })!;
        defaults.Should().Be(new IronHive.Agent.Context.ToolRetrievalOptions());
    }

    [Fact]
    public void TheSearchSubsection_LoadsFromConfigYaml_AndIsARecognisedKey()
    {
        const string yaml = """
            toolRetrieval:
              enabled: true
              search:
                enabled: true
                maxResults: 3
                minRelevanceScore: 0.2
                maxToolsPerTurn: 9
            """;
        Directory.CreateDirectory(Path.Combine(_root, ".ironhive"));
        File.WriteAllText(Path.Combine(_root, ".ironhive", "config.yaml"), yaml);

        var config = new ConfigurationManager(_root, Path.Combine(_root, "global.yaml")).Load(forceReload: true);

        config.ToolRetrieval.Search.Enabled.Should().BeTrue();
        config.ToolRetrieval.Search.MaxResults.Should().Be(3);
        config.ToolRetrieval.Search.MinRelevanceScore.Should().Be(0.2f);
        config.ToolRetrieval.Search.MaxToolsPerTurn.Should().Be(9);
        ConfigurationManager.FindUnknownKeys(yaml).Should().BeEmpty();
    }

    [Fact]
    public void ToolSearch_IsOffUnlessItsOwnSwitchIsOn_AndEnabledMapsEveryField()
    {
        AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true })!.ToolSearch.Should().BeNull();
        AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true, Search = new ToolSearchHostConfig { MaxResults = 3 } })!
            .ToolSearch.Should().BeNull("the subsection has its own switch");
        AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Search = new ToolSearchHostConfig { Enabled = true } })
            .Should().BeNull("search needs retrieval");

        var availability = Substitute.For<IronHive.Agent.Context.IToolAvailability>();
        var search = AgentLoopFactory.ToolRetrievalOptionsFrom(
            new ToolRetrievalHostConfig
            {
                Enabled = true,
                Search = new ToolSearchHostConfig { Enabled = true, MaxResults = 3, MinRelevanceScore = 0.2f, MaxToolsPerTurn = 9 },
            },
            availability)!.ToolSearch!;

        search.MaxResults.Should().Be(3);
        search.MinRelevanceScore.Should().Be(0.2f);
        search.MaxToolsPerTurn.Should().Be(9);
        search.Availability.Should().BeSameAs(availability);

        var defaults = AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true, Search = new ToolSearchHostConfig { Enabled = true } })!.ToolSearch!;
        defaults.Should().Be(new IronHive.Agent.Context.ToolSearchOptions());
    }

    [Fact]
    public async Task ToolSearchOn_EveryRequestThatLeftToolsOut_OffersSearchTools()
    {
        var (factory, sent) = RecordingNamesFactory(functionInvocation: true);
        var loops = new AgentLoopFactory(factory, TurnManager(),
            toolRetrieval: new ToolRetrievalHostConfig { Enabled = true, MaxTools = 2, MinRelevanceScore = 0f, Search = new ToolSearchHostConfig { Enabled = true } });

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);

        sent.Should().ContainSingle().Which.Should().Contain("search_tools");
    }

    [Fact]
    public async Task ToolSearchOff_ByDefault_NoSearchToolIsOffered()
    {
        var (factory, sent) = RecordingNamesFactory();
        var loops = new AgentLoopFactory(factory, TurnManager(),
            toolRetrieval: new ToolRetrievalHostConfig { Enabled = true, MaxTools = 2, MinRelevanceScore = 0f });

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);

        sent.Should().ContainSingle().Which.Should().NotContain("search_tools");
    }

    [Fact]
    public void TheRealRules_NeverWithholdTheToolsAnAgentUsesEveryDay_EvenThoughThePolicyAnswersDenyWithoutArguments()
    {
        // The call-level policy cannot judge a shell tool without a command: it answers Deny. That is not a verdict on the tool.
        new IronHive.Agent.Mode.ToolCallPolicy().Evaluate("ExecuteCommand", null).Verdict
            .Should().Be(IronHive.Agent.Permissions.PermissionAction.Deny, "the trap this availability must not fall into");

        var availability = new PolicyToolAvailability(new IronHive.Agent.Permissions.PermissionEvaluator());

        foreach (var name in new[] { "ExecuteCommand", "execute_command", "ReadFile", "WriteFile", "EditFile", "GrepFiles", "message.send" })
        {
            availability.Check(AIFunctionFactory.Create(() => "ok", name)).IsAvailable.Should().BeTrue(name);
        }
    }

    [Fact]
    public void ADenyRuleByToolName_WithholdsThatTool_AndOnlyThat()
    {
        var evaluator = new IronHive.Agent.Permissions.PermissionEvaluator(new IronHive.Agent.Permissions.PermissionConfig
        {
            Tools = [new IronHive.Agent.Permissions.PermissionRule { Pattern = "DeployRelease", Action = IronHive.Agent.Permissions.PermissionAction.Deny }],
        });
        var availability = new PolicyToolAvailability(evaluator);

        var withheld = availability.Check(AIFunctionFactory.Create(() => "ok", "DeployRelease"));

        withheld.IsAvailable.Should().BeFalse();
        withheld.Reason.Should().Be("a permission rule of this host denies it");
        availability.Check(AIFunctionFactory.Create(() => "ok", "ExecuteCommand")).IsAvailable.Should().BeTrue();
    }

    [Fact]
    public void ADenyRuleForAnMcpTool_WithholdsIt_AndAFileRuleOrADefaultOfDenyDoesNot()
    {
        var evaluator = new IronHive.Agent.Permissions.PermissionEvaluator(new IronHive.Agent.Permissions.PermissionConfig
        {
            McpTools = [new IronHive.Agent.Permissions.PermissionRule { Pattern = "mcp__files__*", Action = IronHive.Agent.Permissions.PermissionAction.Deny }],
            Read = [new IronHive.Agent.Permissions.PermissionRule { Pattern = "**", Action = IronHive.Agent.Permissions.PermissionAction.Deny }],
            DefaultAction = IronHive.Agent.Permissions.PermissionAction.Deny,
        });
        var availability = new PolicyToolAvailability(evaluator, name => name.StartsWith("notes.", StringComparison.Ordinal));

        availability.Check(AIFunctionFactory.Create(() => "ok", "mcp__files__delete")).IsAvailable.Should().BeFalse();
        availability.Check(AIFunctionFactory.Create(() => "ok", "ReadFile")).IsAvailable.Should().BeTrue("a rule about file paths is decided per call, with the path");
        availability.Check(AIFunctionFactory.Create(() => "ok", "notes.search")).IsAvailable.Should().BeTrue("no rule speaks about the name: the default action is the gate's to apply per call");
    }

    private sealed class WithholdNamesContaining(string part) : IronHive.Agent.Context.IToolAvailability
    {
        public IronHive.Agent.Context.ToolAvailability Check(AITool tool) =>
            tool.Name.Contains(part, StringComparison.OrdinalIgnoreCase)
                ? IronHive.Agent.Context.ToolAvailability.Withheld("off here")
                : IronHive.Agent.Context.ToolAvailability.Available;
    }

    [Fact]
    public async Task AWithheldTool_IsNotInTheFirstSelectionEither_ThroughTheHostsLoop()
    {
        var (factory, sent) = RecordingNamesFactory(functionInvocation: true);
        var loops = new AgentLoopFactory(factory, TurnManager(),
            toolRetrieval: new ToolRetrievalHostConfig { Enabled = true, MaxTools = 4, MinRelevanceScore = 0f, Search = new ToolSearchHostConfig { Enabled = true } },
            toolAvailability: new WithholdNamesContaining("read"));

        var created = await loops.CreateWithPipelineAsync(new AgentLoopFactoryOptions { WorkingDirectory = _root }, TestContext.Current.CancellationToken);
        created.Loop.Tools.Should().Contain(t => t.Name.Contains("read", StringComparison.OrdinalIgnoreCase), "the loop still holds it: the gate works on what a request sends");
        await created.Loop.RunAsync("read the file notes.txt", TestContext.Current.CancellationToken);

        sent.Should().ContainSingle().Which.Should().NotContain(name => name.Contains("read", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ABadSearchSetting_IsAConfigurationErrorThatNamesTheKey()
    {
        var negative = () => AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true, Search = new ToolSearchHostConfig { Enabled = true, MaxResults = -1 } });
        var perTurn = () => AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true, Search = new ToolSearchHostConfig { Enabled = true, MaxToolsPerTurn = -2 } });
        var floor = () => AgentLoopFactory.ToolRetrievalOptionsFrom(new ToolRetrievalHostConfig { Enabled = true, Search = new ToolSearchHostConfig { Enabled = true, MinRelevanceScore = 5f } });

        negative.Should().Throw<InvalidOperationException>().WithMessage("*toolRetrieval.search.maxResults*");
        perTurn.Should().Throw<InvalidOperationException>().WithMessage("*toolRetrieval.search.maxToolsPerTurn*");
        floor.Should().Throw<InvalidOperationException>().WithMessage("*toolRetrieval.search.minRelevanceScore*");
    }

    private static IThinkingTurnManager TurnManager()
    {
        var services = new ServiceCollection();
        services.AddIndexThinkingAgents();
        services.AddIndexThinkingInMemoryStorage();
        return services.BuildServiceProvider().GetRequiredService<IThinkingTurnManager>();
    }

    /// <summary>A chat client factory whose clients answer "ok" and record the tool names each request carried, in order.</summary>
    private static (IChatClientFactory Factory, List<List<string>> Sent) RecordingNamesFactory(bool functionInvocation = false)
    {
        var sent = new List<List<string>>();
        var factory = Substitute.For<IChatClientFactory>();
        factory.CreateAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var client = Substitute.For<IChatClient>();
            client.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    sent.Add([.. call.Arg<ChatOptions?>()?.Tools?.Select(tool => tool.Name) ?? []]);
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
                });
            // The search tool adds to a function-invoking client's tool list, so it is only offered where one is in the chain
            // (the host's own pipeline always has it).
            return functionInvocation ? new ChatClientBuilder(client).UseFunctionInvocation().Build() : client;
        });
        return (factory, sent);
    }

    /// <summary>A chat client factory whose clients answer "ok" and record how many tools each request carried.</summary>
    private static (IChatClientFactory Factory, List<int> ToolCounts) RecordingFactory()
    {
        var counts = new List<int>();
        var factory = Substitute.For<IChatClientFactory>();
        factory.CreateAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var client = Substitute.For<IChatClient>();
            client.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    counts.Add(call.Arg<ChatOptions?>()?.Tools?.Count ?? 0);
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
                });
            return client;
        });
        return (factory, counts);
    }
}
