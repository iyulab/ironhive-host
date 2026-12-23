using System.Text;

namespace IronHive.Cli.Plugins;

/// <summary>
/// What the <c>${...}</c> in a plugin's files stand for: the plugin's own folders, the values its user gave, and - in the definition of
/// an MCP server - the environment.
/// </summary>
internal sealed class PluginVariables
{
    private const string UserValue = "user_config.";

    private readonly string _root;
    private readonly string _data;
    private readonly string _project;
    private readonly PluginManifest _manifest;
    private readonly IReadOnlyDictionary<string, string> _values;
    private readonly Func<string, string?> _environment;

    /// <param name="root">The folder of the installed version.</param>
    /// <param name="data">The folder the plugin keeps its own files in, across versions.</param>
    /// <param name="project">The working folder.</param>
    /// <param name="manifest">Declares the values.</param>
    /// <param name="values">What the user gave.</param>
    /// <param name="environment">Reads an environment variable.</param>
    public PluginVariables(
        string root, string data, string project, PluginManifest manifest, IReadOnlyDictionary<string, string> values, Func<string, string?>? environment = null)
    {
        _root = root;
        _data = data;
        _project = project;
        _manifest = manifest;
        _values = values;
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    /// <summary>The value of an option: the user's, or the one the plugin declares; null when there is neither.</summary>
    public string? ValueOf(string key) => _values.TryGetValue(key, out var value) && value.Length > 0
        ? value
        : _manifest.Options.FirstOrDefault(option => option.Key == key)?.Default is { Length: > 0 } declared ? declared : null;

    /// <summary>What a program of the plugin finds in its environment.</summary>
    /// <param name="withValues">Whether the user's values are among it (a hook gets them, a server is given what its definition names).</param>
    public Dictionary<string, string> ForProcess(bool withValues)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CLAUDE_PLUGIN_ROOT"] = _root,
            ["CLAUDE_PLUGIN_DATA"] = _data,
            ["IRONHIVE_PLUGIN_ROOT"] = _root,
            ["IRONHIVE_PLUGIN_DATA"] = _data,
            ["CLAUDE_PROJECT_DIR"] = _project,
            ["IRONHIVE_PROJECT_DIR"] = _project,
        };
        foreach (var option in withValues ? _manifest.Options : [])
        {
            if (ValueOf(option.Key) is { } value)
            {
                variables[$"CLAUDE_PLUGIN_OPTION_{option.Key.ToUpperInvariant()}"] = value;
            }
        }

        return variables;
    }

    /// <summary>Puts the folders and the user's values into <paramref name="text"/>; any other <c>${...}</c> stays as it is written.</summary>
    /// <param name="text">A hook's argument, or what a skill says.</param>
    /// <param name="missing">Gets the options that are named and have no value.</param>
    /// <param name="nativePaths">Whether folders are written the way the platform does instead of with '/'.</param>
    /// <param name="secret">What stands in for a sensitive value; null puts in the value itself.</param>
    /// <param name="project">What stands in for the working folder; null puts in its path.</param>
    public string Fill(string text, List<string> missing, bool nativePaths, Func<PluginOption, string>? secret = null, string? project = null) =>
        Expand(text, name =>
        {
            if (project is not null && name is "CLAUDE_PROJECT_DIR" or "IRONHIVE_PROJECT_DIR")
            {
                return project;
            }

            if (FolderOf(name, nativePaths) is { } folder)
            {
                return folder;
            }

            if (!name.StartsWith(UserValue, StringComparison.Ordinal))
            {
                return null;
            }

            var key = name[UserValue.Length..];
            if (secret is not null && _manifest.Options.FirstOrDefault(option => option.Key == key) is { Sensitive: true } sensitive)
            {
                return secret(sensitive);
            }

            return ValueOf(key) ?? Missing(name, missing);
        }, defaults: false);

    /// <summary>
    /// Puts everything into a text of a server's definition: the folders, the user's values and the environment, with
    /// <c>${NAME:-otherwise}</c> for one that is not set.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="missing">Gets what is named, is not set and has no default.</param>
    /// <param name="read">Gets the environment variables whose value is in the result.</param>
    public string FillWithEnvironment(string text, List<string> missing, ICollection<string>? read = null) =>
        Expand(text, name =>
        {
            if (FolderOf(name, native: false) is { } folder)
            {
                return folder;
            }

            if (name.StartsWith(UserValue, StringComparison.Ordinal))
            {
                return ValueOf(name[UserValue.Length..]) ?? Missing(name, missing);
            }

            if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return null;
            }

            if (_environment(name) is not { Length: > 0 } value)
            {
                return Missing(name, missing);
            }

            read?.Add(name);
            return value;
        }, defaults: true, missing);

    /// <summary>A text of a server's definition for a person to read: no sensitive value and nothing out of the environment is in it.</summary>
    public string Shown(string text) =>
        Expand(text, name => FolderOf(name, native: false)
            ?? (name.StartsWith(UserValue, StringComparison.Ordinal) && name[UserValue.Length..] is var key
                ? _manifest.Options.Any(option => option.Key == key && option.Sensitive) ? $"({key})" : ValueOf(key) ?? $"({key})"
                : _environment(name) is { Length: > 0 } ? $"${{{name}}}" : null), defaults: true);

    private static string Missing(string name, List<string> missing)
    {
        missing.Add(name);
        return string.Empty;
    }

    private string? FolderOf(string name, bool native)
    {
        var folder = name switch
        {
            "CLAUDE_PLUGIN_ROOT" or "IRONHIVE_PLUGIN_ROOT" => _root,
            "CLAUDE_PLUGIN_DATA" or "IRONHIVE_PLUGIN_DATA" => _data,
            "CLAUDE_PROJECT_DIR" or "IRONHIVE_PROJECT_DIR" => _project,
            _ => null,
        };
        // A backslash is an escape in the shell a command is often written for, and in JSON a program may be handed.
        return native || !OperatingSystem.IsWindows() ? folder : folder?.Replace('\\', '/');
    }

    // One pass over the text as it was written: a value that itself holds "${" is never read again. A default can hold another
    // reference ("${URL:-${user_config.url}}"), so the closing brace is the matching one.
    private static string Expand(string text, Func<string, string?> valueOf, bool defaults, List<string>? missing = null)
    {
        var result = new StringBuilder();
        for (var at = 0; at < text.Length;)
        {
            var open = text.IndexOf("${", at, StringComparison.Ordinal);
            var close = open < 0 ? -1 : ClosingBrace(text, open + 2);
            if (close < 0)
            {
                result.Append(text, at, text.Length - at);
                break;
            }

            result.Append(text, at, open - at);
            var inner = text[(open + 2)..close];
            var otherwise = defaults ? inner.IndexOf(":-", StringComparison.Ordinal) : -1;
            var name = otherwise < 0 ? inner : inner[..otherwise];
            var before = missing?.Count ?? 0;
            var value = valueOf(name);
            if (otherwise >= 0 && string.IsNullOrEmpty(value))
            {
                // Not set, and that is provided for.
                missing?.RemoveRange(before, missing.Count - before);
                value = Expand(inner[(otherwise + 2)..], valueOf, defaults, missing);
            }

            result.Append(value ?? text[open..(close + 1)]);
            at = close + 1;
        }

        return result.ToString();
    }

    private static int ClosingBrace(string text, int from)
    {
        var depth = 1;
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                depth++;
                i++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }
}
