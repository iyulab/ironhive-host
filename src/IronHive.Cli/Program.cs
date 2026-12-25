using System.Reflection;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;

// A program named without a folder is looked up on PATH only, not in the working folder (Windows)
ProgramLookupHardening.Apply();

// A signal that ends the process does it in order
using var termination = TerminationSignals.ExitOrderly();

// Redirected standard streams are UTF-8 whatever the console's code page is
StandardStreams.UseUtf8WhenRedirected();

// Spans go out over OTLP only when the standard OTEL_EXPORTER_OTLP_* environment is set; disposing flushes them at exit
using var tracing = OtlpTracing.StartFromEnvironment(
    Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0");

try
{
    var services = new ServiceCollection();
    // A cloned folder's own addresses and programs are used when the person at the terminal approves them.
    var folder = Directory.GetCurrentDirectory();
    var trust = new WorkspaceTrust(
        folder,
        IronHiveHome.Resolve(),
        WorkspaceTrust.ModeFor(args, atTerminal: !Console.IsInputRedirected && !Console.IsOutputRedirected),
        requests => WorkspaceTrustPrompt.Ask(folder, requests),
        Console.Error);
    // Whether the working folder configures this run is decided here, once, before the container assembles the configuration.
    // `plugin` runs git and changes what every run uses: no folder and no configuration has a say in it, and it works when a
    // plugin or the configuration keeps everything else from starting.
    var runsAgent = args is not ["plugin", ..];
    if (runsAgent)
    {
        services.AddIronHiveServices(WorkspaceConfigPolicy.From(
            args,
            Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.EnvironmentVariable),
            Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.PluginsFileEnvironmentVariable),
            Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.PermissionsFileEnvironmentVariable))
            .WithTrust(trust), ProviderSelection.From(args));
    }

    var registrar = new TypeRegistrar(services, runsAgent);
    var app = new CommandApp<DefaultCommand>(registrar);

    // Get version from assembly (set by Directory.Build.props)
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "0.0.0";

    app.Configure(config => CliApp.Configure(config, version, args));

    // A prompt that starts with a dash (a bullet list) is a value, not an option - see PromptArguments.
    var exitCode = await app.RunAsync(PromptArguments.Normalize(args));
    return TerminationSignals.ExitCode ?? exitCode;
}
catch (Exception ex)
{
    // Raised before a command ran (the configuration, a host-supplied file): reported in the format the command line asks for.
    return CommandLineFailure.Report(ex, args, Console.Out, Console.Error);
}
