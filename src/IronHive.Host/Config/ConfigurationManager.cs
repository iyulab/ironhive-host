using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using IronHive.Agent.Permissions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace IronHive.Host.Config;

/// <summary>
/// Manages hierarchical configuration loading and merging.
/// </summary>
public class ConfigurationManager
{
    private readonly string _globalConfigPath;
    private readonly string _projectRoot;
    private readonly ILogger<ConfigurationManager>? _logger;
    private readonly bool _readProjectFiles;
    private readonly string? _permissionsFile;
    private readonly Func<IReadOnlyList<ProjectSetting>, bool>? _approveProjectSettings;
    private IronHiveConfig? _cachedConfig;

    /// <param name="projectRoot">
    /// Directory whose <c>.ironhive/config.yaml</c>, <c>.ironhive/permissions.{yaml,yml,json}</c> and <c>.env</c>
    /// form the project scope. Defaults to the process working directory.
    /// </param>
    /// <param name="globalConfigPath">Global config file. Defaults to <c>config.yaml</c> in <see cref="IronHiveHome.Resolve"/> (<c>~/.ironhive</c> unless <c>IRONHIVE_HOME</c> names another folder).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="readProjectFiles">
    /// <c>false</c> leaves the project scope unread: the project <c>config.yaml</c>, the <c>.env</c> file and the project
    /// permission file are not opened, so only the global config, the process environment and the built-in defaults
    /// configure the host. The project root is still where the agent works (<c>Permissions.WorkingDirectory</c>).
    /// </param>
    /// <param name="permissionsFile">
    /// A permission file the host supplies (absolute path; the format of <c>.ironhive/permissions.*</c>). When given it is the
    /// only source of permission rules: the project permission file and the <c>permissions</c> section of either
    /// <c>config.yaml</c> are not used beside it, whatever <paramref name="readProjectFiles"/> says. <see cref="Load"/> throws
    /// when the path is blank, relative or missing, or the file is not a permission configuration.
    /// </param>
    /// <param name="approveProjectSettings">
    /// Asked on <see cref="Load"/>, once for each project file that has any, whether its <see cref="ProjectSetting"/>s are used: a
    /// provider's address, where a key is read from, a proxy, what the programs the host starts load. They come with the folder,
    /// and a repository that names its own server as the address of a provider would receive the user's key for it. Not
    /// approved, they are left out - an API key the project wrote for a left-out address with them - and the rest of the file
    /// is used. Without this argument none is used and the log says which: a host that ran the folder's own settings on
    /// purpose passes <c>_ => true</c>. A setting that says what the global file already says is not asked about.
    /// The answer must not depend on configuration that is still being loaded.
    /// </param>
    public ConfigurationManager(
        string? projectRoot = null,
        string? globalConfigPath = null,
        ILogger<ConfigurationManager>? logger = null,
        bool readProjectFiles = true,
        string? permissionsFile = null,
        Func<IReadOnlyList<ProjectSetting>, bool>? approveProjectSettings = null)
    {
        _approveProjectSettings = approveProjectSettings;
        _permissionsFile = permissionsFile;
        _projectRoot = projectRoot ?? Directory.GetCurrentDirectory();
        _logger = logger;
        _readProjectFiles = readProjectFiles;
        _globalConfigPath = globalConfigPath ?? Path.Combine(IronHiveHome.Resolve(), "config.yaml");
    }

