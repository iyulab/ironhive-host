using System.ComponentModel;
using IronHive.Agent.Mcp;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Signing in to MCP servers that protect themselves (OAuth).
/// Usage: ironhive mcp login &lt;server&gt; | ironhive mcp logout &lt;server&gt; | ironhive mcp list
/// </summary>
public sealed class McpCommand : AsyncCommand<McpCommand.Settings>
{
    private readonly WorkspaceConfigPolicy _workspace;

    /// <summary>Creates the command for a run whose plugin source <paramref name="workspace"/> decides.</summary>
    public McpCommand(WorkspaceConfigPolicy workspace)
    {
        _workspace = workspace;
    }

    /// <summary>The arguments of <c>ironhive mcp</c>.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>login, logout or list.</summary>
        [CommandArgument(0, "[action]")]
        [Description("Action: list (default), login <server>, logout <server>")]
        [DefaultValue("list")]
        public string Action { get; init; } = "list";

        /// <summary>The plugin's name in the plugins file.</summary>
        [CommandArgument(1, "[server]")]
        [Description("The server's name in the plugins file")]
        public string? Server { get; init; }

        /// <summary>Print the sign-in address without opening a browser.</summary>
        [CommandOption("--no-browser")]
        [Description("Print the sign-in address instead of opening a browser")]
        public bool NoBrowser { get; init; }
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var interrupt = new ConsoleInterrupt(cancellationToken);

        try
        {
            var plugins = McpSignInActions.ReadPlugins(_workspace);
            var tokens = McpSignInActions.TokenDirectory();
            return settings.Action.ToLowerInvariant() switch
            {
                "login" => await McpSignInActions.LoginAsync(
                    plugins, settings.Server, tokens, new BrowserSignInPrompt(Console.Error, !settings.NoBrowser), Console.Out, Console.Error, interrupt.Token),
                "logout" => McpSignInActions.Logout(plugins, settings.Server, tokens, Console.Out, Console.Error),
                "list" => McpSignInActions.List(plugins, tokens, Console.Out),
                _ => McpSignInActions.Unknown(settings.Action, Console.Error),
            };
        }
        catch (OperationCanceledException) when (interrupt.Token.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync("Cancelled: no sign-in was completed.");
            return RunOutcome.Cancelled;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException)
        {
            // The plugins file the host named cannot be read, or the home folder is not usable.
            await Console.Error.WriteLineAsync($"Error: {ex.Message}");
            return 1;
        }
    }
}

/// <summary>What <c>ironhive mcp</c> does, apart from the console it writes to.</summary>
internal static class McpSignInActions
{
    /// <summary>What a run that cannot ask tells its reader, after the plugin's name.</summary>
    internal const string Hint = "Sign in once with `ironhive mcp login {plugin}`, then start again.";

    /// <summary>The folder the tokens are kept in: under the host's own home, never the working folder.</summary>
    internal static string TokenDirectory() => Path.Combine(IronHiveHome.Resolve(), "mcp-auth");

    /// <summary>The plugins this run would connect, by the same rule the engine uses; null when it reads none.</summary>
    internal static McpPluginsConfig? ReadPlugins(WorkspaceConfigPolicy workspace) => workspace.ReadPlugins();

