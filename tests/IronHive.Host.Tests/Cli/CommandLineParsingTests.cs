using System.Text.Json;
using AwesomeAssertions;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Tests.Config;
using IronHive.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// The command line as the program configures it: an option no command declares is refused with exit code 1 - in a machine
/// format as that format's failure object on stdout - instead of being dropped while the command runs without it.
/// </summary>
[Collection(nameof(ProcessWorkingDirectoryScope))]
public sealed class CommandLineParsingTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Directory.CreateTempSubdirectory("ironhive-parse-").FullName;
    private readonly string _previous = Directory.GetCurrentDirectory();
    private readonly ScopedEnv _env = new(
        ("IRONHIVE_UPDATE_CHECK", "false"), ("OPENAI_API_KEY", string.Empty), ("ANTHROPIC_API_KEY", string.Empty),
        ("GOOGLE_API_KEY", string.Empty), ("GPUSTACK_ENDPOINT", string.Empty), ("OPENAI_COMPATIBLE_ENDPOINT", string.Empty),
        ("LMSUPPLY_ENABLED", string.Empty));

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previous);
        Directory.Delete(_folder, recursive: true);
        _env.Dispose();
    }

    [Theory]
    [InlineData("--no-such-flag", "-p", "hi")]
    [InlineData("sessions", "list", "--no-such-flag")]
    [InlineData("run", "hi", "--permisions-file", "rules.json")]
    public async Task AnUndeclaredOption_IsRefused_WithExitCodeOne(params string[] args)
    {
        var (code, stdout, stderr) = await RunAsync(args);

        code.Should().Be(1);
        stdout.Should().BeEmpty("text output has no failure object");
        stderr.Should().Contain("Unknown option");
    }

    [Theory]
    [InlineData("-o", "jsonl")]
    [InlineData("--output=jsonl")]
    [InlineData("-o:jsonl")]
    public async Task UnderJsonl_TheRefusal_IsOneErrorObjectOnStdout(params string[] format)
    {
        var (code, stdout, _) = await RunAsync([.. format, "-p", "hi", "--no-such-flag"]);

        code.Should().Be(1);
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.Should().ContainSingle();
        using var line = JsonDocument.Parse(lines[0]);
        line.RootElement.GetProperty("type").GetString().Should().Be("error");
        line.RootElement.GetProperty("error").GetString().Should().Contain("no-such-flag");
        line.RootElement.GetProperty("error_kind").GetString().Should().Be("run");
        line.RootElement.GetProperty("stop_reason").GetString().Should().Be("error");
    }

    [Theory]
    [InlineData("-o", "json", "-p", "hi", "--no-such-flag")]
    [InlineData("run", "--json", "hi", "--no-such-flag")]
    public async Task UnderJson_TheRefusal_IsTheFailureDocument(params string[] args)
    {
        var (code, stdout, _) = await RunAsync(args);

        code.Should().Be(1);
        using var document = JsonDocument.Parse(stdout);
        document.RootElement.GetProperty("stop_reason").GetString().Should().Be("error");
        document.RootElement.GetProperty("error").GetString().Should().Contain("no-such-flag");
    }

    // A settings validation failure is a command-line failure too: exit code 1 (Spectre's own code was -1), the format's
    // failure object under a machine format.
    [Theory]
    [InlineData("run", "--max-iterations", "0", "hi")]
    [InlineData("run", "--json", "--max-iterations", "0", "hi")]
    public async Task AValidationFailure_EndsWithExitCodeOne(params string[] args)
    {
        var (code, stdout, stderr) = await RunAsync(args);

        code.Should().Be(1);
        (stdout + stderr).Should().Contain("--max-iterations must be a positive number.");
    }

    // An exception that escaped a command is reported with its own message (no "Error:" prefix in the object) and the
    // error_kind a run's error of that type gets.
    [Fact]
    public void AnEscapedProviderFailure_IsClassifiedAsTheProvider()
    {
        using var stdout = new StringWriter();

        var code = CommandLineFailure.Report(new HttpRequestException("connection refused"), ["run", "--json", "hi"], stdout, TextWriter.Null);

        code.Should().Be(1);
        using var document = JsonDocument.Parse(stdout.ToString());
        document.RootElement.GetProperty("error").GetString().Should().Be("connection refused");
        document.RootElement.GetProperty("error_kind").GetString().Should().Be("provider");
    }

    // The options a host passes to keep a one-shot run off the working folder's configuration parse for -p as they do for run.
    // The working folder names a provider that cannot be used, so the command stops at startup instead of reaching a model.
    [Theory]
    [InlineData("-o", "jsonl", "-p", "hi")]
    [InlineData("run", "--json", "hi")]
    public async Task TheWorkspaceOptions_ParseForBothOneShotForms(params string[] args)
    {
        var rules = Path.Combine(_folder, "rules.json");
        Directory.CreateDirectory(Path.Combine(_folder, ".ironhive"));
        File.WriteAllText(
            Path.Combine(_folder, ".ironhive", "config.yaml"),
            "providers:\n  - id: gw\n    wire: Anthropic\n    baseUrl: https://gw.example.com\n");
        var (code, stdout, stderr) = await RunAsync([.. args, "--no-workspace-config", "--permissions-file", rules, "--plugins-file", rules]);

        code.Should().Be(1, "the unusable provider stops the run");
        stdout.Should().BeEmpty("the command line did not fail");
        stderr.Should().NotContain("Unknown option");
    }

    [Theory]
    [InlineData(new[] { "-p", "hi" }, OneShotFormat.Text)]
    [InlineData(new[] { "-o", "jsonl", "-p", "hi" }, OneShotFormat.Jsonl)]
    [InlineData(new[] { "--output", "JSON" }, OneShotFormat.Json)]
    [InlineData(new[] { "-o=json" }, OneShotFormat.Json)]
    [InlineData(new[] { "--output:jsonl" }, OneShotFormat.Jsonl)]
    [InlineData(new[] { "run", "--json", "hi" }, OneShotFormat.Json)]
    [InlineData(new[] { "run", "hi" }, OneShotFormat.Text)]
    public void TheRequestedFormat_IsReadFromTheRawArguments(string[] args, OneShotFormat expected)
    {
        OneShotWire.Requested(args).Should().Be(expected);
    }

    [Fact]
    public void AServerRun_HasNoOneShotFormat()
    {
        OneShotWire.Requested(["run", "--server", "--json"]).Should().BeNull();
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--prompt=hi")]
    [InlineData("--timeout=5")]
    [InlineData("--auto-commit")]
    public async Task AServerRun_RefusesAnOptionThatDoesNotApply(string option)
    {
        var (code, _, stderr) = await RunAsync(["run", "--server", option]);

        code.Should().Be(1);
        stderr.Should().Contain("do not apply to --server");
    }

    private async Task<(int Code, string Stdout, string Stderr)> RunAsync(string[] args)
    {
        Directory.SetCurrentDirectory(_folder);
        var services = new ServiceCollection();
        services.AddIronHiveServices(ApprovedFolder.Policy(_folder));
        var app = new CommandApp<DefaultCommand>(new TypeRegistrar(services));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        app.Configure(config => CliApp.Configure(config, "0.0.0-test", args, stdout, stderr));

        var code = await app.RunAsync(args, Ct);
        return (code, stdout.ToString(), stderr.ToString());
    }
}
