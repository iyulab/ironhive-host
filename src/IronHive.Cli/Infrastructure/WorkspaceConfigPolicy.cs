using IronHive.Agent.Mcp;
using IronHive.Agent.Permissions;
using IronHive.Cli.Hooks;
using IronHive.Cli.Plugins;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Whether this run reads the working folder as configuration, decided once at start-up.
/// </summary>
/// <remarks>
/// <para>
/// The working folder is what the agent edits, and its content can arrive from outside (an upload, a checkout, a restore).
/// By default the host lets that content configure the engine, after asking about its addresses and programs (<see cref="WorkspaceTrust"/>): <c>.ironhive/config.yaml</c>, <c>.env</c>,
/// <c>.ironhive/permissions.*</c>, <c>.ironhive/hooks.json</c>, <c>.ironhive/plugins.*</c> and a <c>plugins.*</c> file at the folder root
/// (an entry there names a program to start). A host that runs the agent in such a folder starts it with <c>--no-workspace-config</c> or
/// <c>IRONHIVE_NO_WORKSPACE_CONFIG=1</c>: none of those files is opened, a relative <c>skills.roots</c> entry or
/// <c>delegation.agentsDirectory</c> is refused instead of resolved against the folder (a <c>skills.roots</c> entry may start with <c>~</c> or be absolute; the agents directory must be absolute), and the global
/// <c>~/.ironhive/config.yaml</c> and the process environment configure the run alone.
/// </para>
/// <para>
/// The answer is computed once, from the command-line tokens and the process environment as they were at start, and every
/// reader asks this object; nothing re-reads the variable later, so no file the folder holds can turn the switch off.
/// The folder's <c>AGENTS.md</c> is not configuration: it is the project's instructions and still reaches the model.
/// </para>
/// </remarks>
public sealed class WorkspaceConfigPolicy
{
    /// <summary>The <c>run</c> option that skips the working folder's configuration.</summary>
    public const string OptionName = "--no-workspace-config";

    /// <summary>The environment variable with the same meaning, for every command.</summary>
    public const string EnvironmentVariable = "IRONHIVE_NO_WORKSPACE_CONFIG";

    /// <summary>The <c>run</c> option that names the host's own MCP plugins file.</summary>
    public const string PluginsFileOptionName = "--plugins-file";

    /// <summary>The environment variable with the same meaning as <see cref="PluginsFileOptionName"/>, for every command.</summary>
    public const string PluginsFileEnvironmentVariable = "IRONHIVE_PLUGINS_FILE";

    /// <summary>The <c>run</c> option that names the host's own permission file.</summary>
    public const string PermissionsFileOptionName = "--permissions-file";

    /// <summary>The environment variable with the same meaning as <see cref="PermissionsFileOptionName"/>, for every command.</summary>
    public const string PermissionsFileEnvironmentVariable = "IRONHIVE_PERMISSIONS_FILE";

    private WorkspaceConfigPolicy(bool skipsWorkingFolder, string? pluginsFile = null, string? permissionsFile = null, WorkspaceTrust? trust = null, PluginSet? installed = null)
    {
        Trust = trust;
        Installed = installed ?? PluginSet.None;
        SkipsWorkingFolder = skipsWorkingFolder;
        PluginsFile = pluginsFile;
        PermissionsFile = permissionsFile;
    }

    /// <summary>The default: the working folder configures the run, except for what only <see cref="Trust"/> lets through.</summary>
    public static WorkspaceConfigPolicy ReadWorkingFolder { get; } = new(false);

    /// <summary>The working folder is not read as configuration.</summary>
    public static WorkspaceConfigPolicy SkipWorkingFolder { get; } = new(true);

    /// <summary>
    /// The approval of what the folder may not decide by itself: provider addresses, key sources, proxies, what started programs
    /// load, and its MCP servers. Null approves none of it.
    /// </summary>
    public WorkspaceTrust? Trust { get; }

    /// <summary>The same policy with <paramref name="trust"/> as the approval of the folder's addresses and programs.</summary>
    public WorkspaceConfigPolicy WithTrust(WorkspaceTrust? trust) => new(SkipsWorkingFolder, PluginsFile, PermissionsFile, trust, Installed);

    /// <summary>
    /// The plugins the person installed (<c>ironhive plugin install</c>). They are the person's own, so the working folder's switch
    /// does not turn them off; a run whose host named its servers (<see cref="PluginsFile"/>) has none of them, whole.
    /// </summary>
    internal PluginSet Installed { get; }