    internal static async Task<int> LoginAsync(
        McpPluginsConfig? plugins, string? server, string tokenDirectory, IMcpSignInPrompt prompt, TextWriter output, TextWriter error,
        CancellationToken cancellationToken)
    {
        if (Find(plugins, server, error) is not { } entry)
        {
            return 1;
        }

        await using var manager = new McpPluginManager
        {
            SignIn = new McpSignInOptions { TokenDirectory = tokenDirectory, Prompt = prompt },
        };
        try
        {
            // One attempt, here and now: this command is the only place a person is asked.
            await manager.SignInAsync(entry.Name, entry.Config with { AutoReconnect = false }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync($"Error: '{entry.Name}' is not signed in: {Causes(ex)}");
            return 1;
        }

        // The sign-in stands whether or not the server then lists its tools.
        string tools;
        try
        {
            tools = $"{(await manager.GetToolsAsync(entry.Name, cancellationToken)).Count} tools";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            tools = $"its tools could not be listed: {ex.Message}";
        }

        await output.WriteLineAsync(McpSignInTokens.Exists(tokenDirectory, entry.Config.Url!)
            ? $"Signed in to '{entry.Name}' ({tools})."
            : $"'{entry.Name}' connected without asking for a sign-in ({tools}).");
        return 0;
    }

    internal static int Logout(McpPluginsConfig? plugins, string? server, string tokenDirectory, TextWriter output, TextWriter error)
    {
        if (Find(plugins, server, error) is not { } entry)
        {
            return 1;
        }

        output.WriteLine(McpSignInTokens.Remove(tokenDirectory, entry.Config.Url!)
            ? $"Signed out of '{entry.Name}'."
            : $"'{entry.Name}' was not signed in.");
        return 0;
    }

    internal static int List(McpPluginsConfig? plugins, string tokenDirectory, TextWriter output)
    {
        var http = (plugins?.Plugins ?? new Dictionary<string, McpPluginConfig>())
            .Where(p => p.Value.Transport == McpTransportType.Http && !string.IsNullOrWhiteSpace(p.Value.Url))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
        if (http.Count == 0)
        {
            output.WriteLine("No HTTP MCP servers are configured.");
            return 0;
        }

        foreach (var (name, config) in http)
        {
            var shown = Shown(config.Url!);
            var state = config.Headers is { Count: > 0 } || config.HeaderSources is { Count: > 0 }
                ? (config.OAuth is null ? "uses its own headers" : SignedIn(tokenDirectory, config))
                : SignedIn(tokenDirectory, config);
            output.WriteLine($"{name}  {shown}  {state}");
        }

        return 0;
    }

    /// <summary>An address without what can be a credential in it: scheme, host, port and path only.</summary>
    internal static string Shown(string address)
    {
        var url = new Uri(address);
        return new UriBuilder(url.Scheme, url.Host, url.Port, url.AbsolutePath).Uri.AbsoluteUri;
    }

    internal static int Unknown(string action, TextWriter error)
    {
        error.WriteLine($"Error: unknown action '{action}'. Use: ironhive mcp list | login <server> | logout <server>");
        return 1;
    }

    // The outer message of a failed request says only that it failed; the cause (refused, timed out, a name that does not
    // resolve) is further in.
    private static string Causes(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null && messages.Count < 4; current = current.InnerException)
        {
            if (!messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message);
            }
        }

        return string.Join(" <- ", messages);
    }

    private static string SignedIn(string tokenDirectory, McpPluginConfig config) =>
        McpSignInTokens.Exists(tokenDirectory, config.Url!) ? "signed in" : "not signed in";

    private static (string Name, McpPluginConfig Config)? Find(McpPluginsConfig? plugins, string? server, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            error.WriteLine("Error: name the server: ironhive mcp login <server>");
            return null;
        }

        if (plugins is null || !plugins.Plugins.TryGetValue(server, out var config))
        {
            var known = plugins?.Plugins.Where(p => p.Value.Transport == McpTransportType.Http).Select(p => p.Key).Order(StringComparer.Ordinal).ToList() ?? [];
            error.WriteLine(known.Count > 0
                ? $"Error: no MCP server named '{server}' in the plugins this run reads. HTTP servers: {string.Join(", ", known)}"
                : $"Error: no MCP server named '{server}': this run reads no HTTP MCP servers.");
            return null;
        }

        if (config.Transport != McpTransportType.Http || string.IsNullOrWhiteSpace(config.Url))
        {
            error.WriteLine($"Error: '{server}' is not an HTTP server; only an HTTP server is signed in to.");
            return null;
        }

        return (server, config);
    }
}
