using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IronHive.Agent.Mcp;
using IronHive.Cli.Services;
using IronHive.Host.Config;

namespace IronHive.Cli.Infrastructure;

/// <summary>Whether a run asks a person about the working folder's own addresses and programs.</summary>
public enum WorkspaceTrustMode
{
    /// <summary>Nobody watches the run (<c>run</c>, <c>-p</c>, redirected input): they are not used, approved before or not.</summary>
    Unattended,

    /// <summary>A command that does not ask: it uses what was approved before.</summary>
    Remembered,

    /// <summary>A person is at the terminal: asked the first time, and again when they change.</summary>
    Ask,
}

/// <summary>What one file of the folder brings, as text to show a person.</summary>
/// <param name="File">The file, relative to the folder.</param>
/// <param name="Changed">Whether something else in this file was approved in this folder before.</param>
/// <param name="Lines">Each setting, or each server with what is started or connected to.</param>
public sealed record WorkspaceRequest(string File, bool Changed, IReadOnlyList<string> Lines);

/// <summary>
/// The approval of what a working folder may not decide by itself: where requests and keys go (<see cref="ProjectSetting"/>) and
/// which MCP servers start (<c>.ironhive/plugins.*</c>, <c>plugins.*</c>). An approval holds for one folder and one content, is
/// kept in the IronHive home, and is checked again at every use - so an edit made meanwhile, by the agent or by anyone, is not covered.
/// </summary>
public sealed class WorkspaceTrust
{
    /// <summary>The file in the IronHive home that remembers the approvals: digests only, no setting and no key.</summary>
    internal const string StoreFileName = "approved-folders.json";

