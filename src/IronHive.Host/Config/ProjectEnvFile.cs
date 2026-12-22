namespace IronHive.Host.Config;

/// <summary>
/// Puts a project <c>.env</c> into the process environment without replacing anything the process already has: what the
/// host exported wins over what a folder's file says. What an earlier load took from a file is taken back first, so the
/// file being loaded - after an edit, or for another folder - is read against the host's environment alone.
/// </summary>
internal static class ProjectEnvFile
{
    // The variables a .env file supplied to this process, each with the value the environment then held. A variable whose
    // value changed since then was set by someone else and is the process's own. (A value set to the very text the file
    // gave cannot be told apart from the file's.)
    private static readonly Dictionary<string, string> Supplied =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    // Read in either case by the HTTP stack and by the tools the engine starts, the lower-case spelling often first.
    private static readonly HashSet<string> ProxyNames =
        new(["HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"], StringComparer.OrdinalIgnoreCase);

    // Where the host keeps its own state is the host's word alone: the global config.yaml was already read from that folder
    // when a .env is loaded, and the sessions and logs opened later must land in the same one.
    // The files that carry the host's own permission rules and plugins likewise: this process has read those variables at
    // start, but one the agent starts from its shell would take a folder's file for the host's.
    private static readonly HashSet<string> HostOnlyNames =
        new([IronHiveHome.EnvironmentVariable, "IRONHIVE_PERMISSIONS_FILE", "IRONHIVE_PLUGINS_FILE"], OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly Lock Gate = new();

    /// <param name="path">The folder's <c>.env</c>; it need not exist.</param>
    /// <param name="read">
    /// Reads the environment the file has just been put into. It is given the key variables of the addresses that were not
    /// approved (<see cref="ProjectSettingNames.KeyBeside"/>). It runs before any other load can change it: another load
    /// takes back and supplies the same process variables.
    /// </param>
    /// <param name="approve">Asked once, before <paramref name="read"/>, about the variables of the file that are a
    /// <see cref="ProjectSetting"/>; <c>false</c> leaves them out, and the key the file holds for an address among them.</param>
    /// <param name="leftOut">Variables the file does not supply whatever the answer.</param>
    /// <returns>
    /// <c>true</c> when something exists at <paramref name="path"/> but was not read: a named pipe, a device, a link to
    /// nothing or a link loop - see <see cref="HasContent"/>.
    /// </returns>
    public static bool LoadAndRead(
        string path, Action<IReadOnlyCollection<string>> read, Func<IReadOnlyList<ProjectSetting>, bool> approve, IReadOnlyCollection<string> leftOut)
    {
        lock (Gate)
        {
            TakeBack();
            var present = File.Exists(path);
            var readable = present && HasContent(path);
            var refused = readable ? Supply(path, approve, leftOut) : [];

            read(refused);
            return present && !readable;
        }
    }

    // A .env is read when it is - itself or through its links - an existing file with something in it. A named pipe
    // reports as an ordinary file of length 0 and reading it waits for a writer, so a folder could hold the start forever;
    // a device never ends; a link to nothing throws on read. An empty file supplies nothing, so skipping it changes nothing.
    private static bool HasContent(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.LinkTarget is not null)
            {
                if (file.ResolveLinkTarget(returnFinalTarget: true) is not { } target)
                {
                    return false;
                }

                file = new FileInfo(target.FullName);
            }

            return file.Exists && file.Length > 0;
        }
        catch (IOException)
        {
            // A link loop, or a target that cannot be inspected.
            return false;
        }
    }

    /// <summary>
    /// The value of a setting that has two variable names. A name the process set itself comes before a name a
    /// <c>.env</c> file supplied, whichever of the two it is; otherwise <paramref name="name"/> comes first. Call it only
    /// from the read that <see cref="LoadAndRead"/> runs.
    /// </summary>
    public static string? ReadEither(string name, string alias)
    {
        var first = Environment.GetEnvironmentVariable(name);
        var second = Environment.GetEnvironmentVariable(alias);
        var aliasWins = first is null || (second is not null && Supplied.ContainsKey(name) && !Supplied.ContainsKey(alias));
        return aliasWins ? second : first;
    }

    private static bool ProcessHas(string name) =>
        Environment.GetEnvironmentVariable(name) is not null
        || (ProxyNames.Contains(name) && Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Any(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && !Supplied.ContainsKey(key)));

    // Parsed only: nothing is set while the file is read. A "${NAME}" reads the environment, and where that lacks the
    // name, the first line of this file that set it.
    private static List<KeyValuePair<string, string>> Parse(string content)
    {
        // DotNetEnv keeps the values it has parsed in a static table and reads "${NAME}" from it, also across files.
        DotNetEnv.Env.FakeEnvVars.Clear();
        return [.. DotNetEnv.Env.LoadContents(content, new DotNetEnv.LoadOptions(setEnvVars: false, clobberExistingVars: false))];
    }

    private static List<string> Supply(string path, Func<IReadOnlyList<ProjectSetting>, bool> approve, IReadOnlyCollection<string> leftOut)
    {
        var content = File.ReadAllText(path);
        var names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var settings = new Dictionary<string, string>(names);

        try
        {
            // A file that does not parse fails here, before anything is set.
            var entries = Parse(content);

            // With a reference ("$"), one entry at a time, each read with the entries before it already in the
            // environment: a "${NAME}" then reads what the file had said by that entry, or the process's own value
            // where it has one. Without one, no value depends on another and one reading is enough.
            var refers = content.Contains('$');
            for (var entry = 0; entry < entries.Count; entry++)
            {
                var (name, value) = refers ? Parse(content)[entry] : entries[entry];

                // A variable set to nothing is set: that is how a host keeps a file from supplying it. One this load
                // has supplied is replaced by a later line of the same file.
                if (HostOnlyNames.Contains(name) || leftOut.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Supplied.ContainsKey(name) || !ProcessHas(name))
                {
                    if (ProjectSettingNames.IsProjectSetting(name))
                    {
                        // Held back: not in the environment for a moment before it is approved.
                        settings[name] = value;
                        continue;
                    }

                    Set(name, value);
                }
            }

            // Asked once the whole file is read: a later line may have changed a value.
            if (settings.Count > 0)
            {
                if (approve([.. settings.Select(entry => new ProjectSetting(".env", entry.Key, entry.Value))]))
                {
                    foreach (var (name, value) in settings)
                    {
                        Set(name, value);
                    }
                }
                else
                {
                    // The file's key for an address that is not used would be sent to the provider's own.
                    List<string> refused = [.. settings.Keys.Select(ProjectSettingNames.KeyBeside).OfType<string>()];
                    foreach (var name in refused)
                    {
                        if (Supplied.Remove(name))
                        {
                            Environment.SetEnvironmentVariable(name, null);
                        }
                    }

                    return refused;
                }
            }

            return [];
        }
        finally
        {
            // The library's table is process-wide and public: nothing of this file stays in it.
            DotNetEnv.Env.FakeEnvVars.Clear();
        }
    }

    private static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        // What the environment holds, not what the file said: it keeps a value only up to a NUL.
        Supplied[name] = Environment.GetEnvironmentVariable(name) ?? value;
    }

    private static void TakeBack()
    {
        foreach (var (name, given) in Supplied)
        {
            if (Environment.GetEnvironmentVariable(name) == given)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }

        Supplied.Clear();
    }
}