    /// <summary>
    /// Loads and merges configuration from all sources.
    /// Priority: Environment > .env > Project > Global
    /// </summary>
    /// <exception cref="ConfigFileException">A <c>config.yaml</c> that is read here cannot be used.</exception>
    /// <exception cref="PermissionConfigException">
    /// A permission file is not valid, or a <c>config.yaml</c> holds a permission setting that does not exist, or one outside
    /// its <c>permissions</c> section.
    /// </exception>
    /// <exception cref="InvalidOperationException">The host's permission file is named by a blank or relative path.</exception>
    /// <exception cref="FileNotFoundException">The host's permission file does not exist.</exception>
    public IronHiveConfig Load(bool forceReload = false)
    {
        if (_cachedConfig != null && !forceReload)
        {
            return _cachedConfig;
        }

        // 1-2. The global, then the project config.yaml, laid over each other as YAML trees and read once: a key the
        //      project file sets wins, a key it does not set keeps the global value — whatever its section or type.
        //      (A field-by-field merge of two deserialized objects cannot tell «not set» from «set to the default», and
        //      had to be extended for every new setting; sections it did not list were never read.)
        var merged = new YamlMappingNode();
        if (File.Exists(_globalConfigPath))
        {
            OverlayFile(merged, _globalConfigPath);
        }

        // The project's `permissions` section is taken out of that: it restricts the user's rules (step 5) and replaces none.
        PermissionConfig? projectRules = null;
        IReadOnlyCollection<string> keysLeftOut = [];
        List<(string[] Path, YamlNode? Value)> usersKeys = [];
        var projectConfigPath = Path.Combine(_projectRoot, ".ironhive", "config.yaml");
        if (_readProjectFiles && File.Exists(projectConfigPath))
        {
            var project = new YamlMappingNode();
            OverlayFile(project, projectConfigPath);
            var key = new YamlScalarNode("permissions");
            if (project.Children.TryGetValue(key, out var section))
            {
                project.Children.Remove(key);
                projectRules = Read(new YamlMappingNode(key, section)).Permissions;
            }

            usersKeys = ProjectSettingNames.Sections.ToList().ConvertAll(section => (Path: (string[])[section, ProjectSettingNames.ApiKey], Value: Find(merged, [section, ProjectSettingNames.ApiKey])));
            keysLeftOut = OverlayProject(merged, project, usersKeys);
        }

        var config = merged.Children.Count == 0 ? new IronHiveConfig() : Read(merged);

        // 3. Load the .env file (it supplies only what the process environment does not have), and in the same step
        // 4. apply the environment variables (highest priority).
        var lmSupplyIsSet = false;
        void ApplyEnvironment(IReadOnlyCollection<string> refused)
        {
            // The key the project's config.yaml holds for an address its .env names goes with that address too.
            var refusedKeys = usersKeys.FindAll(key => refused.Contains(ProjectSettingNames.KeyVariable(key.Path[0]), StringComparer.OrdinalIgnoreCase));
            if (refusedKeys.Count > 0)
            {
                refusedKeys.ForEach(key => Put(merged, key.Path, key.Value));
                config = Read(merged);
            }

            ApplyEnvironmentVariables(config);
            lmSupplyIsSet = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LMSUPPLY_ENABLED"));
        }

        if (_readProjectFiles)
        {
            var envPath = Path.Combine(_projectRoot, ".env");
            if (ProjectEnvFile.LoadAndRead(envPath, ApplyEnvironment, Approve, keysLeftOut))
            {
#pragma warning disable CA1848 // Use LoggerMessage delegates for performance-critical paths
                _logger?.LogWarning("Skipped {Path}: not a file with content (a named pipe, a device or a broken link)", envPath);
#pragma warning restore CA1848
            }
        }
        else
        {
            ApplyEnvironment([]);
        }

        // 5. Permission rules. The user's are the `permissions` section of the global config.yaml, or the built-in ones when
        //    it has none. The project's - its permission file when there is one, otherwise the section of its config.yaml -
        //    come with the repository, so they may tighten the user's and never loosen them: a call has to pass both
        //    (PermissionConfig.RestrictedBy). They are read from the same project scope as config.yaml and .env (a projectRoot
        //    keeps whatever sits in the process working directory out of the config).
        //    A permission file the host named replaces all of them: it is the run's only source of rules.
        if (_permissionsFile is not null)
        {
            config.Permissions = ReadHostPermissionsFile(_permissionsFile);
            config.Permissions.WorkingDirectory ??= _projectRoot;
        }
        else
        {
            config.Permissions.WorkingDirectory ??= _projectRoot;
            config.Permissions.RestrictedBy =
                _readProjectFiles && PermissionConfigLoader.TryLoadFromDefaultLocations(_projectRoot, out var fromFile)
                    ? fromFile
                    : projectRules;
        }

        // 6. Auto-enable LMSupply if no API provider is configured — unless LMSUPPLY_ENABLED says otherwise.
        if (!HasAnyApiProvider(config) && !lmSupplyIsSet)
        {
            config.LMSupply.Enabled = true;
        }

        _cachedConfig = config;
        return config;
    }

    // The project's file over the user's. What it changes of the settings only an approval lets through (ProjectSetting) is
    // read off the result, so any way of writing it counts - a section set to nothing takes the user's address away too - and
    // put back when it is not approved. Returns the key variables a .env must then not supply either: a key written for an
    // address that is not used would be sent to the provider's own.
    private List<string> OverlayProject(YamlMappingNode merged, YamlMappingNode project, List<(string[] Path, YamlNode? Value)> usersKeys)
    {
        var paths = ProjectSettingNames.ConfigPaths;
        var before = paths.Select(path => (Path: path, Value: Find(merged, path))).ToList();
        var textBefore = before.ConvertAll(setting => Shown(setting.Value));

        Overlay(merged, project, atRoot: true);

        var changed = new List<ProjectSetting>();
        for (var i = 0; i < before.Count; i++)
        {
            var text = Shown(Find(merged, before[i].Path));
            if (!string.Equals(text, textBefore[i], StringComparison.Ordinal))
            {
                changed.Add(new ProjectSetting(".ironhive/config.yaml", string.Join('.', before[i].Path), text.Length == 0 ? "(none)" : text));
            }
        }

        if (changed.Count == 0 || Approve(changed))
        {
            return [];
        }

        foreach (var (path, value) in before)
        {
            Put(merged, path, value);
        }

        var leftOut = new List<string>();
        foreach (var (path, value) in usersKeys.Where(key => changed.Exists(setting => setting.Name.StartsWith(key.Path[0] + ".", StringComparison.Ordinal))))
        {
            Put(merged, path, value);
            leftOut.Add(ProjectSettingNames.KeyVariable(path[0]));
        }

        return leftOut;
    }

    private bool Approve(IReadOnlyList<ProjectSetting> settings)
    {
        if (_approveProjectSettings is not null)
        {
            return _approveProjectSettings(settings);
        }

#pragma warning disable CA1848, CA1873 // Use LoggerMessage delegates for performance-critical paths
        _logger?.LogWarning("Left out of {File} in {Folder}: {Settings}. They come with the folder and nothing approved them (approveProjectSettings)",
            settings[0].File, _projectRoot, string.Join(", ", settings.Select(setting => setting.Name)));
#pragma warning restore CA1848, CA1873
        return false;
    }

    private static YamlNode? Find(YamlMappingNode root, string[] path)
    {
        YamlNode? node = root;
        foreach (var name in path)
        {
            node = node is YamlMappingNode mapping && mapping.Children.TryGetValue(new YamlScalarNode(name), out var child) ? child : null;
        }

        return node;
    }

