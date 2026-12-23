using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronHive.Cli.Plugins;

/// <summary>One installed plugin, as its <c>install.json</c> keeps it.</summary>
internal sealed record InstalledPlugin
{
    public required string Name { get; init; }

    public string? Version { get; init; }

    /// <summary>What was installed: the commit, or a digest of a folder's files.</summary>
    public required string Revision { get; init; }

    /// <summary>The folder of this version, inside the plugin's own.</summary>
    public required string Folder { get; init; }

    /// <summary>Where it came from; null for one of a marketplace.</summary>
    public PluginSource? Source { get; init; }

    /// <summary>The marketplace it came from and what the plugin is called there.</summary>
    public string? Marketplace { get; init; }

    public string? Entry { get; init; }

    [JsonIgnore]
    public string From => Source?.ToString() ?? $"{Entry}@{Marketplace}";
}

/// <summary>A marketplace a person added.</summary>
internal sealed record KnownMarketplace(string Name, PluginSource Source);

/// <summary>
/// The plugins installed for this person, under <c>plugins/</c> in the IronHive home. Each has a folder of its own: <c>install.json</c>
/// says which version is used and is written last, so a plugin is there wholly or not at all; <c>config.json</c> holds the values its user
/// gave; <c>data/</c> is what the plugin keeps itself.
/// </summary>
internal sealed class PluginStore(string home)
{
    private const string RecordFile = "install.json";
    private const string ValuesFile = "config.json";

    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _root = Path.Combine(home, "plugins");
    private readonly string _marketplaces = Path.Combine(home, "plugin-marketplaces.json");

    /// <summary>The files of the version in use. The folder has the plugin's name: a plugin that is one skill goes by it.</summary>
    public string FolderOf(InstalledPlugin plugin) => PlaceOf(plugin.Name, plugin.Folder);

    /// <summary>Whether the version's files are there.</summary>
    public bool Has(InstalledPlugin plugin) => File.Exists(Path.Combine(FolderOf(plugin), PluginManifest.FilePath));

    private string PlaceOf(string name, string version) => Path.Combine(_root, name, version, name);