    /// <summary>The same policy with the plugins installed in <paramref name="home"/>.</summary>
    internal WorkspaceConfigPolicy WithInstalled(string home, string project) => PluginsFile is not null ? this
        : new(SkipsWorkingFolder, PluginsFile, PermissionsFile, Trust, PluginSet.Load(home, project));

    /// <summary>
    /// The MCP plugins this run connects: the file the host named, otherwise the installed plugins' and the folder's as far as it is
    /// read and approved. Null when the run reads none. A host file that cannot be read throws.
    /// </summary>
    internal McpPluginsConfig? ReadPlugins() =>
        PluginsFile is { } hostFile ? AgentLoopFactory.ReadHostPluginsFile(hostFile)
        : Installed.Join(SkipsWorkingFolder ? null : Trust?.ReadPlugins());

    /// <summary>
    /// The hooks of this run: the ones in the IronHive home, the installed plugins', then the folder's as far as they are read and approved. The home's file
    /// is the person's own, so one that cannot be read fails the start - a check they wrote would otherwise silently not run.
    /// </summary>
    /// <exception cref="InvalidOperationException">The home's file cannot be used.</exception>
    internal IReadOnlyList<(string File, HooksFile Content)> ReadHooks(string home)
    {
        var path = Path.Combine(home, HooksFile.Name);
        var hooks = new List<(string File, HooksFile Content)>();
        if (File.Exists(path))
        {
            try
            {
                hooks.Add((path, HooksFile.Parse(File.ReadAllBytes(path))));
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"{path} cannot be used: {ex.Message}", ex);
            }
        }

        hooks.AddRange(Installed.Hooks);
        if (!SkipsWorkingFolder && Trust is { } trust)
        {
            hooks.Add((WorkspaceTrust.HooksFileName, trust.ReadHooks()));
        }

