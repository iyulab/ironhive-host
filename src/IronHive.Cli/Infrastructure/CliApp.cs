using IronHive.Cli.Commands;
using Spectre.Console.Cli;

namespace IronHive.Cli.Infrastructure;

/// <summary>The command line the <c>ironhive</c> program parses: its commands and its parsing rules, in one place a test can run.</summary>
internal static class CliApp
{
    /// <summary>Configures <paramref name="config"/> for the program run with <paramref name="args"/>; a failure the command
    /// line raises in a machine format is written to <paramref name="stdout"/> and in text to <paramref name="stderr"/> (the process's own when not given).</summary>
    public static void Configure(IConfigurator config, string version, IReadOnlyList<string> args, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        config.SetApplicationName("ironhive");
        config.SetApplicationVersion(version);

        // An option no command declares is refused, not dropped: a misspelt --permissions-file would otherwise run on the
        // working folder's rules while the host believes it supplied its own.
        config.UseStrictParsing();
        config.SetExceptionHandler((ex, _) => CommandLineFailure.Report(ex, args, stdout ?? Console.Out, stderr ?? Console.Error));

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

        config.AddBranch("plugin", plugin =>
        {
            plugin.SetDescription("Install plugins: MCP servers, hooks and skills in one bundle, in the layout of Claude Code");
            plugin.AddCommand<PluginInstallCommand>("install")
                .WithDescription("Install a plugin from a git repository, a folder or a marketplace")
                .WithExample("plugin", "install", "owner/repo")
                .WithExample("plugin", "install", "https://git.example.com/tools.git", "--ref", "v1.2.0", "--path", "clients/agent")
                .WithExample("plugin", "install", "deploy@company", "--config", "server_url=https://deploy.example.com");
            plugin.AddCommand<PluginListCommand>("list")
                .WithDescription("Show the installed plugins and what each brings");
            plugin.AddCommand<PluginUpdateCommand>("update")
                .WithDescription("Bring one plugin, or all, to what its source holds now")
                .WithExample("plugin", "update")
                .WithExample("plugin", "update", "deploy");
            plugin.AddCommand<PluginConfigureCommand>("configure")
                .WithDescription("Change the values a plugin asked for")
                .WithExample("plugin", "configure", "deploy", "server_url=https://deploy.example.com");
            plugin.AddCommand<PluginRemoveCommand>("remove")
                .WithDescription("Remove a plugin with everything it brought");
            plugin.AddCommand<PluginMarketplaceCommand>("marketplace")
                .WithDescription("List, add or remove marketplaces: repositories that list plugins")
                .WithExample("plugin", "marketplace", "add", "owner/repo")
                .WithExample("plugin", "marketplace", "remove", "company");
        });

        config.AddCommand<SessionsCommand>("sessions")
            .WithDescription("List and manage conversation sessions")
            .WithExample("sessions")
            .WithExample("sessions", "list")
            .WithExample("sessions", "delete", "<session-id>");
    }
}