    /// <summary>Keeps other <c>ironhive plugin</c> commands from changing anything until it is disposed.</summary>
    /// <exception cref="PluginException">Another one is at work.</exception>
    public IDisposable Lock()
    {
        try
        {
            Directory.CreateDirectory(_root);
            return new FileStream(Path.Combine(_root, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new PluginException($"another `ironhive plugin` command is at work: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PluginException($"{_root} cannot be written: {ex.Message}", ex);
        }
    }

    public string DataOf(string name) => Path.Combine(_root, name, "data");

    /// <summary>Everything installed, by name, and what cannot be read.</summary>
    public (IReadOnlyList<InstalledPlugin> Plugins, IReadOnlyList<string> Problems) Read()
    {
        var plugins = new List<InstalledPlugin>();
        var problems = new List<string>();
        if (!Directory.Exists(_root))
        {
            return (plugins, problems);
        }

        foreach (var folder in Directory.EnumerateDirectories(_root).Order(StringComparer.OrdinalIgnoreCase))
        {
            // Without a record it is what an interrupted install, or a removal of files in use, left behind.
            var record = Path.Combine(folder, RecordFile);
            if (!File.Exists(record))
            {
                continue;
            }

            try
            {
                var plugin = JsonSerializer.Deserialize<InstalledPlugin>(File.ReadAllBytes(record), Format)
                    ?? throw new JsonException("it is empty");
                if (!string.Equals(plugin.Name, Path.GetFileName(folder), StringComparison.Ordinal) || !IsFolderName(plugin.Folder) || plugin.Revision is null)
                {
                    throw new JsonException("it does not belong here");
                }

                plugins.Add(plugin);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                problems.Add($"the plugin in {folder} is not used: {RecordFile} cannot be read ({ex.Message}); remove it with `ironhive plugin remove {Path.GetFileName(folder)}` and install it again");
            }
        }

        return (plugins, problems);
    }

    public InstalledPlugin? Find(string name) =>
        Read().Plugins.FirstOrDefault(plugin => string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The values a person gave a plugin.</summary>
    /// <exception cref="PluginException">The file cannot be read.</exception>
    public Dictionary<string, string> ValuesOf(string name)
    {
        var path = Path.Combine(_root, name, ValuesFile);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new PluginException($"{path} cannot be read: {ex.Message}", ex);
        }
    }

    public void Keep(string name, IReadOnlyDictionary<string, string> values)
    {
        Directory.CreateDirectory(Path.Combine(_root, name));
        Write(Path.Combine(_root, name, ValuesFile), values);
    }

    /// <summary>Copies a plugin's files in as a version of their own. Nothing uses them before <see cref="Use"/>.</summary>
    /// <param name="manifest">The plugin's manifest; written beside its files when they have none.</param>
    /// <param name="from">The files.</param>
    /// <param name="commit">What names the version; null makes a digest of the files.</param>
    /// <returns>The version's folder, the revision, and the links that were left out.</returns>
    public (string Folder, string Revision, IReadOnlyList<string> Links) Bring(PluginManifest manifest, string from, string? commit)
    {
        var plugin = Path.Combine(_root, manifest.Name);
        var arriving = Path.Combine(plugin, $".arriving-{Guid.NewGuid():N}");
        try
        {
            var links = new List<string>();
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var files = Path.Combine(arriving, manifest.Name);
            Copy(from, files, from, digest, links);
            if (!File.Exists(Path.Combine(files, PluginManifest.FilePath)))
            {
                var document = manifest.Document.ToJsonString();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(files, PluginManifest.FilePath))!);
                File.WriteAllText(Path.Combine(files, PluginManifest.FilePath), document);
                digest.AppendData(Encoding.UTF8.GetBytes(document));
            }

            var revision = commit ?? Convert.ToHexStringLower(digest.GetHashAndReset())[..40];
            var folder = $"{Safe(manifest.Version)}-{revision[..12]}";
            var place = Path.Combine(plugin, folder);
            if (File.Exists(Path.Combine(PlaceOf(manifest.Name, folder), PluginManifest.FilePath)))
            {
                // The same files.
                TryDelete(arriving);
                return (folder, revision, links);
            }

            if (Directory.Exists(place))
            {
                Discard(place);
            }

            Directory.Move(arriving, place);
            return (folder, revision, links);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(arriving);
            throw new PluginException($"the files of {manifest.Name} cannot be copied: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Makes a version the one that is used. The one before it stays for a week: a session that is open has its paths, and a guard
    /// whose script is gone would let through what it is there to stop.
    /// </summary>
    public void Use(InstalledPlugin plugin)
    {
        var folder = Path.Combine(_root, plugin.Name);
        var before = Find(plugin.Name)?.Folder;
        Directory.CreateDirectory(DataOf(plugin.Name));
        Write(Path.Combine(folder, RecordFile), plugin);
        foreach (var other in Directory.EnumerateDirectories(folder)
            .Where(path => Path.GetFileName(path) is var name && name != plugin.Folder && name != "data"))
        {
            if (Path.GetFileName(other) == before)
            {
                Directory.SetLastWriteTimeUtc(other, DateTime.UtcNow);
            }
            else if (Path.GetFileName(other).StartsWith('.'))
            {
                TryDelete(other);
            }
            else if (Directory.GetLastWriteTimeUtc(other) < DateTime.UtcNow.AddDays(-7))
            {
                Discard(other);
            }
        }
    }

    // Whole or not at all: a folder something is running from cannot be renamed on Windows, and is left for the next time.
    private static void Discard(string version)
    {
        var going = Path.Combine(Path.GetDirectoryName(version)!, $".going-{Guid.NewGuid():N}");
        try
        {
            Directory.Move(version, going);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        TryDelete(going);
    }

    /// <summary>Deletes a plugin with its values and its data.</summary>
    /// <returns>False when files are left because a program still uses them; the plugin is not used any more either way.</returns>
    public bool Remove(string name)
    {
        var folder = Path.Combine(_root, name);
        File.Delete(Path.Combine(folder, RecordFile));
        File.Delete(Path.Combine(folder, ValuesFile));
        return TryDelete(folder);
    }

    /// <summary>The folder's name as it is on the disk, for a plugin whose record cannot be read; null when there is none.</summary>
    public string? Residue(string name) => !PluginManifest.IsName(name) || !Directory.Exists(_root) ? null
        : Directory.EnumerateDirectories(_root).Select(Path.GetFileName).FirstOrDefault(found => string.Equals(found, name, StringComparison.OrdinalIgnoreCase));

    /// <exception cref="PluginException">The file cannot be read.</exception>
    public IReadOnlyList<KnownMarketplace> Marketplaces()
    {
        try
        {
            return File.Exists(_marketplaces) ? JsonSerializer.Deserialize<List<KnownMarketplace>>(File.ReadAllBytes(_marketplaces), Format) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new PluginException($"{_marketplaces} cannot be read: {ex.Message}", ex);
        }
    }

    public void Keep(IEnumerable<KnownMarketplace> marketplaces) =>
        Write(_marketplaces, marketplaces.OrderBy(marketplace => marketplace.Name, StringComparer.Ordinal).ToList());

    private static bool IsFolderName(string? name) =>
        name is { Length: > 0 } && name is not ("." or "..") && name == Path.GetFileName(name);

    private static string Safe(string? version) =>
        version is null ? "0" : new string([.. version.Take(40).Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_')]).TrimStart('.') is { Length: > 0 } safe ? safe : "0";

    // The values may hold a key, and so may an address: for this person only.
    private static void Write<T>(string path, T content)
    {
        try
        {
            var arriving = $"{path}.{Guid.NewGuid():N}";
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(arriving, options))
            {
                JsonSerializer.Serialize(stream, content, Format);
            }

            File.Move(arriving, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PluginException($"{path} cannot be written: {ex.Message}", ex);
        }
    }

    // A link is left out and named: what it leads to may be outside the plugin, and may be something else tomorrow.
    private static void Copy(string from, string to, string root, IncrementalHash digest, List<string> links)
    {
        Directory.CreateDirectory(to);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
            if (entry.LinkTarget is not null)
            {
                links.Add(relative);
            }
            else if (entry is DirectoryInfo)
            {
                if (entry.Name != ".git")
                {
                    Copy(entry.FullName, Path.Combine(to, entry.Name), root, digest, links);
                }
            }
            else if (entry.Name != ".git")
            {
                var place = Path.Combine(to, entry.Name);
                File.Copy(entry.FullName, place);
                File.SetAttributes(place, File.GetAttributes(place) & ~FileAttributes.ReadOnly);
                digest.AppendData(Encoding.UTF8.GetBytes($"{relative}\n"));
                using var content = File.OpenRead(place);
                digest.AppendData(SHA256.HashData(content));
            }
        }
    }

    /// <summary>Deletes a folder; false when something in it is in use.</summary>
    internal static bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                // What git writes is read-only, which Windows does not delete.
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    if (OperatingSystem.IsWindows() && file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }
                }

                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
