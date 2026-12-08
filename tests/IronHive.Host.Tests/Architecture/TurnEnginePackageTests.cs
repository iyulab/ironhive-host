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

    /// <summary>Public types the host never had: nothing compiled against the host can look for them there.</summary>
    private static readonly Type[] NewInTheEngine =
        [typeof(ITurnRecorder), typeof(TurnFailures), typeof(TurnEndBuilder), typeof(TurnWireNames), typeof(ClientHistory), typeof(ClientHistoryLimits), typeof(InvalidClientHistoryException)];

    [Fact]
    public void EveryTypeThatMovedToTheEngine_IsStillFoundThroughTheHost()
    {
        var moved = Turns.GetExportedTypes().Where(t => !t.IsNested).Except(NewInTheEngine).ToList();

        moved.Should().Contain(typeof(HostToolTurns));
        moved.Where(t => typeof(IronHiveConfig).Assembly.GetType(t.FullName!) != t).Should().BeEmpty();
    }
}
