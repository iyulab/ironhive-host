using System.Reflection;
using AwesomeAssertions;
using IronHive.Host.Config;
using IronHive.Host.Server;

namespace IronHive.Host.Tests.Architecture;

/// <summary>
/// <c>IronHive.Host.Turns</c> holds the one copy of the turn rules, for server surfaces that must not inherit the host's
/// providers, tools and scheduling.
/// </summary>
public class TurnEnginePackageTests
{
    private static readonly Assembly Turns = typeof(HostToolTurns).Assembly;

    [Fact]
    public void TheEngine_ReferencesTheAgentTheProtocolAndTheCatalogOnly()
    {
        Turns.GetName().Name.Should().Be("IronHive.Host.Turns");
        Turns.GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal))
            .Should().BeSubsetOf(["IronHive.Agent", "IronHive.Host.Protocol", "Microsoft.Extensions.AI.Abstractions", "TokenMeter"]);
    }

    [Theory]
    [InlineData("IronHive.Host.Config.ReasoningEffortName")]
    [InlineData("IronHive.Host.Server.AgentResponseMapper")]
    [InlineData("IronHive.Host.Server.HostToolLimits")]
    [InlineData("IronHive.Host.Server.HostToolTurns")]
    [InlineData("IronHive.Host.Server.IExecutionLogger")]
    [InlineData("IronHive.Host.Server.InvalidHostToolsException")]
    [InlineData("IronHive.Host.Server.TurnOptionsMapper")]
    public void ATypeThatMovedToTheEngine_IsStillFoundThroughTheHost(string name) =>
        typeof(IronHiveConfig).Assembly.GetType(name, throwOnError: true)!.Assembly.Should().BeSameAs(Turns);
}