    private static readonly JsonSerializerOptions StoreFormat = new() { WriteIndented = true };

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly string _folder;
    private readonly string _home;
    private readonly WorkspaceTrustMode _mode;
    private readonly Func<IReadOnlyList<WorkspaceRequest>, bool> _ask;
    private readonly TextWriter _notices;
    private readonly HashSet<(string File, string Digest)> _approved = [];
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    /// <param name="folder">The working folder.</param>
    /// <param name="home">The IronHive home, where approvals are kept.</param>
    /// <param name="mode">Whether this run asks.</param>
    /// <param name="ask">Asks the person; only called in <see cref="WorkspaceTrustMode.Ask"/>.</param>
    /// <param name="notices">Where one line says what is not used (stderr).</param>
    public WorkspaceTrust(string folder, string home, WorkspaceTrustMode mode, Func<IReadOnlyList<WorkspaceRequest>, bool> ask, TextWriter notices)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(home);
        _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        _home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        _mode = mode;
        _ask = ask;
        _notices = notices;
    }

    /// <summary>
    /// The mode of a command line. Only what starts the interactive chat, and <c>mcp login</c>, ask, and only at a terminal.
    /// Read from the tokens because the configuration is loaded before they are parsed; an unclear one does not ask.
    /// </summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="atTerminal">Whether standard input and output both are a terminal.</param>
    public static WorkspaceTrustMode ModeFor(IEnumerable<string> arguments, bool atTerminal)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var tokens = PromptArguments.Normalize([.. arguments]);
        if (tokens.Length == 0 || tokens[0].StartsWith('-'))
        {
            return !atTerminal || tokens.Any(AsksForOneRun) ? WorkspaceTrustMode.Unattended
                : tokens.Any(token => token is "-h" or "--help" or "-v" or "--version") ? WorkspaceTrustMode.Remembered
                : WorkspaceTrustMode.Ask;
        }

        return tokens[0] switch
        {
            "run" => WorkspaceTrustMode.Unattended,
            "mcp" when atTerminal && string.Equals(tokens.Skip(1).FirstOrDefault(token => !token.StartsWith('-')), "login", StringComparison.OrdinalIgnoreCase)
                => WorkspaceTrustMode.Ask,
            _ => WorkspaceTrustMode.Remembered,
        };
    }

    // The options that make the default command a one-shot run (OneShotSettings.IsOneShot). Short options can be written
    // together ("-cp"), so any group that holds one counts.
    private static bool AsksForOneRun(string token)
    {
        var name = token.Split('=', ':')[0];
        return name is "--prompt" or "--prompt-file" or "--instructions" or "--instructions-file" or "--output" or "--timeout" or "--auto-commit"
            || (name.Length > 1 && name[0] == '-' && name[1] != '-' && name.AsSpan(1).IndexOfAny('p', 'o') >= 0);
    }

    /// <summary>
    /// Finds what the folder brings and decides on all of it at once: asked, looked up or left out, by the mode. Call it before the
    /// configuration is loaded.
    /// </summary>
    /// <param name="findSettings">Loads the configuration with the given answer to its settings, for what it reports.</param>
    /// <param name="withPlugins">Whether the run would read the folder's plugins file.</param>
    public void Settle(Action<Func<IReadOnlyList<ProjectSetting>, bool>> findSettings, bool withPlugins)
    {
        ArgumentNullException.ThrowIfNull(findSettings);
        var found = new List<(string File, string Digest, IReadOnlyList<string> Lines)>();
        findSettings(settings =>
        {
            found.Add((settings[0].File, Digest(settings), [.. settings.Select(setting => $"{setting.Name} = {setting.Value}")]));
            return false;
        });

        if (withPlugins && PluginsFile() is { } file && !IsTheUsersOwn(file))
        {
            if (_mode == WorkspaceTrustMode.Unattended)
            {
                found.Add((file, string.Empty, []));
            }
            else
            {
                var digest = FileDigest(file);
                var servers = Describe(file);
                if (!string.Equals(FileDigest(file), digest, StringComparison.Ordinal))
                {
                    // Written to while it was read: what would be shown is not what would be approved.
                    Report([file]);
                }
                else if (servers is { Count: > 0 })
                {
                    found.Add((file, digest, servers));
                }
                else
                {
                    // Nothing in it starts; one that cannot be read is reported where it is loaded.
                    _approved.Add((file, digest));
                }
            }
        }

        if (found.Count == 0)
        {
            return;
        }

        if (_mode == WorkspaceTrustMode.Unattended)
        {
            Report([.. found.Select(item => item.File)]);
            return;
        }

        var store = ReadStore();
        var remembered = store.GetValueOrDefault(_folder) ?? [];
        var open = found.Where(item => !string.Equals(remembered.GetValueOrDefault(item.File), item.Digest, StringComparison.Ordinal)).ToList();
        _approved.UnionWith(found.Except(open).Select(item => (item.File, item.Digest)));
        if (open.Count == 0)
        {
            return;
        }

        if (_mode == WorkspaceTrustMode.Remembered)
        {
            Report([.. open.Select(item => item.File)]);
            return;
        }

        if (!_ask([.. open.Select(item => new WorkspaceRequest(item.File, remembered.ContainsKey(item.File), item.Lines))]))
        {
            // The person has just said so.
            _reported.UnionWith(open.Select(item => item.File));
            return;
        }

        foreach (var (name, digest, _) in open)
        {
            _approved.Add((name, digest));
            remembered[name] = digest;
        }

        store[_folder] = remembered;
        WriteStore(store);
    }

    /// <summary>Whether these settings, as they read now, are approved for this run.</summary>
    public bool Approves(IReadOnlyList<ProjectSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_approved.Contains((settings[0].File, Digest(settings))))
        {
            return true;
        }

        Report([settings[0].File]);
        return false;
    }

    /// <summary>The folder's plugins when its file, as it reads now, is approved for this run; none otherwise.</summary>
    internal McpPluginsConfig ReadPlugins()
    {
        if (PluginsFile() is not { } file)
        {
            return new McpPluginsConfig();
        }

        var path = Path.Combine(_folder, file);
        if (IsTheUsersOwn(file))
        {
            return McpPluginsConfigLoader.LoadFromFile(path);
        }

        if (_mode != WorkspaceTrustMode.Unattended && FileDigest(file) is var digest && _approved.Contains((file, digest)))
        {
            var plugins = McpPluginsConfigLoader.LoadFromFile(path);
            // The reader opens the file itself: what it read is what was approved only if the file is still the same.
            if (string.Equals(FileDigest(file), digest, StringComparison.Ordinal))
            {
                return plugins;
            }
        }

        Report([file]);
        return new McpPluginsConfig();
    }

    private string? PluginsFile() => McpPluginsConfigLoader.DefaultPaths.FirstOrDefault(name => File.Exists(Path.Combine(_folder, name)));

    // Started in the home directory, the folder's .ironhive is the user's own.
    private bool IsTheUsersOwn(string file) => PathComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(Path.Combine(_folder, file))), _home);

    private List<string>? Describe(string file)
    {
        try
        {
            return [.. McpPluginsConfigLoader.LoadFromFile(Path.Combine(_folder, file)).Plugins
                .OrderBy(plugin => plugin.Key, StringComparer.Ordinal)
                .Select(plugin => $"{plugin.Key}: {Describe(plugin.Value)}")];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string Describe(McpPluginConfig plugin)
    {
        var parts = new List<string>
        {
            plugin.Transport == McpTransportType.Http
                ? $"connects to {plugin.Url}"
                : "starts " + string.Join(' ', new[] { plugin.Command }.Concat(plugin.Arguments ?? []).Select(Quoted)),
        };
        if (!string.IsNullOrEmpty(plugin.WorkingDirectory))
        {
            parts.Add($"in {Quoted(plugin.WorkingDirectory)}");
        }

        parts.AddRange((plugin.Environment ?? new Dictionary<string, string>()).Select(variable => $"with {variable.Key}={Quoted(variable.Value)}"));
        parts.AddRange((plugin.HeaderSources ?? new Dictionary<string, IMcpHeaderValueSource>())
            .Select(source => $"sends {source.Key} from {(McpHeaderSources.EnvironmentVariableOf(source.Value) is { } variable ? $"your variable {variable}" : "a file")}"));
        // A value written in the file may be a key: only the name of the header is shown.
        parts.AddRange((plugin.Headers ?? new Dictionary<string, string>()).Select(header => $"sends its own {header.Key} header"));
        if (plugin.OAuth is not null)
        {
            parts.Add("signs in with OAuth");
        }

        if (plugin.TrustReadOnlyHints)
        {
            parts.Add("runs the tools it calls read-only WITHOUT asking you (trustReadOnlyHints)");
        }

        return string.Join(", ", parts);
    }

    private static string Quoted(string? word) =>
        string.IsNullOrEmpty(word) || word.Any(character => char.IsWhiteSpace(character) || character is ',' or '"')
            ? $"\"{word?.Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : word;

    private void Report(IReadOnlyList<string> files)
    {
        var news = files.Where(_reported.Add).ToList();
        if (news.Count == 0)
        {
            return;
        }

        var what = string.Join(", ", news.Select(file => McpPluginsConfigLoader.DefaultPaths.Contains(file)
            ? $"{file} (MCP servers)"
            : $"{file} (provider addresses, key sources, proxies, program environment)"));
        _notices.WriteLine(_mode == WorkspaceTrustMode.Unattended
            ? $"Not used from the working folder, because nobody is asked in this run: {what}. "
                + "Set them in ~/.ironhive/config.yaml or the environment, and give the servers with --plugins-file."
            : $"Not used from the working folder until you approve it: {what}. Start `ironhive` in this folder to be asked.");
    }

    private static string Digest(IReadOnlyList<ProjectSetting> settings) => Hash(JsonSerializer.SerializeToUtf8Bytes(
        settings.OrderBy(setting => setting.Name, StringComparer.Ordinal).Select(setting => new[] { setting.Name, setting.Value })));

    private string FileDigest(string file)
    {
        try
        {
            return Hash(File.ReadAllBytes(Path.Combine(_folder, file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private string StorePath => Path.Combine(_home, StoreFileName);

    // A store that cannot be read holds no approval: the person is asked again.
    private Dictionary<string, Dictionary<string, string>> ReadStore()
    {
        var store = new Dictionary<string, Dictionary<string, string>>(PathComparer);
        try
        {
            if (File.Exists(StorePath))
            {
                foreach (var (folder, files) in JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>?>>(File.ReadAllBytes(StorePath)) ?? [])
                {
                    if (files is not null)
                    {
                        store[folder] = files;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            store.Clear();
        }

        return store;
    }

    private void WriteStore(Dictionary<string, Dictionary<string, string>> store)
    {
        var next = $"{StorePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(_home);
            File.WriteAllText(next, JsonSerializer.Serialize(store, StoreFormat), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(next, StorePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notices.WriteLine($"The approval holds for this run only: {StorePath} cannot be written ({ex.Message}).");
        }
    }
}
