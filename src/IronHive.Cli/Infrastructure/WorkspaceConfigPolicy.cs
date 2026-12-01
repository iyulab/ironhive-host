namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Whether this run reads the working folder as configuration, decided once at start-up.
/// </summary>
/// <remarks>
/// <para>
/// The working folder is what the agent edits, and its content can arrive from outside (an upload, a checkout, a restore).
/// By default the host lets that content configure the engine: <c>.ironhive/config.yaml</c>, <c>.env</c>,
/// <c>.ironhive/permissions.*</c>, <c>.ironhive/plugins.*</c> and a <c>plugins.*</c> file at the folder root (an entry there
/// names a program to start). A host that runs the agent in such a folder starts it with <c>--no-workspace-config</c> or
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

    private WorkspaceConfigPolicy(bool skipsWorkingFolder) => SkipsWorkingFolder = skipsWorkingFolder;

    /// <summary>The default: the working folder configures the run, as it always has.</summary>
    public static WorkspaceConfigPolicy ReadWorkingFolder { get; } = new(false);

    /// <summary>The working folder is not read as configuration.</summary>
    public static WorkspaceConfigPolicy SkipWorkingFolder { get; } = new(true);

    /// <summary>True when no configuration is read from the working folder.</summary>
    public bool SkipsWorkingFolder { get; }

    /// <summary>
    /// Decides from the command-line tokens and the value of <see cref="EnvironmentVariable"/>. The option counts only
    /// before a bare <c>--</c>. The variable fails closed: unset, empty, <c>0</c> and <c>false</c> mean off; any other
    /// value (<c>1</c>, <c>true</c>, a misspelling of either) turns the switch on, because a host that wrote the variable
    /// meant to be protected.
    /// </summary>
    public static WorkspaceConfigPolicy From(IEnumerable<string> arguments, string? environmentValue)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        foreach (var argument in arguments)
        {
            if (argument == "--")
            {
                break;
            }

            if (string.Equals(argument, OptionName, StringComparison.Ordinal))
            {
                return SkipWorkingFolder;
            }
        }

        var value = environmentValue?.Trim();
        var off = string.IsNullOrEmpty(value)
            || string.Equals(value, "0", StringComparison.Ordinal)
            || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        return off ? ReadWorkingFolder : SkipWorkingFolder;
    }

    /// <summary>What a run with the switch on did not read, as one line for stderr.</summary>
    public static string Notice =>
        "Working-folder configuration is not read (--no-workspace-config): .env, .ironhive/config.yaml, .ironhive/permissions.*, " +
        ".ironhive/plugins.* and plugins.* are skipped; a relative skills.roots entry or delegation.agentsDirectory is refused.";
}
