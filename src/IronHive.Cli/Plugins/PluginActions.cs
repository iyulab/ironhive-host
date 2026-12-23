using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using IronHive.Agent.Mcp;
using IronHive.Cli.Commands;
using IronHive.Cli.Services;

namespace IronHive.Cli.Plugins;

/// <summary>What <c>ironhive plugin</c> does, apart from the console it reads and writes.</summary>
/// <param name="home">The IronHive home.</param>
/// <param name="project">The working folder.</param>
/// <param name="ask">Asks the person for a value (the option, the current value); null when nobody is there to ask.</param>
/// <param name="output">What the command says.</param>
/// <param name="environment">Reads an environment variable.</param>
internal sealed class PluginActions(
    string home, string project, Func<PluginOption, string?, string?>? ask, TextWriter output, Func<string, string?>? environment = null)
{
    private const string MarketplaceFile = ".claude-plugin/marketplace.json";

    private readonly PluginStore _store = new(home);

    public async Task InstallAsync(string source, string? reference, string? path, IReadOnlyList<string> values, CancellationToken cancellationToken)
    {
        using var alone = _store.Lock();
        InstalledPlugin origin;
        if (EntryOf(source) is var (entry, marketplace))
        {
            if (reference is not null || path is not null)
            {
                throw new PluginException("the marketplace says where its plugins are; --ref and --path are for a source of your own");
            }

            origin = new InstalledPlugin { Name = "", Revision = "", Folder = "", Marketplace = marketplace, Entry = entry };
        }
        else
        {
            origin = new InstalledPlugin { Name = "", Revision = "", Folder = "", Source = PluginSource.Parse(source, reference, path) };
        }

        await BringAsync(origin, installed: null, values, cancellationToken);
    }

    public async Task UpdateAsync(string? name, CancellationToken cancellationToken)
    {
        using var alone = _store.Lock();
        var plugins = name is null ? _store.Read().Plugins : [Named(name)];
        if (plugins.Count == 0)
        {
            Say("No plugins are installed.");
        }

        var failed = new List<string>();
        foreach (var plugin in plugins)
        {
            try
            {
                await BringAsync(plugin, plugin, [], cancellationToken);
            }
            catch (PluginException ex)
            {
                // The others are still brought up to date.
                failed.Add($"{plugin.Name} stays at {VersionOf(plugin)}: {ex.Message}");
            }
        }

        if (failed.Count > 0)
        {
            throw new PluginException(string.Join(Environment.NewLine, failed));
        }
    }

    public void Configure(string name, IReadOnlyList<string> values)
    {
        using var alone = _store.Lock();
        var plugin = Named(name);
        var manifest = PluginManifest.Read(_store.FolderOf(plugin));
        if (manifest.Options.Count == 0)
        {
            throw new PluginException($"{plugin.Name} has nothing to set");
        }

        if (values.Count == 0 && ask is null)
        {
            throw new PluginException($"say what to set: ironhive plugin configure {plugin.Name} {manifest.Options[0].Key}=<value>");
        }

        var kept = _store.ValuesOf(plugin.Name);
        Take(manifest, values, kept);
        if (values.Count == 0)
        {
            AskFor(manifest.Options, kept);
        }

        _store.Keep(plugin.Name, kept);
        Describe(plugin);
    }

    public void Remove(string name)
    {
        using var alone = _store.Lock();
        var plugin = _store.Find(name);
        var folder = plugin?.Name ?? _store.Residue(name) ?? throw new PluginException($"no plugin named '{name}' is installed");
        // A sign-in is part of what the plugin brought. One that another plugin or the folder uses too is made again when needed.
        var signedOut = plugin is null ? [] : SignOut(plugin);
        var gone = _store.Remove(folder);
        Say($"Removed {folder}.");
        foreach (var server in signedOut)
        {
            Say($"Signed out of {server}.");
        }

        if (!gone)
        {
            Say($"Some of its files are in use and stay until they are deleted: {Path.Combine(home, "plugins", folder)}");
        }
    }

    public void List()
    {
        var (plugins, problems) = _store.Read();
        if (plugins.Count == 0 && problems.Count == 0)
        {
            Say("No plugins are installed. Install one with `ironhive plugin install <source>`.");
        }

        foreach (var plugin in plugins)
        {
            Describe(plugin);
        }

        foreach (var problem in problems)
        {
            Say(problem);
        }
    }

    public async Task AddMarketplaceAsync(string source, string? reference, CancellationToken cancellationToken)
    {
        using var alone = _store.Lock();
        var from = PluginSource.Parse(source, reference);
        await InScratchAsync(async scratch =>
        {
            var (folder, _) = await from.FetchAsync(scratch, cancellationToken);
            var document = ReadMarketplace(folder);
            var name = Text(document, "name");
            if (!PluginManifest.IsName(name))
            {
                throw new PluginException($"{MarketplaceFile} has no usable \"name\"");
            }

            var known = _store.Marketplaces();
            if (known.FirstOrDefault(marketplace => marketplace.Name == name) is { } same && same.Source != from)
            {
                throw new PluginException($"a marketplace named {name} is already there, from {same.Source}; remove it first: ironhive plugin marketplace remove {name}");
            }

            _store.Keep(known.Where(marketplace => marketplace.Name != name).Append(new KnownMarketplace(name!, from)));
            Say($"Added the marketplace {name} ({from}).");
            foreach (var entry in Entries(document))
            {
                Say($"  {Text(entry, "name")}@{name}{(Text(entry, "description") is { } about ? $"  {about}" : "")}");
            }

            return 0;
        });
    }

    public void RemoveMarketplace(string name)
    {
        using var alone = _store.Lock();
        var known = _store.Marketplaces();
        if (known.All(marketplace => marketplace.Name != name))
        {
            throw new PluginException($"there is no marketplace named '{name}'");
        }

        _store.Keep(known.Where(marketplace => marketplace.Name != name));
        Say($"Removed the marketplace {name}.");
        foreach (var plugin in _store.Read().Plugins.Where(plugin => plugin.Marketplace == name))
        {
            Say($"{plugin.Name} came from it: it stays installed and is not updated any more.");
        }
    }

    public void ListMarketplaces()
    {
        var known = _store.Marketplaces();
        if (known.Count == 0)
        {
            Say("No marketplaces were added. Add one with `ironhive plugin marketplace add <source>`.");
        }

        foreach (var marketplace in known)
        {
            Say($"{marketplace.Name}  {marketplace.Source}");
        }
    }

    // "hub" and "hub@company", as opposed to a folder, an address or owner/repo.
    private (string Entry, string Marketplace)? EntryOf(string source)
    {
        if (PluginSource.IsFolder(source) || source.Contains('/') || source.Contains(':'))
        {
            return null;
        }

        var parts = source.Split('@');
        var known = _store.Marketplaces();
        if (parts.Length == 2)
        {
            return known.Any(marketplace => marketplace.Name == parts[1]) ? (parts[0], parts[1])
                : throw new PluginException($"there is no marketplace named '{parts[1]}'; add it first: ironhive plugin marketplace add <source>");
        }

        return known.Count == 1 ? (source, known[0].Name) : throw new PluginException(known.Count == 0
            ? $"'{source}' names a plugin of a marketplace, and none was added. For a folder write ./{source}"
            : $"say which marketplace: {string.Join(" or ", known.Select(marketplace => $"{source}@{marketplace.Name}"))}");
    }

    private async Task BringAsync(InstalledPlugin origin, InstalledPlugin? installed, IReadOnlyList<string> values, CancellationToken cancellationToken) =>
        await InScratchAsync(async scratch =>
        {
            var (folder, commit, entry) = await FetchAsync(origin, scratch, cancellationToken);
            PluginSource.RefuseLinks(Path.Combine(folder, PluginManifest.FilePath), folder);
            PluginManifest manifest;
            if (entry is not null && !File.Exists(Path.Combine(folder, PluginManifest.FilePath)))
            {
                manifest = OfEntry(entry);
                // The entry is a part of the plugin then: a change of it is a new version.
                commit = commit is null ? null
                    : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(commit + manifest.Document.ToJsonString())))[..40];
            }
            else
            {
                manifest = PluginManifest.Read(folder);
            }

            if (installed is null && _store.Find(manifest.Name) is { } there)
            {
                throw new PluginException($"{there.Name} is already installed, from {there.From}; `ironhive plugin update {there.Name}` brings it up to date");
            }

            if (installed is not null && manifest.Name != installed.Name)
            {
                throw new PluginException($"the source now holds a plugin named {manifest.Name}");
            }

            // One whose files are gone is brought again.
            var whole = installed is not null && _store.Has(installed);
            if (commit is not null && whole && commit == installed!.Revision)
            {
                Say($"{Titled(installed)} is up to date.");
                return 0;
            }

            // Asked before anything is written: whoever breaks off here has nothing installed.
            var kept = _store.ValuesOf(manifest.Name).Where(value => manifest.Options.Any(option => option.Key == value.Key))
                .ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal);
            Take(manifest, values, kept);
            if (ask is not null)
            {
                // An update asks only for what the version before it did not have.
                var known = installed is null ? [] : OptionsOf(installed);
                AskFor(manifest.Options.Where(option => !kept.ContainsKey(option.Key) && !known.Contains(option.Key)), kept);
            }

            var (place, revision, links) = _store.Bring(manifest, folder, commit);
            if (whole && revision == installed!.Revision)
            {
                Say($"{Titled(installed)} is up to date.");
                return 0;
            }

            var plugin = origin with { Name = manifest.Name, Version = manifest.Version, Revision = revision, Folder = place };
            // Read as a run will read it: what cannot be used is not made the version in use.
            try
            {
                _ = Load(plugin, kept);
            }
            catch (PluginException) when (installed is null)
            {
                _store.Remove(plugin.Name);
                throw;
            }

            _store.Keep(plugin.Name, kept);
            _store.Use(plugin);
            Say(installed is null ? $"Installed {Titled(plugin)}."
                : installed.Version == plugin.Version ? $"Updated {Titled(plugin)}: its files changed." : $"Updated {plugin.Name} from {VersionOf(installed)} to {VersionOf(plugin)}.");
            Describe(plugin);
            foreach (var link in links)
            {
                Say($"  left out, because it is a link: {link}");
            }

            return 0;
        });

    private static string VersionOf(InstalledPlugin plugin) => plugin.Version ?? PluginSource.Shortened(plugin.Revision);

    private static string Titled(InstalledPlugin plugin) => plugin.Version is null ? plugin.Name : $"{plugin.Name} {plugin.Version}";

    private HashSet<string> OptionsOf(InstalledPlugin plugin)
    {
        try
        {
            return [.. PluginManifest.Read(_store.FolderOf(plugin)).Options.Select(option => option.Key)];
        }
        catch (PluginException)
        {
            return [];
        }
    }

    private async Task<(string Folder, string? Commit, JsonObject? Entry)> FetchAsync(InstalledPlugin origin, string scratch, CancellationToken cancellationToken)
    {
        if (origin.Source is { } own)
        {
            var (place, commit) = await own.FetchAsync(Path.Combine(scratch, "plugin"), cancellationToken);
            return (place, commit, null);
        }

        // Fetched each time: what the marketplace says now is what counts.
        var marketplace = _store.Marketplaces().FirstOrDefault(marketplace => marketplace.Name == origin.Marketplace)
            ?? throw new PluginException($"its marketplace {origin.Marketplace} was removed; add it again to update the plugin");
        var (root, listed) = await marketplace.Source.FetchAsync(Path.Combine(scratch, "marketplace"), cancellationToken);
        var entry = Entries(ReadMarketplace(root)).FirstOrDefault(entry => Text(entry, "name") == origin.Entry)
            ?? throw new PluginException($"the marketplace {origin.Marketplace} has no plugin named {origin.Entry}");
        PluginSource? elsewhere;
        string? folder;
        try
        {
            (elsewhere, folder) = PluginSource.OfEntry(entry["source"]);
        }
        catch (PluginException ex)
        {
            throw new PluginException($"{origin.Entry}@{origin.Marketplace} cannot be installed: {ex.Message}", ex);
        }

        if (elsewhere is null)
        {
            var place = Path.GetFullPath(Path.Join(root, folder));
            return !PluginSource.IsWithin(place, root) ? throw new PluginException($"the marketplace names a folder outside itself: {folder}")
                : Directory.Exists(place) ? (Unlinked(place, root), listed, entry)
                : throw new PluginException($"the marketplace has no folder {folder}");
        }

        if (Path.IsPathFullyQualified(elsewhere.Location) || elsewhere.Location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            // Only a person names a folder of this machine.
            throw new PluginException($"{origin.Entry}@{origin.Marketplace} cannot be installed: the marketplace names a folder of this machine");
        }

        var (fetched, id) = await elsewhere.FetchAsync(Path.Combine(scratch, "plugin"), cancellationToken);
        return (fetched, id, entry);
    }

    private static string Unlinked(string place, string root)
    {
        PluginSource.RefuseLinks(place, root);
        return place;
    }

    // A plugin without a manifest is what its entry says it is.
    private static PluginManifest OfEntry(JsonObject entry)
    {
        var document = (JsonObject)entry.DeepClone();
        document.Remove("source");
        document.Remove("strict");
        try
        {
            return PluginManifest.Parse(document);
        }
        catch (FormatException ex)
        {
            throw new PluginException($"the marketplace's entry cannot be used: {ex.Message}", ex);
        }
    }

    private static JsonObject ReadMarketplace(string folder)
    {
        var path = Path.Combine(folder, MarketplaceFile);
        PluginSource.RefuseLinks(path, folder);
        if (!File.Exists(path))
        {
            throw new PluginException(File.Exists(Path.Combine(folder, PluginManifest.FilePath))
                ? $"this is a plugin, not a marketplace ({MarketplaceFile} is missing): install it with `ironhive plugin install`"
                : $"there is no {MarketplaceFile} in it");
        }

        try
        {
            return PluginManifest.JsonFile(path);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            throw new PluginException($"{MarketplaceFile} cannot be read: {ex.Message}", ex);
        }
    }

    private static IEnumerable<JsonObject> Entries(JsonObject marketplace) => marketplace["plugins"] is JsonArray plugins ? plugins.OfType<JsonObject>() : [];

    private static string? Text(JsonObject from, string field) => from[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // "key=value"; an option that takes several is given several times.
    private static void Take(PluginManifest manifest, IReadOnlyList<string> values, Dictionary<string, string> kept)
    {
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in values)
        {
            var split = pair.IndexOf('=');
            var key = split < 0 ? pair : pair[..split];
            var option = manifest.Options.FirstOrDefault(option => option.Key == key)
                ?? throw new PluginException(manifest.Options.Count == 0 ? $"{manifest.Name} has nothing to set"
                    : $"{manifest.Name} has no \"{key}\" to set; it has {string.Join(", ", manifest.Options.Select(known => known.Key))}");
            if (split < 0)
            {
                throw new PluginException($"write it as {key}=<value>");
            }

            var again = !given.Add(key);
            if (again && !option.Multiple)
            {
                throw new PluginException($"{key} is given twice");
            }

            if (pair[(split + 1)..] is not { Length: > 0 } value)
            {
                // Back to what the plugin declares.
                kept.Remove(key);
                continue;
            }

            var read = option.Checked(value);
            kept[key] = again && kept.TryGetValue(key, out var before) ? $"{before},{read}" : read;
        }
    }

    private void AskFor(IEnumerable<PluginOption> options, Dictionary<string, string> kept)
    {
        foreach (var option in options)
        {
            while (true)
            {
                var answer = ask!(option, kept.GetValueOrDefault(option.Key) ?? option.Default);
                if (string.IsNullOrEmpty(answer))
                {
                    if (option.Required && !kept.ContainsKey(option.Key) && option.Default is null)
                    {
                        Say($"{option.Key} is needed.");
                        continue;
                    }

                    break;
                }

                try
                {
                    kept[option.Key] = option.Checked(answer);
                    break;
                }
                catch (PluginException ex)
                {
                    Say(ex.Message);
                }
            }
        }
    }

    private PluginBundle Load(InstalledPlugin plugin, IReadOnlyDictionary<string, string>? values = null) =>
        PluginBundle.Read(_store.FolderOf(plugin), _store.DataOf(plugin.Name), project, values ?? _store.ValuesOf(plugin.Name), environment);

    private void Describe(InstalledPlugin plugin)
    {
        Say($"{plugin.Name} {plugin.Version ?? "(no version)"}  {plugin.From}, {PluginSource.Shortened(plugin.Revision)}");
        PluginBundle bundle;
        try
        {
            bundle = Load(plugin);
        }
        catch (PluginException ex)
        {
            Say($"  is not used: {ex.Message}");
            return;
        }

        foreach (var name in bundle.Servers.Plugins.Keys.Order(StringComparer.Ordinal))
        {
            Say($"  MCP server {name}: {bundle.ShownServers[name]}");
        }

        foreach (var issue in bundle.Servers.Issues)
        {
            Say($"  MCP server {issue.Entry}{(issue.Kind == McpConfigIssueKind.Refused ? " is not connected" : "")}: {issue.Message}");
        }

        foreach (var hook in bundle.Hooks)
        {
            Say($"  hook at {hook.Event}{(hook.Matcher.Length > 0 ? $" ({hook.Matcher})" : "")}: {hook.Handler.Name}");
        }

        if (bundle.Skills.Count > 0)
        {
            Say($"  skills: {string.Join(", ", bundle.Skills.Select(skill => skill.Name))}");
        }

        foreach (var option in bundle.Manifest.Options)
        {
            var value = bundle.Variables.ValueOf(option.Key);
            Say($"  {option.Key} = {(value is null ? "(not set)" : option.Sensitive ? "(set)" : value)}");
        }

        foreach (var note in bundle.Notes)
        {
            Say($"  {note}");
        }
    }

    private InstalledPlugin Named(string name) => _store.Find(name) ?? throw new PluginException($"no plugin named '{name}' is installed");

    private List<string> SignOut(InstalledPlugin plugin)
    {
        try
        {
            var tokens = Path.Combine(home, "mcp-auth");
            return [.. Load(plugin).Servers.Plugins.Where(server => server.Value.Transport == McpTransportType.Http && McpSignInTokens.Remove(tokens, server.Value.Url!))
                .Select(server => server.Key)];
        }
        catch (PluginException)
        {
            // What cannot be read names no server.
            return [];
        }
    }

    private static async Task InScratchAsync(Func<string, Task<int>> work)
    {
        var scratch = Directory.CreateTempSubdirectory("ironhive-plugin-").FullName;
        try
        {
            await work(scratch);
        }
        finally
        {
            PluginStore.TryDelete(scratch);
        }
    }

    // Much of what is said was written by the plugin.
    private void Say(string line) => output.WriteLine(string.Join($"{Environment.NewLine}    ", line.ReplaceLineEndings("\n").Split('\n').Select(ApprovalArguments.Visible)));
}
