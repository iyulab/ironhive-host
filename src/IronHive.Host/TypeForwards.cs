using System.Runtime.CompilerServices;
using IronHive.Host.Config;
using IronHive.Host.Server;

// The turn engine is its own package (IronHive.Host.Turns); an assembly compiled against these types here still finds them.
[assembly: TypeForwardedTo(typeof(AgentResponseMapper))]
[assembly: TypeForwardedTo(typeof(HostToolLimits))]
[assembly: TypeForwardedTo(typeof(HostToolTurns))]
[assembly: TypeForwardedTo(typeof(IExecutionLogger))]
[assembly: TypeForwardedTo(typeof(InvalidHostToolsException))]
[assembly: TypeForwardedTo(typeof(ReasoningEffortName))]
[assembly: TypeForwardedTo(typeof(TurnOptionsMapper))]