        return hooks;
    }

    /// <summary>True when no configuration is read from the working folder.</summary>
    public bool SkipsWorkingFolder { get; }

    /// <summary>
    /// The MCP plugins file the host named, as written; null when it named none. When set it is the only plugin source of the
    /// run, with or without <see cref="SkipsWorkingFolder"/>: the working folder's plugin files are not read beside it. The
    /// path is checked where the plugins are loaded (it must be absolute and exist), so a bad value fails the start there.
    /// </summary>
    public string? PluginsFile { get; }

    /// <summary>
    /// The same policy with <paramref name="pluginsFile"/> as the host's plugins file; null names none. A value that is blank is
    /// kept as given, so that the load refuses it - a host that wrote the option meant to supply plugins.
    /// </summary>
    public WorkspaceConfigPolicy WithPluginsFile(string? pluginsFile) =>
        pluginsFile is null && PluginsFile is null ? this : new(SkipsWorkingFolder, pluginsFile, PermissionsFile, Trust, Installed);

    /// <summary>
    /// The permission file the host named, as written; null when it named none. When set it is the only source of the run's
    /// permission rules, with or without <see cref="SkipsWorkingFolder"/>: the working folder's permission file and the
    /// <c>permissions</c> section of <c>config.yaml</c> (global or project) are not used beside it. The path is checked where
    /// the configuration is loaded (it must be absolute and exist), so a bad value fails the start there. Under
    /// <see cref="SkipsWorkingFolder"/> a rule in it that allows a <c>git</c> command still asks (<see cref="AskBeforeGit"/>).
    /// </summary>
    public string? PermissionsFile { get; }

    /// <summary>
    /// The same policy with <paramref name="permissionsFile"/> as the host's permission file; null names none. A blank value
    /// is kept as given, so that the load refuses it.
    /// </summary>
    public WorkspaceConfigPolicy WithPermissionsFile(string? permissionsFile) =>
        permissionsFile is null && PermissionsFile is null ? this : new(SkipsWorkingFolder, PluginsFile, permissionsFile, Trust, Installed);

    /// <summary>
    /// Decides from the command-line tokens and the value of <see cref="EnvironmentVariable"/>. The option counts only
    /// before a bare <c>--</c>. The variable fails closed: unset, empty, <c>0</c> and <c>false</c> mean off; any other
    /// value (<c>1</c>, <c>true</c>, a misspelling of either) turns the switch on, because a host that wrote the variable
    /// meant to be protected.
    /// </summary>
    public static WorkspaceConfigPolicy From(
        IEnumerable<string> arguments,
        string? environmentValue,
        string? pluginsFileEnvironmentValue = null,
        string? permissionsFileEnvironmentValue = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var skips = false;
        string? pluginsFile = null;
        string? permissionsFile = null;
        // Read the tokens the way the parser will: a prompt value that begins with a dash ("-p '--permissions-file=... '")
        // is the prompt, never an option of this run.
        var tokens = PromptArguments.Normalize([.. arguments]).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var argument = tokens[i];
            if (argument == "--")
            {
                break;
            }

            if (string.Equals(argument, OptionName, StringComparison.Ordinal))
            {
                skips = true;
            }
            else if (TryReadAttached(argument, OptionName, out var flag))
            {
                // Fails closed, as the variable does: only an explicit false leaves the switch off.
                skips = !string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase);
            }
            else if (TryReadValue(tokens, ref i, PluginsFileOptionName, out var plugins))
            {
                pluginsFile = plugins;
            }
            else if (TryReadValue(tokens, ref i, PermissionsFileOptionName, out var permissions))
            {
                permissionsFile = permissions;
            }
        }

        if (!skips)
        {
            var value = environmentValue?.Trim();
            var off = string.IsNullOrEmpty(value)
                || string.Equals(value, "0", StringComparison.Ordinal)
                || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            skips = !off;
        }

        // The option wins over the variable; an unset or empty variable names nothing.
        var policy = skips ? SkipWorkingFolder : ReadWorkingFolder;
        return policy
            .WithPluginsFile(pluginsFile ?? Named(pluginsFileEnvironmentValue))
            .WithPermissionsFile(permissionsFile ?? Named(permissionsFileEnvironmentValue));
    }

    private static string? Named(string? environmentValue) =>
        string.IsNullOrWhiteSpace(environmentValue) ? null : environmentValue.Trim();

    // "--option value", "--option=value" or "--option:value" - every form the parser accepts. The value is the next token, whatever it looks like; a missing one reads as an
    // empty value (the parser refuses it).
    internal static bool TryReadValue(List<string> tokens, ref int index, string option, out string value)
    {
        var argument = tokens[index];
        if (string.Equals(argument, option, StringComparison.Ordinal))
        {
            value = index + 1 < tokens.Count ? tokens[++index] : string.Empty;
            return true;
        }

        return TryReadAttached(argument, option, out value);
    }

    private static bool TryReadAttached(string argument, string option, out string value)
    {
        if (argument.Length > option.Length && argument[option.Length] is '=' or ':'
            && argument.StartsWith(option, StringComparison.Ordinal))
        {
            value = argument[(option.Length + 1)..];
            return true;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>What a run with the switch on did not read, as one line for stderr.</summary>
    public static string Notice =>
        "Working-folder configuration is not read (--no-workspace-config): .env, .ironhive/config.yaml, .ironhive/permissions.*, " +
        ".ironhive/plugins.*, plugins.* and .ironhive/hooks.json are skipped; a relative skills.roots entry or delegation.agentsDirectory is refused; " +
        "a shell rule that allows a git command asks instead (git follows the folder's own .git configuration).";

    /// <summary>The warning for <c>--auto-commit</c> under the switch: the host itself runs git in the folder.</summary>
    public static string AutoCommitWarning =>
        "--auto-commit runs git in the working folder, and git follows that folder's .git configuration (filters, fsmonitor, " +
        "hooks), which --no-workspace-config does not cover.";

    /// <summary>
    /// With the switch on, turns every shell rule that allows a <c>git</c> command into one that asks. <c>git</c> reads the
    /// repository's own configuration, and a copied <c>.git</c> folder can name programs it starts on a plain
    /// <c>git status</c> (an fsmonitor hook, a clean filter) - so the folder would still configure what runs. Deny and ask
    /// rules, and every other allow rule, stay as they are. With the switch off nothing changes.
    /// </summary>
    public void AskBeforeGit(PermissionConfig permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        if (!SkipsWorkingFolder)
        {
            return;
        }

        permissions.Bash = [.. permissions.Bash.Select(rule => rule.Action == PermissionAction.Allow && NamesGit(rule.Pattern)
            ? rule with { Action = PermissionAction.Ask, Reason = "git follows the working folder's .git configuration" }
            : rule)];
    }

    // "git", "git status", "git *", "git*" - the first word of the command is git.
    private static bool NamesGit(string pattern)
    {
        var text = pattern.TrimStart();
        return text.StartsWith("git", StringComparison.Ordinal)
            && (text.Length == 3 || text[3] is ' ' or '\t' or '*');
    }
}