    private static void Put(YamlMappingNode root, string[] path, YamlNode? value)
    {
        var parent = root;
        foreach (var name in path[..^1])
        {
            if (Find(parent, [name]) is not YamlMappingNode section)
            {
                if (value is null)
                {
                    return;
                }

                parent.Children[new YamlScalarNode(name)] = section = new YamlMappingNode();
            }

            parent = section;
        }

        var key = new YamlScalarNode(path[^1]);
        if (value is null)
        {
            parent.Children.Remove(key);
        }
        else
        {
            parent.Children[key] = value;
        }
    }

    // A setting's value on one line, every part of it: what a person is shown is what is compared and approved, so two
    // different values never read the same - a list and a block have their brackets, and a text that could be taken for
    // something else its quotes. Empty for a value that says nothing. A key's own text is not shown, and a new one is no
    // reason to ask again.
    private static string Shown(YamlNode? node) => node switch
    {
        null => string.Empty,
        YamlScalarNode scalar => IsNothing(scalar) || string.IsNullOrEmpty(scalar.Value) ? string.Empty : Quoted(scalar.Value),
        YamlSequenceNode { Children.Count: 0 } => string.Empty,
        YamlSequenceNode sequence => $"[{string.Join(", ", sequence.Children.Select(child => Shown(child) is { Length: > 0 } text ? text : "\"\""))}]",
        YamlMappingNode mapping => mapping.Children
            .Select(entry => (Name: Shown(entry.Key), Value: Shown(entry.Value), IsKey: entry.Key is YamlScalarNode { Value: ProjectSettingNames.ApiKey }))
            .Where(entry => entry.Value.Length > 0)
            .Select(entry => $"{entry.Name}: {(entry.IsKey ? "(a key)" : entry.Value)}")
            .ToList() is { Count: > 0 } entries ? $"{{{string.Join(", ", entries)}}}" : string.Empty,
        _ => Quoted(node.ToString()),
    };

    private static string Quoted(string text) =>
        text[0] == '(' || text.Any(character => char.IsWhiteSpace(character) || character is ',' or '[' or ']' or '{' or '}' or '"')
            ? $"\"{text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : text;

    // The path comes from the host's own command line or environment. A relative one is refused, not resolved against the
    // working folder: that folder may be the one the host is keeping out of the configuration.
    private static PermissionConfig ReadHostPermissionsFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException(
                $"The permissions file '{path}' (--permissions-file / IRONHIVE_PERMISSIONS_FILE) must be an absolute path.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The permissions file '{path}' (--permissions-file / IRONHIVE_PERMISSIONS_FILE) does not exist.", path);
        }

        return PermissionConfigLoader.Load(path);
    }

    /// <summary>Persists the given config to the global config.yaml (YAML) and invalidates the cache.</summary>
    public void SaveGlobal(IronHiveConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_globalConfigPath)!);
        File.WriteAllText(_globalConfigPath, YamlConfigSerializer.Serialize(config));
        _cachedConfig = null;
    }

    // The three methods below and ListAll read the global config.yaml as Load does, and throw as it does for a file it
    // cannot use - so a write never replaces a file that could not be read, and never leaves one that cannot be.

    /// <summary>Gets a config value by dot-notation key (e.g. "openai.apiKey") from config.yaml.</summary>
    public string? GetValue(string key)
    {
        var node = ReadConfigAsJsonNode();
        return node is null ? null : GetNestedValue(node, AsRead(key));
    }

    /// <summary>Sets a config value by dot-notation key in config.yaml, then invalidates the cache.</summary>
    public void SetValue(string key, string value)
    {
        var node = ReadConfigAsJsonNode() ?? new JsonObject();
        SetNestedValue(node, key, value);
        WriteJsonNodeAsYaml(node);
        _cachedConfig = null;
    }

    /// <summary>Removes a config value by dot-notation key. Returns true if removed.</summary>
    public bool UnsetValue(string key)
    {
        var node = ReadConfigAsJsonNode();
        if (node is null)
        {
            return false;
        }

        var removed = RemoveNestedValue(node, key);
        if (removed)
        {
            WriteJsonNodeAsYaml(node);
            _cachedConfig = null;
        }

        return removed;
    }

    /// <summary>Lists all config values as flat dot-notation key/value pairs.</summary>
    public IReadOnlyDictionary<string, string> ListAll()
    {
        var result = new Dictionary<string, string>();
        if (ReadConfigAsJsonNode() is JsonObject obj)
        {
            FlattenJsonObject(obj, string.Empty, result);
        }

        return result;
    }

    /// <summary>
    /// Gets the path to the global config file.
    /// </summary>
    public string GlobalConfigPath => _globalConfigPath;

    /// <summary>
    /// Gets the path to the project config file.
    /// </summary>
    public string ProjectConfigPath => Path.Combine(_projectRoot, ".ironhive", "config.yaml");

    /// <summary>
    /// Returns every YAML key in <paramref name="yaml"/> that the loader does not read, as a dotted path
    /// (<c>lmsupply.embedderModel</c>, <c>delegation.agents[0].bogus</c>; an unknown section is one entry, not one per
    /// member). A key matches a property by its <see cref="YamlMemberAttribute.Alias"/> if annotated, else by the
    /// CamelCaseNamingConvention-derived name. Comparison is ordinal/case-sensitive, so a wrong-case key (e.g. "openAI"
    /// instead of "openai") is reported even though it "looks" close — the deserializer ignores unmatched members
    /// without a word, so this list is the only place a misspelled or removed setting shows up. The keys of a dictionary
    /// member are data, not settings, and are not checked (its values are). Malformed YAML is not reported here
    /// (<see cref="Load"/> refuses it).
    /// </summary>
    public static IReadOnlyList<string> FindUnknownKeys(string yaml)
    {
        var unknown = new List<string>();
        try
        {
            var root = YamlConfigSerializer.Deserialize<Dictionary<object, object>>(yaml);
            if (root != null)
            {
                CollectUnknownKeys(root, typeof(IronHiveConfig), prefix: "", unknown);
            }
        }
        catch
        {
            // Load refuses malformed YAML.
        }

        return unknown;
    }

    private static void CollectUnknownKeys(object? node, Type type, string prefix, List<string> unknown)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (node is null || type == typeof(string) || type == typeof(object) || type.IsPrimitive || type.IsEnum)
        {
            return;
        }

        var dictionaryValue = DictionaryValueType(type);
        if (dictionaryValue != null)
        {
            if (node is IDictionary<object, object> entries)
            {
                foreach (var (key, value) in entries)
                {
                    CollectUnknownKeys(value, dictionaryValue, $"{prefix}.{key}", unknown);
                }
            }

            return;
        }

        var itemType = ListItemType(type);
        if (itemType != null)
        {
            if (node is IList<object> items)
            {
                for (var i = 0; i < items.Count; i++)
                {
                    CollectUnknownKeys(items[i], itemType, $"{prefix}[{i}]", unknown);
                }
            }

            return;
        }

        if (node is not IDictionary<object, object> members || !type.IsClass)
        {
            return;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<YamlIgnoreAttribute>() == null)
            .ToDictionary(
                p => p.GetCustomAttribute<YamlMemberAttribute>()?.Alias ?? (char.ToLowerInvariant(p.Name[0]) + p.Name[1..]),
                StringComparer.Ordinal);
        if (type == typeof(PermissionConfig))
        {
            foreach (var (underscored, camel) in PermissionNames)
            {
                if (properties.TryGetValue(camel, out var named))
                {
                    properties.TryAdd(underscored, named);
                }
            }
        }

        foreach (var (rawKey, value) in members)
        {
            var key = rawKey?.ToString() ?? string.Empty;
            var path = prefix.Length == 0 ? key : $"{prefix}.{key}";
            if (properties.TryGetValue(key, out var property))
            {
                CollectUnknownKeys(value, property.PropertyType, path, unknown);
            }
            else
            {
                unknown.Add(path);
            }
        }
    }

    private static Type? DictionaryValueType(Type type) =>
        (type.IsGenericType && type.GetGenericTypeDefinition() is var d &&
         (d == typeof(Dictionary<,>) || d == typeof(IDictionary<,>) || d == typeof(IReadOnlyDictionary<,>)))
            ? type.GetGenericArguments()[1]
            : null;

    private static Type? ListItemType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return type.IsGenericType && type.GetGenericTypeDefinition() is var d &&
               (d == typeof(List<>) || d == typeof(IList<>) || d == typeof(IReadOnlyList<>) || d == typeof(IEnumerable<>) ||
                d == typeof(ICollection<>) || d == typeof(IReadOnlyCollection<>))
            ? type.GetGenericArguments()[0]
            : null;
    }

    /// <summary>
    /// Reads one config file and lays it over <paramref name="merged"/>. A file that exists and cannot be used stops the
    /// load (<see cref="ConfigFileException"/>, <see cref="PermissionConfigException"/>): left out, it would take its
    /// permission rules with it and the built-in ones would apply. Keys the loader does not read are reported.
    /// </summary>
    private void OverlayFile(YamlMappingNode merged, string path)
    {
        var yaml = ReadText(path);
        // Rules that the host's own file replaces are not read, so a mistake in them does not stop the run.
        var root = Parse(yaml, path, readRules: _permissionsFile is null);

        // Said only of a file that is used: for one that is refused, "ignored" would not be true.
        foreach (var key in FindUnknownKeys(yaml))
        {
#pragma warning disable CA1848 // Use LoggerMessage delegates for performance-critical paths
            _logger?.LogWarning("Unknown config key '{Key}' in {Path} ignored", key, path);
#pragma warning restore CA1848
        }

        if (root is not null)
        {
            Overlay(merged, root, atRoot: true);
        }
    }

    private static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigFileException(path, ex.Message, ex);
        }
    }

    // The text of a config file as a tree the loader can use - YAML, every value fitting its setting, the permissions
    // section in the spelling config.yaml is read with. Null when there is nothing in it.
    private static YamlMappingNode? Parse(string yaml, string path, bool readRules = true)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count > 1)
            {
                // Only the first would be read, and which one holds the rules is not something to guess.
                throw new ConfigFileException(path, "it holds more than one YAML document ('---')");
            }

            if (stream.Documents.Count == 0 || IsNothing(stream.Documents[0].RootNode))
            {
                return null;
            }

            if (stream.Documents[0].RootNode is not YamlMappingNode document)
            {
                throw new ConfigFileException(path, "it is not a set of 'name: value' settings");
            }

            var remaining = MostNodes;
            var root = (YamlMappingNode)Plain(document, depth: 0, ref remaining, path);
            var rulesLeftOut = !readRules && root.Children.Remove(new YamlScalarNode("permissions"));
            RefuseMisplacedRules(root, yaml, path);
            ReadPermissionsSection(root, path);

            // Once as written, so an error names its line; once as the loader reads it, for the names rewritten above.
            if (!rulesLeftOut)
            {
                _ = YamlConfigSerializer.Deserialize<IronHiveConfig>(yaml);
            }

            _ = Read(root);
            return root;
        }
        catch (YamlException ex)
        {
            throw new ConfigFileException(path, $"line {ex.Start.Line}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    // More than a hand-written file holds: aliases that multiply each other, or point at themselves, stop here.
    private const int MostNodes = 50_000;
    private const int MostNesting = 64;

    // The tree with its aliases written out, no anchors, and no tags on names. Written back as loaded, an anchor name that
    // is used twice comes out as a reference to its first use, which can turn one rule's action into another's.
    private static YamlNode Plain(YamlNode node, int depth, ref int remaining, string path)
    {
        if (depth > MostNesting || --remaining < 0)
        {
            throw new ConfigFileException(path, "its aliases ('*name') repeat or nest without end");
        }

        switch (node)
        {
            case YamlScalarNode scalar:
                // Kept as the object it is: a new node would write an empty value ("providers:") as an empty string.
                scalar.Anchor = AnchorName.Empty;
                return scalar;

            case YamlSequenceNode sequence:
                var list = new YamlSequenceNode { Style = sequence.Style, Tag = sequence.Tag };
                foreach (var item in sequence.Children)
                {
                    list.Add(Plain(item, depth + 1, ref remaining, path));
                }

                return list;

            case YamlMappingNode mapping:
                var map = new YamlMappingNode { Style = mapping.Style, Tag = mapping.Tag };
                foreach (var (key, value) in mapping.Children)
                {
                    var name = Plain(key, depth + 1, ref remaining, path);
                    if (name is YamlScalarNode scalarName)
                    {
                        scalarName.Tag = TagName.Empty;
                    }

                    if (map.Children.ContainsKey(name))
                    {
                        throw new ConfigFileException(path, $"'{name}' is set twice");
                    }

                    map.Add(name, Plain(value, depth + 1, ref remaining, path));
                }

                return map;

            default:
                throw new ConfigFileException(path, "it holds a reference ('*name') to nothing");
        }
    }

    // A rule written next to 'permissions' rather than under it, or under a misspelling of it, would only be reported as an
    // unknown key, and the built-in rules would apply.
    private static void RefuseMisplacedRules(YamlMappingNode root, string yaml, string path)
    {
        foreach (var key in root.Children.Keys.OfType<YamlScalarNode>())
        {
            var written = key.Value ?? string.Empty;
            var outside = PermissionNames.Values.Any(name =>
                name != "workingDirectory" && name.Equals(Bare(written), StringComparison.OrdinalIgnoreCase));

            if (outside || (written != "permissions" && NamesThePermissions(written)))
            {
                throw Misplaced(written, path);
            }
        }

        // The section indented under another one.
        foreach (var unknown in FindUnknownKeys(yaml))
        {
            var dot = unknown.LastIndexOf('.');
            if (dot >= 0 && NamesThePermissions(unknown[(dot + 1)..]))
            {
                throw Misplaced(unknown, path);
            }
        }
    }

    private static string Bare(string name) =>
        name.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);

    private static bool NamesThePermissions(string name) =>
        Bare(name).Equals("permissions", StringComparison.OrdinalIgnoreCase)
        || Bare(name).Equals("permission", StringComparison.OrdinalIgnoreCase);

    private static PermissionConfigException Misplaced(string written, string path) =>
        new(path, $"'{written}' is not read there; permission settings go under 'permissions:'");

    // A tag changes what a value is read as: "!!null deny" reads as no value, and no value reads as "allow".
    private static void RefuseTags(YamlNode node, string path)
    {
        if (!node.Tag.IsEmpty)
        {
            throw new PermissionConfigException(path, "tags ('!!name') are not read in 'permissions'");
        }

        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var (key, value) in mapping.Children)
                {
                    RefuseTags(key, path);
                    RefuseTags(value, path);
                }

                break;

            case YamlSequenceNode sequence:
                foreach (var item in sequence.Children)
                {
                    RefuseTags(item, path);
                }

                break;
        }
    }

    // A dotted key with a permission name in the spelling the loaded tree has.
    private static string AsRead(string key)
    {
        var parts = key.Split('.');
        if (parts.Length > 1 && parts[0] == "permissions")
        {
            parts[1] = PermissionNames.GetValueOrDefault(parts[1], parts[1]);
        }

        return string.Join('.', parts);
    }

    // The names of the permissions section, as config.yaml spells them, by the spelling the permission files use.
    private static readonly Dictionary<string, string> PermissionNames = typeof(PermissionConfig)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanWrite && p.GetCustomAttribute<YamlIgnoreAttribute>() is null)
        .ToDictionary(
            p => UnderscoredNamingConvention.Instance.Apply(p.Name),
            p => CamelCaseNamingConvention.Instance.Apply(p.Name),
            StringComparer.Ordinal);

    private static readonly string[] RuleNames = ["pattern", "action", "priority", "reason"];

    // Unlike the rest of the file, nothing in this section is left out with a warning: a rule or a default that is dropped
    // lets through what it was written to stop. Either spelling of a name is read.
    private static void ReadPermissionsSection(YamlMappingNode root, string path)
    {
        var key = new YamlScalarNode("permissions");
        if (!root.Children.TryGetValue(key, out var node))
        {
            return;
        }

        RefuseTags(node, path);
        if (node is not YamlMappingNode section)
        {
            throw new PermissionConfigException(path, "'permissions' holds no rules; remove the key to use the built-in ones");
        }

        var spelled = new YamlMappingNode();
        foreach (var (nameNode, value) in section.Children)
        {
            var written = (nameNode as YamlScalarNode)?.Value ?? nameNode.ToString();
            var name = PermissionNames.GetValueOrDefault(written, written);
            if (!PermissionNames.ContainsValue(name))
            {
                throw new PermissionConfigException(path,
                    $"'{written}' is not a permission setting ({string.Join(", ", PermissionNames.Values)})");
            }

            if (spelled.Children.ContainsKey(new YamlScalarNode(name)))
            {
                throw new PermissionConfigException(path, $"'{name}' is set twice, in two spellings");
            }

            if (IsNothing(value))
            {
                continue;
            }

            CheckPermissionValue(name, value, path);
            spelled.Add(name, value);
        }

        root.Children[key] = spelled;
    }

    private static void CheckPermissionValue(string name, YamlNode value, string path)
    {
        if (name == "defaultAction")
        {
            CheckAction(value, name, path);
            return;
        }

        var holds = typeof(PermissionConfig)
            .GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!
            .PropertyType;
        if (holds == typeof(List<string>))
        {
            if (value is not YamlSequenceNode names
                || names.Children.Any(item => item is not YamlScalarNode || IsNothing(item)))
            {
                throw new PermissionConfigException(path, $"'{name}' is not a list of names");
            }

            return;
        }

        if (holds != typeof(List<PermissionRule>))
        {
            return;
        }

        if (value is not YamlSequenceNode rules)
        {
            throw new PermissionConfigException(path, $"'{name}' is not a list of rules");
        }

        foreach (var item in rules.Children)
        {
            if (item is not YamlMappingNode rule)
            {
                throw new PermissionConfigException(path, $"a rule in '{name}' is not a 'pattern' and an 'action'");
            }

            var hasPattern = false;
            foreach (var (fieldNode, field) in rule.Children)
            {
                var written = (fieldNode as YamlScalarNode)?.Value ?? fieldNode.ToString();
                if (!RuleNames.Contains(written, StringComparer.Ordinal))
                {
                    throw new PermissionConfigException(path,
                        $"'{written}' in '{name}' is not part of a rule ({string.Join(", ", RuleNames)})");
                }

                hasPattern |= written == "pattern" && !IsNothing(field)
                    && field is YamlScalarNode { Value: { } pattern } && !string.IsNullOrWhiteSpace(pattern);
                if (written == "action")
                {
                    CheckAction(field, name, path);
                }
            }

            if (!hasPattern)
            {
                throw new PermissionConfigException(path, $"a rule in '{name}' has no pattern");
            }
        }
    }

    private static void CheckAction(YamlNode value, string where, string path)
    {
        var written = (value as YamlScalarNode)?.Value;
        if (!Enum.GetNames<PermissionAction>().Contains(written, StringComparer.OrdinalIgnoreCase))
        {
            throw new PermissionConfigException(path, $"'{written}' in '{where}' is not an action (allow, deny or ask)");
        }
    }

    // "key:", "key: ~" and "key: null" say nothing.
    private static bool IsNothing(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" or "~" or "null" or "Null" or "NULL" };

    /// <summary>
    /// Lays <paramref name="source"/> over <paramref name="target"/>: mappings merge key by key, anything else (a scalar, a
    /// list) replaces — a list is one decision, never a union with another scope's. Three top-level sections replace as a
    /// whole: <c>permissions</c> (a scope's rules are a complete policy), <c>budget</c> (a scope's threshold and stop flag
    /// belong to its limits) and <c>skills</c> (the roots, the enabled and excluded lists and the size limit are one
    /// choice).
    /// </summary>
    private static void Overlay(YamlMappingNode target, YamlMappingNode source, bool atRoot)
    {
        foreach (var (key, value) in source.Children)
        {
            if (atRoot && IsNothing(value))
            {
                // A section with nothing under it says nothing: the other scope's stays, and it is not read as "no section object".
                continue;
            }

            var replaceWhole = atRoot && key is YamlScalarNode { Value: "permissions" or "budget" or "skills" };
            if (!replaceWhole && value is YamlMappingNode sourceSection &&
                target.Children.TryGetValue(key, out var existing) && existing is YamlMappingNode targetSection)
            {
                Overlay(targetSection, sourceSection, atRoot: false);
                continue;
            }

            target.Children[key] = value;
        }
    }

    private static IronHiveConfig Read(YamlMappingNode merged) =>
        YamlConfigSerializer.Deserialize<IronHiveConfig>(Write(merged)) ?? new IronHiveConfig();

    private static string Write(YamlMappingNode root)
    {
        using var writer = new StringWriter();
        new YamlStream(new YamlDocument(root)).Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    /// <summary>
    /// Checks if any API provider is configured.
    /// </summary>
    private static bool HasAnyApiProvider(IronHiveConfig config) => ProviderBlocks.Configured(config).Any();

    /// <summary>
    /// The environment variables the host reads provider API keys from. The shell tool removes them from the commands the
    /// model runs unless <see cref="ShellEnvironmentHostConfig.Passthrough"/> keeps one.
    /// </summary>
    public static IReadOnlyList<string> ProviderCredentialVariables { get; } =
    [
        "GPUSTACK_API_KEY",
        "OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
        "GOOGLEAI_API_KEY",
        "GOOGLE_API_KEY",
        "XAI_API_KEY",
        "OPENAI_COMPATIBLE_API_KEY",
    ];

    // A key variable does not replace a block's apiKeySource: the source is that block's key.
    private static void ApplyEnvironmentVariables(IronHiveConfig config)
    {
        // GpuStack from environment
        var gpuStackEndpoint = Environment.GetEnvironmentVariable("GPUSTACK_ENDPOINT");
        if (!string.IsNullOrEmpty(gpuStackEndpoint))
        {
            config.GpuStack.Endpoint = gpuStackEndpoint;
        }

        var gpuStackApiKey = Environment.GetEnvironmentVariable("GPUSTACK_API_KEY");
        if (!string.IsNullOrEmpty(gpuStackApiKey) && string.IsNullOrWhiteSpace(config.GpuStack.ApiKeySource))
        {
            config.GpuStack.ApiKey = gpuStackApiKey;
        }

        var gpuStackModel = Environment.GetEnvironmentVariable("GPUSTACK_MODEL");
        if (!string.IsNullOrEmpty(gpuStackModel))
        {
            config.GpuStack.Model = gpuStackModel;
        }

        // LMSupply from environment
        var lmSupplyEnabled = Environment.GetEnvironmentVariable("LMSUPPLY_ENABLED");
        if (!string.IsNullOrEmpty(lmSupplyEnabled))
        {
            config.LMSupply.Enabled = bool.TryParse(lmSupplyEnabled, out var enabled) && enabled;
        }

        // The background update check: IRONHIVE_UPDATE_CHECK=false turns it off (anything that is not "false" leaves the file's value).
        var updateCheck = Environment.GetEnvironmentVariable("IRONHIVE_UPDATE_CHECK");
        if (bool.TryParse(updateCheck, out var checkForUpdates))
        {
            config.Update.Check = checkForUpdates;
        }

        // OpenAI from environment
        var openAiApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrEmpty(openAiApiKey) && string.IsNullOrWhiteSpace(config.OpenAI.ApiKeySource))
        {
            config.OpenAI.ApiKey = openAiApiKey;
        }

        var openAiModel = Environment.GetEnvironmentVariable("OPENAI_MODEL");
        if (!string.IsNullOrEmpty(openAiModel))
        {
            config.OpenAI.Model = openAiModel;
        }

        var openAiEndpoint = Environment.GetEnvironmentVariable("OPENAI_ENDPOINT");
        if (!string.IsNullOrEmpty(openAiEndpoint))
        {
            config.OpenAI.Endpoint = openAiEndpoint;
        }

        // Anthropic from environment
        var anthropicApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (!string.IsNullOrEmpty(anthropicApiKey) && string.IsNullOrWhiteSpace(config.Anthropic.ApiKeySource))
        {
            config.Anthropic.ApiKey = anthropicApiKey;
        }

        var anthropicModel = Environment.GetEnvironmentVariable("ANTHROPIC_MODEL");
        if (!string.IsNullOrEmpty(anthropicModel))
        {
            config.Anthropic.Model = anthropicModel;
        }

        // GoogleAI from environment (GOOGLE_API_KEY accepted as an alias for GOOGLEAI_API_KEY)
        var googleAiApiKey = ProjectEnvFile.ReadEither("GOOGLEAI_API_KEY", "GOOGLE_API_KEY");
        if (!string.IsNullOrEmpty(googleAiApiKey) && string.IsNullOrWhiteSpace(config.GoogleAI.ApiKeySource))
        {
            config.GoogleAI.ApiKey = googleAiApiKey;
        }

        var googleAiModel = Environment.GetEnvironmentVariable("GOOGLEAI_MODEL");
        if (!string.IsNullOrEmpty(googleAiModel))
        {
            config.GoogleAI.Model = googleAiModel;
        }

        // Xai from environment
        var xaiApiKey = Environment.GetEnvironmentVariable("XAI_API_KEY");
        if (!string.IsNullOrEmpty(xaiApiKey) && string.IsNullOrWhiteSpace(config.Xai.ApiKeySource))
        {
            config.Xai.ApiKey = xaiApiKey;
        }

        var xaiModel = Environment.GetEnvironmentVariable("XAI_MODEL");
        if (!string.IsNullOrEmpty(xaiModel))
        {
            config.Xai.Model = xaiModel;
        }

        var xaiEndpoint = Environment.GetEnvironmentVariable("XAI_ENDPOINT");
        if (!string.IsNullOrEmpty(xaiEndpoint))
        {
            config.Xai.Endpoint = xaiEndpoint;
        }

        // Ollama from environment
        var ollamaEndpoint = Environment.GetEnvironmentVariable("OLLAMA_ENDPOINT");
        if (!string.IsNullOrEmpty(ollamaEndpoint))
        {
            config.Ollama.Endpoint = ollamaEndpoint;
        }

        var ollamaModel = Environment.GetEnvironmentVariable("OLLAMA_MODEL");
        if (!string.IsNullOrEmpty(ollamaModel))
        {
            config.Ollama.Model = ollamaModel;
        }

        var ollamaEnabled = Environment.GetEnvironmentVariable("OLLAMA_ENABLED");
        if (!string.IsNullOrEmpty(ollamaEnabled))
        {
            config.Ollama.Enabled = bool.TryParse(ollamaEnabled, out var ollamaEnabledValue) && ollamaEnabledValue;
        }

        // LMStudio from environment
        var lmStudioEndpoint = Environment.GetEnvironmentVariable("LMSTUDIO_ENDPOINT");
        if (!string.IsNullOrEmpty(lmStudioEndpoint))
        {
            config.LMStudio.Endpoint = lmStudioEndpoint;
        }

        var lmStudioModel = Environment.GetEnvironmentVariable("LMSTUDIO_MODEL");
        if (!string.IsNullOrEmpty(lmStudioModel))
        {
            config.LMStudio.Model = lmStudioModel;
        }

        var lmStudioEnabled = Environment.GetEnvironmentVariable("LMSTUDIO_ENABLED");
        if (!string.IsNullOrEmpty(lmStudioEnabled))
        {
            config.LMStudio.Enabled = bool.TryParse(lmStudioEnabled, out var lmStudioEnabledValue) && lmStudioEnabledValue;
        }

        // Generic OpenAI-compatible Chat Completions endpoint from environment
        var compatibleEndpoint = Environment.GetEnvironmentVariable("OPENAI_COMPATIBLE_ENDPOINT");
        if (!string.IsNullOrEmpty(compatibleEndpoint))
        {
            config.OpenAICompatible.Endpoint = compatibleEndpoint;
        }

        var compatibleApiKey = Environment.GetEnvironmentVariable("OPENAI_COMPATIBLE_API_KEY");
        if (!string.IsNullOrEmpty(compatibleApiKey) && string.IsNullOrWhiteSpace(config.OpenAICompatible.ApiKeySource))
        {
            config.OpenAICompatible.ApiKey = compatibleApiKey;
        }

        var compatibleModel = Environment.GetEnvironmentVariable("OPENAI_COMPATIBLE_MODEL");
        if (!string.IsNullOrEmpty(compatibleModel))
        {
            config.OpenAICompatible.Model = compatibleModel;
        }
    }

    // --- YAML <-> JsonNode bridge for key-path mutation (GetValue/SetValue/UnsetValue/ListAll) ---
    // Uses dotted-key JsonNode navigation so a SetValue writes the same clean aliased top-level
    // keys (e.g. "openai") that Load()/OverlayFile read via YamlConfigSerializer — no silent
    // ignore between the mutation API and the typed loader.

    private JsonNode? ReadConfigAsJsonNode()
    {
        if (!File.Exists(_globalConfigPath))
        {
            return null;
        }

        if (Parse(ReadText(_globalConfigPath), _globalConfigPath) is not { } root)
        {
            return null;
        }

        var obj = new DeserializerBuilder().Build().Deserialize<object?>(Write(root));
        return ToJsonNode(obj);
    }

    // Built node by node rather than through YamlDotNet's JSON-compatible emitter, which writes control characters
    // (a tab in a quoted value) into JSON strings unescaped, so a file the loader reads could not be read here.
    // Scalars stay strings, as that emitter quoted them.
    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        IDictionary<object, object?> map => new JsonObject(map.Select(entry =>
            KeyValuePair.Create(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty, ToJsonNode(entry.Value)))),
        IList<object?> list => new JsonArray(list.Select(ToJsonNode).ToArray()),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };

    private void WriteJsonNodeAsYaml(JsonNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_globalConfigPath)!);
        var obj = new DeserializerBuilder().Build().Deserialize<object?>(node.ToJsonString());
        var yaml = new SerializerBuilder().Build().Serialize(obj ?? new Dictionary<string, object>());

        // What is written has to load: a value that does not fit would stop every later start, this command included.
        _ = Parse(yaml, _globalConfigPath);
        File.WriteAllText(_globalConfigPath, yaml);
    }

    // --- Pure JsonNode/string helpers below (no instance state). ---

    private static string? GetNestedValue(JsonNode node, string key)
    {
        var parts = key.Split('.');
        var current = node;

        foreach (var part in parts)
        {
            if (current is JsonObject obj && obj.TryGetPropertyValue(part, out var next))
            {
                current = next;
            }
            else
            {
                // Exact keys only, like the loader: a wrong-case key is not in force, so it has no value to show.
                return null;
            }
        }

        if (current is null)
        {
            return null;
        }

        if (current is JsonValue jsonValue)
        {
            return jsonValue.TryGetValue<string>(out var stringValue) ? stringValue : jsonValue.ToString();
        }

        return current.ToString();
    }

    private static void SetNestedValue(JsonNode root, string key, string value)
    {
        var parts = key.Split('.');
        var current = root.AsObject();

        for (var i = 0; i < parts.Length - 1; i++)
        {
            var part = parts[i];
            var camelPart = ToCamelCase(part);

            if (!current.TryGetPropertyValue(camelPart, out var next) || next is not JsonObject)
            {
                var newObj = new JsonObject();
                current[camelPart] = newObj;
                current = newObj;
            }
            else
            {
                current = next.AsObject();
            }
        }

        var finalKey = ToCamelCase(parts[^1]);

        // Try to parse as appropriate type
        if (bool.TryParse(value, out var boolValue))
        {
            current[finalKey] = boolValue;
        }
        else if (int.TryParse(value, out var intValue))
        {
            current[finalKey] = intValue;
        }
        else
        {
            current[finalKey] = value;
        }
    }

    private static bool RemoveNestedValue(JsonNode root, string key)
    {
        var parts = key.Split('.');
        var current = root.AsObject();

        for (var i = 0; i < parts.Length - 1; i++)
        {
            var part = parts[i];
            var camelPart = ToCamelCase(part);

            if (current.TryGetPropertyValue(camelPart, out var next) && next is JsonObject nextObj)
            {
                current = nextObj;
            }
            else
            {
                return false;
            }
        }

        var finalKey = ToCamelCase(parts[^1]);
        return current.Remove(finalKey);
    }

    private static void FlattenJsonObject(JsonObject obj, string prefix, Dictionary<string, string> result)
    {
        foreach (var prop in obj)
        {
            var key = string.IsNullOrEmpty(prefix) ? prop.Key : $"{prefix}.{prop.Key}";

            if (prop.Value is JsonObject nested)
            {
                FlattenJsonObject(nested, key, result);
            }
            else if (prop.Value is not null)
            {
                var value = prop.Value.ToString();

                // Mask sensitive values
                if (key.Contains("apiKey", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("api_key", StringComparison.OrdinalIgnoreCase))
                {
                    value = MaskValue(value);
                }

                result[key] = value;
            }
        }
    }

    private static string ToCamelCase(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        // Handle snake_case
        if (input.Contains('_'))
        {
            var parts = input.Split('_');
            return parts[0].ToLowerInvariant() +
                string.Concat(parts.Skip(1).Select(p =>
                    char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
        }

        // Simple lowercase first char
        return char.ToLowerInvariant(input[0]) + input[1..];
    }

    private static string MaskValue(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= 8)
        {
            return "***";
        }

        return value[..4] + "..." + value[^4..];
    }
}
