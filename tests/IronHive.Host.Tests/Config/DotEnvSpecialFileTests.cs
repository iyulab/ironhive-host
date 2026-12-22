using System.Diagnostics;
using AwesomeAssertions;
using IronHive.Host.Config;

namespace IronHive.Host.Tests.Config;

/// <summary>
/// A project <c>.env</c> that is not an ordinary file. A named pipe reports as a file of length 0 and reading it waits for a
/// writer, so a folder holding one kept the start waiting forever; a link to nothing threw on read. Both are skipped now. A
/// link to an ordinary file is still read.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class DotEnvSpecialFileTests : IDisposable
{
    private const string Variable = "OPENAI_ENDPOINT";

    private readonly TempConfigDirs _dirs = new();
    private readonly string? _before = Environment.GetEnvironmentVariable(Variable);

    public DotEnvSpecialFileTests() => Environment.SetEnvironmentVariable(Variable, null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, _before);
        _dirs.Dispose();
    }

    private string EnvPath => Path.Combine(_dirs.ProjectRoot, ".env");

    private ConfigurationManager Manager() => new(_dirs.ProjectRoot, _dirs.GlobalConfigPath, approveProjectSettings: _ => true);

    [Fact]
    public async Task A_named_pipe_env_does_not_hold_the_load()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Named pipes in a folder are a Unix file type.");
        var ct = TestContext.Current.CancellationToken;
        using (var mkfifo = Process.Start("mkfifo", EnvPath))
        {
            await mkfifo.WaitForExitAsync(ct);
            mkfifo.ExitCode.Should().Be(0);
        }

        var load = Task.Run(() => Manager().Load(), ct);
        var finished = await Task.WhenAny(load, Task.Delay(TimeSpan.FromSeconds(10), ct)) == load;
        if (!finished)
        {
            // Release the blocked reader so the run does not hang: a writer that opens and closes gives it end-of-file.
            await using (new FileStream(EnvPath, FileMode.Open, FileAccess.Write)) { }
            await Task.WhenAny(load, Task.Delay(TimeSpan.FromSeconds(10), ct));
        }

        finished.Should().BeTrue("a named pipe must not be read as the project .env");
        (await load).OpenAI.Endpoint.Should().NotBe("http://from-file.invalid");
    }

    [Fact]
    public void A_link_to_nothing_is_skipped_instead_of_failing_the_load()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a symbolic link needs a privilege on Windows.");
        File.CreateSymbolicLink(EnvPath, Path.Combine(_dirs.ProjectRoot, "missing.env"));

        var config = Manager().Load();

        config.Should().NotBeNull();
        Environment.GetEnvironmentVariable(Variable).Should().BeNull();
    }

    // The positive control: a link that names an ordinary file is followed and read, as before.
    [Fact]
    public void A_link_to_an_ordinary_file_is_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a symbolic link needs a privilege on Windows.");
        var real = Path.Combine(_dirs.ProjectRoot, "real.env");
        File.WriteAllLines(real, [$"{Variable}=http://from-file.invalid"]);
        File.CreateSymbolicLink(EnvPath, real);

        var config = Manager().Load();

        config.OpenAI.Endpoint.Should().Be("http://from-file.invalid");
    }

    [Fact]
    public void An_ordinary_file_is_read_and_an_empty_one_supplies_nothing()
    {
        File.WriteAllLines(EnvPath, [$"{Variable}=http://from-file.invalid"]);
        Manager().Load().OpenAI.Endpoint.Should().Be("http://from-file.invalid");

        File.WriteAllText(EnvPath, string.Empty);
        Manager().Load().OpenAI.Endpoint.Should().NotBe("http://from-file.invalid");
    }
}
