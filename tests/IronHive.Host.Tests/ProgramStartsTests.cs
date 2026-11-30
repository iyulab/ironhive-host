using System.Text.RegularExpressions;
using IronHive.Agent.Tools;
using IronHive.Host.Utils;
using Xunit;

namespace IronHive.Host.Tests;

/// <summary>Tests that change the process's current folder run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CurrentFolderGroup
{
    public const string Name = "CurrentFolder";
}

/// <summary>
/// A program the host starts by name is the one on PATH, never a same-named file in the folder the process runs from.
/// On Windows the CLI sets the variable that makes the operating system skip the current folder (see
/// <see cref="ProgramLookupHardeningTests"/>); elsewhere the host looks the program up through the agent's resolver.
/// </summary>
[Collection(CurrentFolderGroup.Name)]
public sealed class ProgramStartsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hostprograms").FullName;
    private readonly string _startDirectory = Directory.GetCurrentDirectory();

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_startDirectory);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_git_in_the_current_folder_is_not_the_git_the_host_runs()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows is held by the variable the CLI sets (ProgramLookupHardeningTests).");
        Assert.SkipUnless(ProgramResolver.TryResolve("git", out _), "git is not installed here.");

        // A file named git that fails every call: if the host ran it, git would read as not installed, while the git on PATH
        // (checked above) answers. IsGitAvailable starts git, which is what separates the two.
        var decoyFolder = Directory.CreateDirectory(Path.Combine(_root, "decoy")).FullName;
        var decoy = Path.Combine(decoyFolder, "git");
        File.WriteAllText(decoy, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(decoy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.SetCurrentDirectory(decoyFolder);

        Assert.True(GitHelper.IsGitAvailable());
    }

    [Fact]
    public void Every_program_start_in_the_host_sources_goes_through_the_resolver()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "IronHive.Host.slnx")))
        {
            root = root.Parent;
        }

        Assert.SkipWhen(root is null, "The sources are not next to the test binaries.");
        var assignment = new Regex(@"\bFileName\s*=\s*(?<value>[^;\r\n]+)", RegexOptions.Compiled);
        var starts = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(file => assignment.Matches(File.ReadAllText(file)).Select(match => (file, value: match.Groups["value"].Value)))
            .ToList();

        // Positive control: the scan sees the starts this host has, so an empty result cannot read as «all clean».
        Assert.True(starts.Count >= 8, $"Expected the host's program starts, found {starts.Count}.");
        var bare = starts.Where(s => !s.value.Contains("ProgramResolver.Resolve(", StringComparison.Ordinal)).ToList();
        Assert.True(bare.Count == 0, "Started by name, not through ProgramResolver.Resolve: "
            + string.Join("; ", bare.Select(s => $"{Path.GetFileName(s.file)}: {s.value.Trim()}")));
    }
}
