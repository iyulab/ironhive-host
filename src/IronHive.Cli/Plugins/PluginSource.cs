using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IronHive.Agent.Tools;

namespace IronHive.Cli.Plugins;

/// <summary>Where a plugin or a marketplace comes from: a folder of this machine, or a git repository.</summary>
/// <param name="Location">A folder's full path, or what git fetches from.</param>
/// <param name="Ref">A branch, a tag or a full commit id; null is the repository's default branch, or a folder as it is now.</param>
/// <param name="Path">The folder inside it; null is its root.</param>
internal sealed partial record PluginSource(string Location, string? Ref = null, string? Path = null)
{
    /// <summary>Reads a source as a person writes it: a folder's path, a git address, or <c>owner/repo</c> on GitHub.</summary>
    /// <exception cref="PluginException">It is none of these.</exception>
    public static PluginSource Parse(string text, string? reference = null, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.StartsWith('-') || reference?.StartsWith('-') == true)
        {
            throw new PluginException($"\"{(string.IsNullOrWhiteSpace(text) || text.StartsWith('-') ? text : reference)}\" is not a source");
        }

        return new PluginSource(LocationOf(text), reference, path);
    }

    /// <summary>Whether <paramref name="text"/> is written as a folder's path: a name alone is not, it is an entry of a marketplace.</summary>
    public static bool IsFolder(string text) => text is "." or ".." or "~"
        || text.StartsWith("./", StringComparison.Ordinal) || text.StartsWith("../", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal)
        || (OperatingSystem.IsWindows() && (text.StartsWith(@".\", StringComparison.Ordinal) || text.StartsWith(@"..\", StringComparison.Ordinal)
            || text.StartsWith(@"~\", StringComparison.Ordinal)))
        || System.IO.Path.IsPathFullyQualified(text);

    /// <summary><c>~</c> is the person's home folder; anything else stays as it is.</summary>
    public static string ExpandHome(string path) => path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal)
        ? System.IO.Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..])
        : path;

    private static string LocationOf(string text)
    {
        if (IsFolder(text))
        {
            return System.IO.Path.GetFullPath(ExpandHome(text));
        }

        return GitHubName().IsMatch(text) ? $"https://github.com/{text}.git"
            : GitAddress().IsMatch(text) ? text
            : throw new PluginException($"\"{text}\" is not a source: give a folder (./my-plugin), a git address (https://..., ssh://..., git@host:path) or owner/repo on GitHub");
    }

    /// <summary>The source as a person reads it, without a password an address holds.</summary>
    public override string ToString() =>
        Credentials().Replace(Location, "$1") + (Path is null ? "" : $" ({Path})") + (Ref is null ? "" : $" at {Shortened(Ref)}");

    /// <summary>A commit id as a person reads it; another name as it is.</summary>
    public static string Shortened(string revision) => CommitId().IsMatch(revision) ? revision[..7] : revision;

    /// <summary>
    /// Brings the source here. A folder without a ref is used where it is; everything else is fetched into <paramref name="scratch"/>.
    /// </summary>
    /// <returns>The folder, inside the source when <see cref="Path"/> names one, and the commit; null for a folder used where it is.</returns>
    /// <exception cref="PluginException">It cannot be had.</exception>
    public async Task<(string Folder, string? Commit)> FetchAsync(string scratch, CancellationToken cancellationToken)
    {
        if (Ref is null && System.IO.Path.IsPathFullyQualified(Location))
        {
            return (Inside(Location), null);
        }

        Directory.CreateDirectory(scratch);
        await GitAsync(scratch, cancellationToken, "init", "--quiet");
        // One commit, by whatever names it: a branch, a tag or an id.
        await GitAsync(scratch, cancellationToken, "fetch", "--quiet", "--depth", "1", "--no-tags", "--", Location, Ref ?? "HEAD");
        await GitAsync(scratch, cancellationToken, "checkout", "--quiet", "--detach", "FETCH_HEAD");
        var commit = (await GitAsync(scratch, cancellationToken, "rev-parse", "HEAD")).Trim();
        return (Inside(scratch), commit);
    }

    private string Inside(string root)
    {
        var folder = Path is null ? root : System.IO.Path.GetFullPath(System.IO.Path.Join(root, Path));
        if (!IsWithin(folder, root))
        {
            throw new PluginException($"the path {Path} leads out of the source");
        }

        RefuseLinks(folder, root);
        return Directory.Exists(folder) ? folder
            : throw new PluginException(Path is null ? $"there is no folder {root}" : $"there is no folder {Path} in {this with { Path = null }}");
    }

    /// <summary>Refuses a path inside a source that goes through a link: the link can lead anywhere on this machine.</summary>
    /// <exception cref="PluginException">A part of it below <paramref name="root"/> is a link.</exception>
    public static void RefuseLinks(string path, string root)
    {
        for (var part = path; part is not null && IsWithin(part, root) && System.IO.Path.GetRelativePath(root, part) != "."; part = System.IO.Path.GetDirectoryName(part))
        {
            if (new FileInfo(part).LinkTarget is not null)
            {
                throw new PluginException($"{System.IO.Path.GetRelativePath(root, part)} is a link; a plugin's files must be in its source");
            }
        }
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or something in it, by name.</summary>
    public static bool IsWithin(string path, string root)
    {
        var relative = System.IO.Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith($"..{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !System.IO.Path.IsPathFullyQualified(relative);
    }

    private static async Task<string> GitAsync(string folder, CancellationToken cancellationToken, params string[] arguments)
    {
        if (!ProgramResolver.TryResolve("git", out _))
        {
            throw new PluginException("git was not found on PATH; it fetches plugins");
        }

        var start = new ProcessStartInfo
        {
            FileName = ProgramResolver.Resolve("git"),
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // A script keeps the line ends it was written with: a shell does not run one with the ends of Windows.
        foreach (var argument in (string[])["-c", "core.autocrlf=false", "-c", "core.longpaths=true", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        // Set when this runs in a git hook: they would point git at that repository instead of the scratch folder.
        foreach (var name in start.Environment.Keys.Where(name => name is "GIT_DIR" or "GIT_WORK_TREE" or "GIT_INDEX_FILE" or "GIT_OBJECT_DIRECTORY" or "GIT_COMMON_DIR").ToList())
        {
            start.Environment.Remove(name);
        }

        // A marketplace names addresses too: none of them may be one that runs a program ("ext::").
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https:http:ssh:git:file";
        if (Console.IsInputRedirected)
        {
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        }

        using var process = new Process { StartInfo = start };
        process.Start();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0
                ? await output
                : throw new PluginException($"git {arguments[0]} failed: {Credentials().Replace((await error).Trim(), "$1")}");
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    /// <summary>Where an entry of a marketplace has its plugin.</summary>
    /// <param name="entry">The entry's <c>source</c>.</param>
    /// <returns>A source of its own, or null and the folder inside the marketplace.</returns>
    /// <exception cref="PluginException">A kind of source this host does not fetch.</exception>
    public static (PluginSource? Elsewhere, string? Folder) OfEntry(JsonNode? entry)
    {
        if (entry is JsonValue text && text.TryGetValue<string>(out var folder))
        {
            return (null, folder);
        }

        if (entry is not JsonObject source)
        {
            throw new PluginException("its source is neither a folder nor an object");
        }

        var kind = Text(source, "source");
        var reference = Text(source, "sha") ?? Text(source, "ref");
        return kind switch
        {
            "github" => (Parse(Needed(source, "repo"), reference), null),
            "url" => (Parse(Needed(source, "url"), reference), null),
            "git-subdir" => (Parse(Needed(source, "url"), reference, Needed(source, "path")), null),
            _ => throw new PluginException($"its source is of the kind \"{kind}\"; only folders, github, url and git-subdir are fetched"),
        };
    }

    private static string? Text(JsonObject from, string field) =>
        from[field] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static string Needed(JsonObject from, string field) => Text(from, field) ?? throw new PluginException($"its source has no \"{field}\"");

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+\z")]
    private static partial Regex GitHubName();

    [GeneratedRegex(@"\A((https?|ssh|git|file)://\S+|[A-Za-z0-9._-]+@[A-Za-z0-9._-]+:\S+)\z", RegexOptions.IgnoreCase)]
    private static partial Regex GitAddress();

    [GeneratedRegex(@"(\w+://)[^/\s]*@")]
    private static partial Regex Credentials();

    [GeneratedRegex(@"\A[0-9a-f]{40}([0-9a-f]{24})?\z")]
    private static partial Regex CommitId();
}
