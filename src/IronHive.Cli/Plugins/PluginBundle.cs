using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IronHive.Agent.Mcp;
using IronHive.Agent.Skills;
using IronHive.Cli.Hooks;

namespace IronHive.Cli.Plugins;

/// <summary>
/// What an installed plugin brings to a run: MCP servers, hooks and skills, read from the layout Claude Code defines. Its parts carry the
/// names they have there - a server is <c>plugin:name:server</c>, a skill <c>name:skill</c> - so the plugin's own texts and hooks find them.
/// </summary>
internal sealed class PluginBundle
{
    // What a plugin can hold and this host does nothing with: a manifest field, and where the files are when it is not written.
    private static readonly (string Field, string Place, string What)[] Unused =
    [
        ("commands", "commands", "commands"),
        ("agents", "agents", "agents"),
        ("lspServers", ".lsp.json", "language servers"),
        ("outputStyles", "output-styles", "output styles"),
        ("workflows", "workflows", "workflows"),
        ("themes", "themes", "themes"),
        ("monitors", "monitors", "monitors"),
        ("channels", "", "message channels"),
        ("", "bin", "programs for the shell's PATH (bin/)"),
    ];

    private PluginBundle(PluginManifest manifest, PluginVariables variables, string root)
    {
        Manifest = manifest;
        Variables = variables;
        Root = root;
    }

    public PluginManifest Manifest { get; }

    public PluginVariables Variables { get; }

    public string Root { get; }

    /// <summary>The servers that can be connected; one that cannot is among <see cref="McpPluginsConfig.Issues"/>.</summary>
    public McpPluginsConfig Servers { get; private set; } = new();

    /// <summary>What each server is, for a person to read: without the values nobody should see.</summary>
    public IReadOnlyDictionary<string, string> ShownServers { get; private set; } = new Dictionary<string, string>();

    /// <summary>The environment variables the servers' headers are made of: credentials a tool's program does not get.</summary>
    public IReadOnlyCollection<string> CredentialVariables { get; private set; } = [];

    public IReadOnlyList<HookRule> Hooks { get; private set; } = [];

    public IReadOnlyList<SkillManifest> Skills { get; private set; } = [];

    /// <summary>What of the plugin does nothing here. Said when it is installed and listed, not at every run: its user cannot change it.</summary>
    public IReadOnlyList<string> Notes { get; private set; } = [];

    /// <summary>Reads an installed plugin.</summary>
    /// <exception cref="PluginException">It cannot be used.</exception>
    public static PluginBundle Read(string root, string data, string project, IReadOnlyDictionary<string, string> values, Func<string, string?>? environment = null)
    {
        var manifest = PluginManifest.Read(root);
        var bundle = new PluginBundle(manifest, new PluginVariables(root, data, project, manifest, values, environment), root);
        var notes = new List<string>();
        try
        {
            bundle.ReadServers(notes);
            bundle.ReadHooks(notes);
            bundle.ReadSkills(notes);
            NoteUnused(manifest, root, notes);
        }
        catch (Exception ex) when (ex is not PluginException)
        {
            // Whatever is wrong with the files of one plugin, the program starts and the others are used.
            throw new PluginException(ex.Message, ex);
        }

        bundle.Notes = notes;
        return bundle;
    }

    private static void NoteUnused(PluginManifest manifest, string root, List<string> notes)
    {
        var experimental = manifest.Document["experimental"] as JsonObject;
        var unused = Unused.Where(part => (part.Field.Length > 0 && (manifest.Document.ContainsKey(part.Field) || experimental?.ContainsKey(part.Field) == true))
            || (part.Place.Length > 0 && Path.Exists(Path.Combine(root, part.Place)))).Select(part => part.What).ToList();
        if (unused.Count > 0)
        {
            notes.Add($"not used here: its {string.Join(", ", unused)}");
        }

        if (manifest.Document["dependencies"] is JsonArray { Count: > 0 } needed)
        {
            notes.Add($"it needs other plugins, which are installed by themselves: {string.Join(", ", needed.Select(one => one is JsonObject named ? named["name"]?.ToString() : one?.ToString()))}");
        }
    }

    /// <summary>The name of one of the plugin's servers, here and in the plugin's own hooks.</summary>
    public static string ServerName(string plugin, string server) => $"plugin:{plugin}:{server}";

    /// <summary>A skill's text as the model gets it: with the folders and the user's values in it, but never a sensitive one.</summary>
    public string SkillText(string text) => Variables.Fill(text, [], nativePaths: false, option => $"[{option.Key}: kept from the model]");

