using System.Reflection;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

// A program named without a folder is looked up on PATH only, not in the working folder (Windows)
ProgramLookupHardening.Apply();

// Spans go out over OTLP only when the standard OTEL_EXPORTER_OTLP_* environment is set; disposing flushes them at exit
using var tracing = OtlpTracing.StartFromEnvironment(
    Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0");

try
{
    var services = new ServiceCollection();
    // Whether the working folder configures this run is decided here, once, before the container assembles the configuration.
    services.AddIronHiveServices(WorkspaceConfigPolicy.From(
        args,
        Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.EnvironmentVariable),
        Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.PluginsFileEnvironmentVariable),
        Environment.GetEnvironmentVariable(WorkspaceConfigPolicy.PermissionsFileEnvironmentVariable)));

    var registrar = new TypeRegistrar(services);
    var app = new CommandApp<DefaultCommand>(registrar);

    // Get version from assembly (set by Directory.Build.props)
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "0.0.0";

    app.Configure(config =>
    {
        config.SetApplicationName("ironhive");
        config.SetApplicationVersion(version);

        config.AddCommand<RunCommand>("run")
            .WithDescription("Run a single prompt and exit")
            .WithExample("run", "-p", "\"List all files in the current directory\"");

        config.AddCommand<SetCommand>("set")
            .WithDescription("Set a configuration value")
            .WithExample("set", "openai.apiKey", "sk-xxx")
            .WithExample("set", "anthropic.model", "claude-sonnet-4-20250514");

        config.AddCommand<GetCommand>("get")
            .WithDescription("Get a configuration value")
            .WithExample("get", "openai.apiKey")
            .WithExample("get");

        config.AddCommand<UnsetCommand>("unset")
            .WithDescription("Remove a configuration value")
            .WithExample("unset", "openai.apiKey");

        config.AddCommand<ConfigCommand>("config")
            .WithDescription("Show all configuration")
            .WithExample("config", "show")
            .WithExample("config", "path");

        config.AddCommand<ModelsCommand>("models")
            .WithDescription("List available models from configured providers")
            .WithExample("models")
            .WithExample("models", "--provider", "openai")
            .WithExample("models", "--json");

        config.AddCommand<DoctorCommand>("doctor")
            .WithDescription("Diagnose configuration and connectivity issues")
            .WithExample("doctor")
            .WithExample("doctor", "--verbose");

        config.AddCommand<UpdateCommand>("update")
            .WithDescription("Check for and install updates")
            .WithExample("update")
            .WithExample("update", "--check");

        config.AddCommand<McpCommand>("mcp")
            .WithDescription("Sign in to MCP servers that protect themselves (OAuth)")
            .WithExample("mcp", "list")
            .WithExample("mcp", "login", "<server>")
            .WithExample("mcp", "logout", "<server>");

        config.AddCommand<SessionsCommand>("sessions")
            .WithDescription("List and manage conversation sessions")
            .WithExample("sessions")
            .WithExample("sessions", "list")
            .WithExample("sessions", "delete", "<session-id>");
    });

    // A prompt that starts with a dash (a bullet list) is a value, not an option - see PromptArguments.
    return await app.RunAsync(PromptArguments.Normalize(args));
}
catch (Exception ex) when (args.Contains("--server") && args.Contains("run"))
{
    // In server mode stdout is the protocol channel, so a failure raised before the command runs is a wire event too.
    await ServerStartFailure.ReportAsync(ex, Console.Out, Console.Error);
    return 1;
}
catch (Exception ex) when (args.Contains("--json") && args.Contains("run"))
{
    // `run --json` promises a JSON document on stdout, failures included — also one raised before the command runs.
    Console.WriteLine(RunOutcome.FailureJson(RunOutcome.ErrorReason, ex.Message, 0));
    return RunOutcome.Error;
}
catch (InvalidOperationException ex) when (ex.Message.Contains("provider configured"))
{
    // Configuration error - show user-friendly message
    AnsiConsole.MarkupLine("[red]Configuration Error[/]");
    AnsiConsole.WriteLine();
    AnsiConsole.WriteLine(ex.Message);
    return 1;
}
catch (Exception ex)
{
    // Unexpected error - show details for debugging
    AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
#if DEBUG
    AnsiConsole.WriteException(ex);
#endif
    return 1;
}
