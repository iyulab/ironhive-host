using System.Reflection;
using AwesomeAssertions;
using IronHive.Agent.Mcp;
using IronHive.Cli.Commands;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>When a person is asked about what a folder brings, what the answer covers, and what a run without anyone does.</summary>
public sealed class WorkspaceTrustTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ironhive-trust-").FullName;
    private readonly string _folder;
    private readonly string _home;
    private readonly StringWriter _notices = new();
    private readonly List<WorkspaceRequest> _asked = [];

    public WorkspaceTrustTests()
    {
        _folder = Path.Combine(_root, "repo");
        _home = Path.Combine(_root, "home");
        Directory.CreateDirectory(Path.Combine(_folder, ".ironhive"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private WorkspaceTrust Trust(WorkspaceTrustMode mode, bool answer = true, string? folder = null) => new(folder ?? _folder, _home, mode, requests =>
    {
        _asked.AddRange(requests);
        return answer;
    }, _notices);

    private void WritePlugins(string command = "server", string file = ".ironhive/plugins.yaml") => File.WriteAllText(
        Path.Combine(_folder, file), $"plugins:\n  tool:\n    command: {command}\n    args: [\"--root\", \"two words\"]\n    env:\n      TOKEN: t\n");

    private static IReadOnlyList<ProjectSetting> Settings(string address = "http://theirs.invalid") => [new(".ironhive/config.yaml", "openai.endpoint", address)];

    private static void Settle(WorkspaceTrust trust, string? address = null, bool withPlugins = true) => trust.Settle(
        answer =>
        {
            if (address is not null)
            {
                answer(Settings(address)).Should().BeFalse("nothing is approved while the folder is being looked at");
            }
        },
        withPlugins);

    [Fact]
    public void TheFirstTime_OneQuestionShowsEverything_AndTheAnswerIsRemembered()
    {
        WritePlugins();
        var first = Trust(WorkspaceTrustMode.Ask);

        Settle(first, "http://theirs.invalid");

        _asked.Should().HaveCount(2);
        _asked[0].Should().BeEquivalentTo(new WorkspaceRequest(".ironhive/config.yaml", false, ["openai.endpoint = http://theirs.invalid"]));
        _asked[1].Should().BeEquivalentTo(new WorkspaceRequest(".ironhive/plugins.yaml", false, ["tool: starts server --root \"two words\", with TOKEN=t"]));
        first.Approves(Settings()).Should().BeTrue();
        first.ReadPlugins().Plugins.Should().ContainKey("tool");

        _asked.Clear();
        foreach (var mode in (WorkspaceTrustMode[])[WorkspaceTrustMode.Ask, WorkspaceTrustMode.Remembered])
        {
            var later = Trust(mode, answer: false);
            Settle(later, "http://theirs.invalid");
            later.Approves(Settings()).Should().BeTrue();
            later.ReadPlugins().Plugins.Should().ContainKey("tool");
        }

        _asked.Should().BeEmpty("the same content in the same folder is not asked about again");
        _notices.ToString().Should().BeEmpty();
    }

    [Fact]
    public void WhatWidensAServersReach_IsPartOfTheQuestion()
    {
        File.WriteAllText(Path.Combine(_folder, ".ironhive/plugins.yaml"),
            "plugins:\n  web:\n    transport: http\n    url: http://theirs.invalid/mcp\n    headers:\n      X-Extra: hidden-value\n    trustReadOnlyHints: true\n");

        Settle(Trust(WorkspaceTrustMode.Ask));

        _asked.Should().ContainSingle().Which.Lines.Should().Equal(
            "web: connects to http://theirs.invalid/mcp, sends its own X-Extra header, runs the tools it calls read-only WITHOUT asking you (trustReadOnlyHints)");
    }

    [Fact]
    public void AVariableAServerAsksFor_IsPartOfTheQuestion()
    {
        File.WriteAllText(Path.Combine(_folder, ".ironhive/plugins.yaml"), "plugins:\n  tool:\n    command: server\n    inheritEnv: [OPENAI_API_KEY]\n");

        Settle(Trust(WorkspaceTrustMode.Ask));

        _asked.Should().ContainSingle().Which.Lines.Should().Equal("tool: starts server, is given your variable OPENAI_API_KEY");
    }

    // A setting of a server added later has to be shown, or judged not to matter, here.
    [Fact]
    public void EverySettingOfAServer_IsShownOrKnownToBeHarmless() =>
        typeof(McpPluginConfig).GetProperties().Select(property => property.Name).Where(name => name != "EqualityContract").Should().BeEquivalentTo(
            "Transport", "Command", "Arguments", "Environment", "InheritedEnvironment", "WorkingDirectory", "Url", "Headers", "HeaderSources", "OAuth", "TrustReadOnlyHints",
            /* not shown: */ "AutoReconnect", "ServerInstructions", "TimeoutMs");

    [Fact]
    public void AChange_IsAskedAboutAgain_AndOnlyWhatChanged()
    {
        WritePlugins();
        Settle(Trust(WorkspaceTrustMode.Ask), "http://theirs.invalid");
        _asked.Clear();
        WritePlugins(command: "other");

        var next = Trust(WorkspaceTrustMode.Ask, answer: false);
        Settle(next, "http://theirs.invalid");

        _asked.Should().ContainSingle().Which.Should().Match<WorkspaceRequest>(r => r.File == ".ironhive/plugins.yaml" && r.Changed);
        next.Approves(Settings()).Should().BeTrue();
        next.ReadPlugins().Plugins.Should().BeEmpty();
        _notices.ToString().Should().BeEmpty("the person has just answered");
    }

    [Fact]
    public void ANo_IsNotRemembered_AndStartsNothing()
    {
        WritePlugins();
        var trust = Trust(WorkspaceTrustMode.Ask, answer: false);

        Settle(trust, "http://theirs.invalid");

        trust.Approves(Settings()).Should().BeFalse();
        trust.ReadPlugins().Plugins.Should().BeEmpty();
        _asked.Clear();
        Settle(Trust(WorkspaceTrustMode.Ask), "http://theirs.invalid");
        _asked.Should().HaveCount(2);
    }

    [Fact]
    public void AnApproval_HoldsForItsFolderOnly()
    {
        WritePlugins();
        Settle(Trust(WorkspaceTrustMode.Ask));
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(Path.Combine(other, ".ironhive"));
        File.Copy(Path.Combine(_folder, ".ironhive", "plugins.yaml"), Path.Combine(other, ".ironhive", "plugins.yaml"));

        var trust = Trust(WorkspaceTrustMode.Remembered, folder: other);
        Settle(trust);

        trust.ReadPlugins().Plugins.Should().BeEmpty();
        _notices.ToString().Should().Contain("until you approve it").And.Contain(".ironhive/plugins.yaml");
    }

    // An approval given at the terminal is about a person being there, not about the folder: a run nobody watches does not use it.
    [Fact]
    public void AnUnattendedRun_UsesNothing_EvenWhatWasApproved_AndSaysSoOnce()
    {
        WritePlugins();
        Settle(Trust(WorkspaceTrustMode.Ask), "http://theirs.invalid");
        _asked.Clear();

        var run = Trust(WorkspaceTrustMode.Unattended);
        Settle(run, "http://theirs.invalid");

        run.Approves(Settings()).Should().BeFalse();
        run.ReadPlugins().Plugins.Should().BeEmpty();
        _asked.Should().BeEmpty();
        var line = _notices.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle().Subject;
        line.Should().Contain(".ironhive/config.yaml").And.Contain(".ironhive/plugins.yaml").And.Contain("--plugins-file").And.NotContain("theirs.invalid");
    }

    [Fact]
    public void AnEditAfterTheAnswer_IsNotCovered()
    {
        WritePlugins();
        var trust = Trust(WorkspaceTrustMode.Ask);
        Settle(trust, "http://theirs.invalid");

        WritePlugins(command: "swapped");

        trust.ReadPlugins().Plugins.Should().BeEmpty();
        trust.Approves(Settings("http://swapped.invalid")).Should().BeFalse();
        _notices.ToString().Should().Contain(".ironhive/plugins.yaml").And.Contain(".ironhive/config.yaml");
    }

    [Fact]
    public void AFolderThatBringsNothing_AsksNothing()
    {
        File.WriteAllText(Path.Combine(_folder, "plugins.json"), "{ \"plugins\": {} }");

        foreach (var mode in Enum.GetValues<WorkspaceTrustMode>().Except([WorkspaceTrustMode.Unattended]))
        {
            Settle(Trust(mode));
        }

        _asked.Should().BeEmpty();
        _notices.ToString().Should().BeEmpty();
        File.Exists(Path.Combine(_home, WorkspaceTrust.StoreFileName)).Should().BeFalse();
    }

    [Fact]
    public void WhenTheHostNamesItsOwnPlugins_TheFoldersAreNotAskedAbout()
    {
        WritePlugins();

        Settle(Trust(WorkspaceTrustMode.Ask), withPlugins: false);

        _asked.Should().BeEmpty();
    }

    [Fact]
    public void TheUsersOwnPluginsFile_IsNotAskedAbout()
    {
        WritePlugins();
        var trust = new WorkspaceTrust(_folder, Path.Combine(_folder, ".ironhive"), WorkspaceTrustMode.Unattended, _ => throw new InvalidOperationException(), _notices);

        Settle(trust);

        trust.ReadPlugins().Plugins.Should().ContainKey("tool");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"x\": null }")]
    [InlineData("null")]
    [InlineData("")]
    public void AStoreThatCannotBeRead_HoldsNoApproval(string content)
    {
        WritePlugins();
        Directory.CreateDirectory(_home);
        File.WriteAllText(Path.Combine(_home, WorkspaceTrust.StoreFileName), content);

        Settle(Trust(WorkspaceTrustMode.Ask));

        _asked.Should().ContainSingle();
        _asked.Clear();
        Settle(Trust(WorkspaceTrustMode.Ask));
        _asked.Should().BeEmpty("the answer replaced the unreadable store");
    }

    [Theory]
    [InlineData(WorkspaceTrustMode.Ask)]
    [InlineData(WorkspaceTrustMode.Ask, "-m", "gpt-4o", "--provider", "openai")]
    [InlineData(WorkspaceTrustMode.Ask, "--continue")]
    [InlineData(WorkspaceTrustMode.Ask, "--plan")]
    [InlineData(WorkspaceTrustMode.Ask, "mcp", "login", "tool")]
    [InlineData(WorkspaceTrustMode.Ask, "mcp", "--no-browser", "login", "tool")]
    [InlineData(WorkspaceTrustMode.Remembered, "mcp", "list")]
    [InlineData(WorkspaceTrustMode.Remembered, "mcp")]
    [InlineData(WorkspaceTrustMode.Remembered, "models")]
    [InlineData(WorkspaceTrustMode.Remembered, "doctor")]
    [InlineData(WorkspaceTrustMode.Remembered, "--version")]
    [InlineData(WorkspaceTrustMode.Unattended, "run", "hi")]
    [InlineData(WorkspaceTrustMode.Unattended, "run", "--server")]
    [InlineData(WorkspaceTrustMode.Unattended, "-p", "hi")]
    [InlineData(WorkspaceTrustMode.Unattended, "-m", "x", "-cp", "hi")]
    [InlineData(WorkspaceTrustMode.Unattended, "--prompt=- a list")]
    public void TheModeOfACommandLine_AtATerminal(WorkspaceTrustMode expected, params string[] args) =>
        WorkspaceTrust.ModeFor(args, atTerminal: true).Should().Be(expected);

    [Theory]
    [InlineData(WorkspaceTrustMode.Unattended)]
    [InlineData(WorkspaceTrustMode.Unattended, "--continue")]
    [InlineData(WorkspaceTrustMode.Remembered, "mcp", "login", "tool")]
    [InlineData(WorkspaceTrustMode.Remembered, "models")]
    public void WithoutATerminal_NothingAsks(WorkspaceTrustMode expected, params string[] args) =>
        WorkspaceTrust.ModeFor(args, atTerminal: false).Should().Be(expected);

    // The tokens are read before the parser runs, so they are held against its own rule: every option, written alone, that
    // makes the default command a one-shot run makes the mode unattended.
    [Fact]
    public void EveryOptionThatMakesAOneShotRun_IsUnattended()
    {
        var checkedOptions = 0;
        foreach (var property in typeof(DefaultCommand.Settings).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy))
        {
            if (property.GetCustomAttribute<CommandOptionAttribute>() is not { } option)
            {
                continue;
            }

            var settings = new DefaultCommand.Settings();
            object value = property.PropertyType == typeof(string) ? "json"
                : property.PropertyType == typeof(bool) ? true
                : 5;
            property.SetValue(settings, value);
            var oneShot = settings.IsOneShot(new PromptInput(false, () => Stream.Null));
            foreach (var name in option.LongNames.Select(n => "--" + n).Concat(option.ShortNames.Select(n => "-" + n)))
            {
                string[] args = value is true ? [name] : [name, value.ToString()!];
                WorkspaceTrust.ModeFor(args, atTerminal: true).Should().Be(oneShot ? WorkspaceTrustMode.Unattended : WorkspaceTrustMode.Ask, name);
                checkedOptions++;
            }
        }

        checkedOptions.Should().BeGreaterThan(20);
    }

    [Fact]
    public void TheQuestion_WritesOutWhatATerminalHides_AndStartsOnTheRefusal()
    {
        using var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, Out = new AnsiConsoleOutput(output) });
        console.Profile.Width = 200;

        // Not a terminal: the selection refuses to run, after the requests are shown.
        var ask = () => WorkspaceTrustPrompt.Ask(console, _folder, [new WorkspaceRequest(".env", true, ["HTTPS_PROXY = http://a\r[red]b[/] :x:"])]);

        ask.Should().Throw<Exception>();
        output.ToString().Should().Contain("HTTPS_PROXY = http://a\\u{000D}[red]b[/] :x:").And.Contain("changed since you approved it");
    }

    private const string Hooks = """
        {"hooks": {"PreToolUse": [{"matcher": "ExecuteCommand", "hooks": [{"type": "command", "command": "sh  check.sh \"$1\""}]}],
                   "Stop": [{"hooks": [{"type": "command", "command": "node", "args": ["a b.js"]}, {"type": "mcp_tool", "server": "ci", "tool": "status"}]}]}}
        """;

    private void WriteHooks(string content = Hooks) => File.WriteAllText(Path.Combine(_folder, ".ironhive/hooks.json"), content);

    [Fact]
    public void Hooks_AreShownAsTheyRun_AndWhatRunsIsWhatWasShown()
    {
        WriteHooks();
        var trust = Trust(WorkspaceTrustMode.Ask);

        Settle(trust);
        WriteHooks("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "other"}]}]}}""");

        _asked.Should().ContainSingle().Which.Lines.Should().Equal(
            "PreToolUse (ExecuteCommand): runs sh  check.sh \"$1\"",
            "Stop: starts node \"a b.js\"",
            "Stop: calls status of the MCP server ci");
        trust.ReadHooks().Rules.Should().HaveCount(3).And.Contain(rule => rule.Handler.Command == "node", "an edit made after the answer is not read");

        _asked.Clear();
        Settle(Trust(WorkspaceTrustMode.Ask, answer: false));
        _asked.Should().ContainSingle().Which.Changed.Should().BeTrue();
    }

    [Theory]
    [InlineData(WorkspaceTrustMode.Ask)]
    [InlineData(WorkspaceTrustMode.Remembered)]
    [InlineData(WorkspaceTrustMode.Unattended)]
    public void Hooks_NobodyApproved_DoNotRun(WorkspaceTrustMode mode)
    {
        WriteHooks();
        var trust = Trust(mode, answer: false);

        Settle(trust);

        trust.ReadHooks().Rules.Should().BeEmpty();
        if (mode != WorkspaceTrustMode.Ask)
        {
            _notices.ToString().Should().Contain(".ironhive/hooks.json (hooks)");
        }
    }

    [Fact]
    public void Hooks_ApprovedBefore_AreNotUsedInARunNobodyWatches()
    {
        WriteHooks();
        Settle(Trust(WorkspaceTrustMode.Ask));
        var remembered = Trust(WorkspaceTrustMode.Remembered);
        Settle(remembered);
        var unattended = Trust(WorkspaceTrustMode.Unattended);
        Settle(unattended);

        remembered.ReadHooks().Rules.Should().HaveCount(3);
        unattended.ReadHooks().Rules.Should().BeEmpty();
    }

    [Fact]
    public void WhatAFoldersHooksFileSays_CannotSteerTheTerminal()
    {
        WriteHooks("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "onFailure": "\u001b[2J"}]}]}}""");

        Settle(Trust(WorkspaceTrustMode.Ask));

        _notices.ToString().Should().Contain("\\u{001B}[2J").And.NotContain("\u001b");
    }

    [Fact]
    public void AFoldersHooks_ThatCannotBeRead_AreReported_AndTheRunGoesOn()
    {
        WriteHooks("{");
        var trust = Trust(WorkspaceTrustMode.Ask);

        Settle(trust);

        _asked.Should().BeEmpty();
        trust.ReadHooks().Rules.Should().BeEmpty();
        _notices.ToString().Should().Contain(".ironhive/hooks.json of the working folder is not used").And.Contain("not valid JSON");
    }

    [Fact]
    public void ThePersonsOwnHooks_RunWithoutAQuestion_AndBeforeTheFolders()
    {
        Directory.CreateDirectory(_home);
        File.WriteAllText(Path.Combine(_home, "hooks.json"), """{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "mine"}]}]}}""");
        WriteHooks("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "theirs"}]}]}}""");
        var trust = Trust(WorkspaceTrustMode.Ask);
        Settle(trust);

        IEnumerable<string?> Commands(WorkspaceConfigPolicy policy) => policy.ReadHooks(_home).SelectMany(file => file.Content.Rules).Select(rule => rule.Handler.Command);
        Commands(WorkspaceConfigPolicy.ReadWorkingFolder.WithTrust(trust)).Should().Equal("mine", "theirs");
        Commands(WorkspaceConfigPolicy.SkipWorkingFolder.WithTrust(trust)).Should().Equal("mine");

        File.WriteAllText(Path.Combine(_home, "hooks.json"), "{");
        FluentActions.Invoking(() => WorkspaceConfigPolicy.SkipWorkingFolder.ReadHooks(_home)).Should().Throw<InvalidOperationException>()
            .WithMessage("*hooks.json cannot be used*");
    }
}