    // The default file first, then what the manifest names: a server named twice is the later one.
    private void ReadServers(List<string> notes)
    {
        var entries = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (File.Exists(Path.Combine(Root, ".mcp.json")))
        {
            Add(FileOf("./.mcp.json"), ".mcp.json");
        }

        foreach (var part in PartsOf("mcpServers"))
        {
            switch (part)
            {
                case JsonObject inline:
                    Add(inline, "mcpServers");
                    break;
                case var _ when TextOf(part) is { } path && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase):
                    Add(FileOf(path), path);
                    break;
                default:
                    notes.Add($"not used here: the MCP bundle {part}");
                    break;
            }
        }

        var credentials = new HashSet<string>(StringComparer.Ordinal);
        var issues = new List<McpConfigIssue>();
        var ready = new JsonObject();
        var shown = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (server, definition) in entries)
        {
            var name = ServerName(Manifest.Name, server);
            var missing = new List<string>();
            var filled = Filled(definition, missing, null);
            if (missing.Count > 0)
            {
                issues.Add(new McpConfigIssue(name, McpConfigIssueKind.Refused, Needs(missing)));
                continue;
            }

            if (filled is JsonObject entry)
            {
                if (entry["headers"] is not null)
                {
                    Filled(definition!["headers"], missing, credentials);
                }

                if (entry.ContainsKey("command"))
                {
                    // Its own definition of a variable holds over these.
                    var own = entry["env"] as JsonObject ?? [];
                    entry["env"] = new JsonObject(Variables.ForProcess(withValues: false).Where(variable => !own.ContainsKey(variable.Key))
                        .Select(variable => KeyValuePair.Create(variable.Key, (JsonNode?)variable.Value))
                        .Concat(own.Select(variable => KeyValuePair.Create(variable.Key, variable.Value?.DeepClone()))));
                }
            }

            ready[name] = filled;
            shown[name] = Variables.Shown(definition is not JsonObject written ? "" : TextOf(written["url"])
                ?? string.Join(' ', new[] { TextOf(written["command"]) }.Concat((written["args"] as JsonArray ?? []).Select(argument => argument?.ToString()))));
        }

        var read = McpPluginsConfigLoader.Parse(new JsonObject { ["mcpServers"] = ready }.ToJsonString());
        Servers = read with { Issues = [.. issues, .. read.Issues] };
        CredentialVariables = credentials;
        ShownServers = shown;

        void Add(JsonObject document, string place)
        {
            // Both shapes are written: with the "mcpServers" of a project's file, and without.
            var servers = document.ContainsKey("mcpServers")
                ? document["mcpServers"] as JsonObject ?? throw new FormatException($"{place}: \"mcpServers\" must be an object")
                : document;
            foreach (var (server, definition) in servers)
            {
                if (server.Length == 0 || server.Any(char.IsControl))
                {
                    throw new FormatException($"{place}: a server's name must be written with letters a person can read");
                }

                entries[server] = definition;
            }
        }
    }

    private JsonNode? Filled(JsonNode? value, List<string> missing, HashSet<string>? read) => value switch
    {
        JsonObject fields => new JsonObject(fields.Select(field => KeyValuePair.Create(field.Key, Filled(field.Value, missing, read)))),
        JsonArray items => new JsonArray([.. items.Select(item => Filled(item, missing, read))]),
        _ when TextOf(value) is { } text => Variables.FillWithEnvironment(text, missing, read),
        _ => value?.DeepClone(),
    };

    private string Needs(IEnumerable<string> missing) => string.Join("; ", missing.Distinct().Select(name =>
        name.StartsWith("user_config.", StringComparison.Ordinal)
            ? $"it needs {name["user_config.".Length..]}: set it with `ironhive plugin configure {Manifest.Name} {name["user_config.".Length..]}=<value>`"
            : $"the environment variable {name} is not set"));

    private void ReadHooks(List<string> notes)
    {
        var files = new List<(string Place, JsonObject Content)>();
        if (File.Exists(Path.Combine(Root, "hooks", HooksFile.Name)))
        {
            files.Add(("hooks/hooks.json", FileOf("./hooks/hooks.json")));
        }

        foreach (var part in PartsOf("hooks"))
        {
            files.Add(part is JsonObject inline
                ? ("hooks", new JsonObject { ["hooks"] = inline.DeepClone() })
                : (part?.ToString() ?? "hooks", FileOf(TextOf(part) ?? throw new FormatException("\"hooks\" must name files or hold the hooks"))));
        }

        var rules = new List<HookRule>();
        var environment = Variables.ForProcess(withValues: true);
        foreach (var (place, content) in files)
        {
            HooksFile file;
            try
            {
                file = HooksFile.Parse(Encoding.UTF8.GetBytes(content.ToJsonString()));
            }
            catch (FormatException ex)
            {
                throw new FormatException($"{place}: {ex.Message}", ex);
            }

            notes.AddRange(file.Notes);
            foreach (var rule in file.Rules)
            {
                if (rule.Handler.Command is null)
                {
                    rules.Add(rule);
                    continue;
                }

                var missing = new List<string>();
                if (rule.Handler.Arguments is null && rule.Handler.Command.Contains("${user_config.", StringComparison.Ordinal))
                {
                    // A shell would read the value as part of the command.
                    notes.Add($"the {rule.Event} hook \"{rule.Handler.Command}\" is not run: a shell command takes a value from CLAUDE_PLUGIN_OPTION_<KEY>, not from ${{user_config.<key>}}");
                    continue;
                }

                var direct = rule.Handler.Arguments is not null;
                // A folder can be named like a piece of a script: a shell gets the variable, not the name.
                var project = direct ? null : rule.Handler.PowerShell == true ? "${env:CLAUDE_PROJECT_DIR}" : "${CLAUDE_PROJECT_DIR}";
                var handler = rule.Handler with
                {
                    Label = string.Join(' ', new[] { rule.Handler.Command }.Concat(rule.Handler.Arguments ?? [])
                        .Select(part => Variables.Fill(part, [], nativePaths: false, option => $"({option.Key})", project))),
                    Command = Variables.Fill(rule.Handler.Command, missing, nativePaths: direct || rule.Handler.PowerShell == true, project: project),
                    Arguments = rule.Handler.Arguments?.Select(argument => Variables.Fill(argument, missing, nativePaths: true)).ToList(),
                    Environment = environment,
                };
                if (missing.Count > 0)
                {
                    notes.Add($"the {rule.Event} hook \"{rule.Handler.Name}\" is not run: {Needs(missing)}");
                    continue;
                }

                rules.Add(rule with { Handler = handler });
            }
        }

        Hooks = rules;
    }

    private void ReadSkills(List<string> notes)
    {
        var skills = new List<SkillManifest>();
        foreach (var part in new[] { JsonValue.Create("./skills/") }.Concat(PartsOf("skills")).Select(part => TextOf(part) ?? throw new FormatException("\"skills\" must name folders")).Distinct())
        {
            var folder = Path.TrimEndingDirectorySeparator(Place(part));
            if (!Directory.Exists(folder))
            {
                if (part != "./skills/")
                {
                    notes.Add($"there is no folder {part} for its skills");
                }

                continue;
            }

            // A folder of skills, or the folder of one.
            var one = File.Exists(Path.Combine(folder, "SKILL.md"));
            // Written for a client with fields of its own: they are no reason to leave the skill out.
            var found = SkillDiscovery.Discover(new SkillsConfig { Roots = [one ? Path.GetDirectoryName(folder)! : folder], UnknownFields = UnknownFieldPolicy.Accept });
            notes.AddRange(found.Diagnostics.Where(diagnostic => diagnostic.Severity == SkillDiagnosticSeverity.Error && (!one || PluginSource.IsWithin(diagnostic.Path, folder)))
                .Select(diagnostic => $"the skill {Path.GetRelativePath(Root, diagnostic.Path)} is not used: {diagnostic.Message}"));
            foreach (var skill in found.Skills.Where(skill => !one || PluginSource.IsWithin(skill.Directory, folder)))
            {
                if (IsForPeopleOnly(skill.SkillFilePath))
                {
                    notes.Add($"the skill {skill.Name} is not used: it is one only a person starts (disable-model-invocation)");
                }
                else if (skills.All(other => other.Name != $"{Manifest.Name}:{skill.Name}"))
                {
                    skills.Add(skill with { Name = $"{Manifest.Name}:{skill.Name}", Description = SkillText(skill.Description) });
                }
            }
        }

        Skills = skills;
    }

    private static bool IsForPeopleOnly(string file) => File.ReadLines(file).Skip(1).TakeWhile(line => line.TrimEnd() != "---")
        .Any(line => string.Concat(line.Where(c => c is not (' ' or '"' or '\''))).StartsWith("disable-model-invocation:true", StringComparison.OrdinalIgnoreCase));

    private List<JsonNode?> PartsOf(string field) => Manifest.Document[field] switch
    {
        null => [],
        JsonArray list => [.. list],
        var one => [one],
    };

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private JsonObject FileOf(string path)
    {
        var place = Place(path);
        if (!File.Exists(place))
        {
            throw new FormatException($"there is no file {path}");
        }

        try
        {
            return PluginManifest.JsonFile(place);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"{path}: {ex.Message}", ex);
        }
    }

    private string Place(string path)
    {
        var place = Path.GetFullPath(Path.Join(Root, path));
        return !Path.IsPathRooted(path) && PluginSource.IsWithin(place, Root) ? place : throw new FormatException($"the path {path} leads out of the plugin");
    }
}
