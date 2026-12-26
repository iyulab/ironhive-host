using AwesomeAssertions;
using IronHive.Agent.Mode;
using IronHive.Agent.Permissions;
using IronHive.Cli.Services;
using Spectre.Console;

namespace IronHive.Host.Tests.Infrastructure;

/// <summary>A person approves what they were shown: nothing may be left out of it without saying so.</summary>
public sealed class ApprovalArgumentsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("approval-args").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private (List<string> Lines, bool Cut) Shown(string tool, bool whole, params (string Key, object? Value)[] arguments)
    {
        var (sections, cut) = ApprovalArguments.Describe(tool, arguments.ToDictionary(a => a.Key, a => a.Value), _dir, whole);
        var lines = sections.SelectMany(s => s.Lines.Select(l => l.Kind switch
        {
            ApprovalArguments.LineKind.Removed => "- ",
            ApprovalArguments.LineKind.Added => "+ ",
            ApprovalArguments.LineKind.Note => "# ",
            _ => "  ",
        } + l.Text).Prepend($"[{s.Title}]")).ToList();
        return (lines, cut);
    }

    [Fact]
    public void A_command_is_shown_to_its_end_on_its_own_lines()
    {
        var command = "echo " + new string('a', 200) + " &&\nrm -rf build";

        var (lines, cut) = Shown("ExecuteCommand", false, ("command", command));

        lines.Should().Equal("[command]", "  echo " + new string('a', 200) + " &&", "  rm -rf build");
        cut.Should().BeFalse();
    }

    [Fact]
    public void An_edit_is_shown_as_the_lines_that_change()
    {
        var (lines, _) = Shown("EditFile", false, ("path", "a.cs"), ("oldText", "one\ntwo\nthree"), ("newText", "one\n2\nthree"));

        lines.Should().Equal("[path]", "  a.cs", "[change]", "  one", "- two", "+ 2", "  three");
    }

    [Fact]
    public void A_write_is_compared_with_the_file_there_now()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "1\r\n2\r\n3\r\n4\r\n5\r\n6\r\n");

        var (lines, _) = Shown("WriteFile", false, ("path", "a.txt"), ("content", "1\n2\n3\n4\nfive\n6\n"));

        lines.Should().Equal("[path]", "  a.txt", "[change to the existing file]", "# (2 unchanged lines)", "  3", "  4", "- 5", "+ five", "  6", "  ");
    }

    [Fact]
    public void A_write_that_deletes_the_rest_of_a_file_shows_what_goes()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "keep\nlost 1\nlost 2");

        Shown("WriteFile", false, ("path", "a.txt"), ("content", "keep")).Lines.Should().Contain(["- lost 1", "- lost 2"]);
    }

    [Fact]
    public void A_new_file_and_an_append_say_so()
    {
        Shown("WriteFile", false, ("path", "new.txt"), ("content", "x")).Lines.Should().EndWith(["[new file]", "+ x"]);
        Shown("WriteFile", false, ("path", "new.txt"), ("content", "x"), ("append", true)).Lines
            .Should().EndWith(["[new file]", "+ x"]);
    }

    [Fact]
    public void Changes_in_several_places_of_a_large_file_are_all_shown()
    {
        var before = Enumerable.Range(1, 3_000).Select(i => $"line {i} of the file").ToArray();
        File.WriteAllLines(Path.Combine(_dir, "big.txt"), before);
        var after = before.ToArray();
        (after[0], after[1_500], after[^1]) = ("first", "middle", "last");

        var (lines, cut) = Shown("WriteFile", false, ("path", "big.txt"), ("content", string.Join('\n', after) + "\n"));

        cut.Should().BeFalse();
        lines.Where(line => line[0] is '-' or '+').Should().Equal(
            "- line 1 of the file", "+ first", "- line 1501 of the file", "+ middle", "- line 3000 of the file", "+ last");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_lines_shown_turn_the_old_file_into_the_new_one(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 60; round++)
        {
            string[] Some() => [.. Enumerable.Range(0, random.Next(1, 14)).Select(_ => ((char)('a' + random.Next(4))).ToString())];
            string[] before = [.. Some(), "z"], after = [.. Some(), "z"];
            if (before.SequenceEqual(after))
            {
                continue;
            }

            File.WriteAllText(Path.Combine(_dir, "r.txt"), string.Join('\n', before));
            var lines = Shown("WriteFile", true, ("path", "r.txt"), ("content", string.Join('\n', after))).Lines;
            var change = lines.SkipWhile(line => !line.StartsWith("[change", StringComparison.Ordinal)).Skip(1).ToList();

            // Stretches of unchanged lines are only counted, so both sides are compared with those lines left out.
            Side(change, '-', before).Should().BeTrue($"{string.Join('|', before)} -> {string.Join('|', after)}: {string.Join('|', change)}");
            Side(change, '+', after).Should().BeTrue($"{string.Join('|', before)} -> {string.Join('|', after)}: {string.Join('|', change)}");
        }

        static bool Side(List<string> change, char mark, string[] text)
        {
            var at = 0;
            foreach (var line in change)
            {
                if (line.Contains("unchanged lines", StringComparison.Ordinal))
                {
                    at += int.Parse(new string([.. line.Where(char.IsAsciiDigit)]), System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (line[0] == mark || line[0] == ' ')
                {
                    if (at >= text.Length || text[at++] != line[2..])
                    {
                        return false;
                    }
                }
            }

            return at == text.Length;
        }
    }

    [Fact]
    public void An_edit_of_part_of_a_line_shows_the_line_and_every_place_it_changes()
    {
        File.WriteAllText(Path.Combine(_dir, "a.md"), "# One\r\ntext\r\n# Two\r\n");

        Shown("EditFile", false, ("path", "a.md"), ("oldText", "# "), ("newText", ""), ("replaceAll", true)).Lines
            .Should().Equal("[path]", "  a.md", "[replaceAll]", "  True", "[change in 2 places]", "- # One", "+ One", "  text", "- # Two", "+ Two", "  ");
        Shown("EditFile", false, ("path", "a.md"), ("oldText", "# T"), ("newText", "T")).Lines
            .Should().EndWith(["[change]", "  # One", "  text", "- # Two", "+ Two", "  "]);
    }

    [Fact]
    public void An_edit_that_does_not_match_the_file_is_shown_as_it_was_asked()
    {
        File.WriteAllText(Path.Combine(_dir, "a.md"), "x x");

        Shown("EditFile", false, ("path", "a.md"), ("oldText", "x"), ("newText", "y")).Lines.Should().EndWith(["[change]", "- x", "+ y"]);
    }

    [Fact]
    public void An_append_after_a_last_line_without_a_break_shows_that_line_change()
    {
        File.WriteAllText(Path.Combine(_dir, "log.txt"), "one\ntwo");

        Shown("WriteFile", false, ("path", "log.txt"), ("content", " and more\nthree"), ("append", true)).Lines
            .Should().EndWith(["[added at the end of the file]", "  one", "- two", "+ two and more", "+ three"]);
    }

    [Fact]
    public void A_very_long_value_says_how_much_it_leaves_out_and_the_whole_can_be_shown()
    {
        var command = "start " + new string('x', 9_000) + " git push --force";

        var (lines, cut) = Shown("ExecuteCommand", false, ("command", command));
        cut.Should().BeTrue();
        lines[1].Should().StartWith("  start x");
        lines[2].Should().MatchRegex(@"^# \.\.\. [\d,]+ characters are not shown here \.\.\.$");
        lines[^1].Should().EndWith("git push --force");

        var (all, cutAgain) = Shown("ExecuteCommand", true, ("command", command));
        cutAgain.Should().BeFalse();
        all[1].Should().Be("  " + command);
    }

    [Theory]
    [InlineData("rm x\recho ok", "rm x\\u{000D}echo ok")]
    [InlineData("a\u001b[2K", "a\\u{001B}[2K")]
    [InlineData("a\u202Eb", "a\\u{202E}b")]
    [InlineData("a\u200Bb", "a\\u{200B}b")]
    [InlineData("a\U000E0041b", "a\\u{E0041}b")]
    [InlineData("evil\u200D.sh", "evil\\u{200D}.sh")]
    [InlineData("a\u3164b", "a\\u{3164}b")]
    [InlineData("a\U000E0100b", "a\\u{E0100}b")]
    [InlineData("tab\there 한글 👩‍💻", "tab\there 한글 👩‍💻")]
    public void Characters_a_terminal_acts_on_or_hides_are_written_out(string text, string shown) =>
        ApprovalArguments.Visible(text).Should().Be(shown);

    [Fact]
    public async Task The_whole_text_is_offered_first_when_something_was_cut_and_the_question_is_asked_again()
    {
        var asked = new List<IReadOnlyList<string>>();
        var console = new ConsoleApprovalService(() => true, false, () => _dir, (_, choices) =>
        {
            asked.Add(choices);
            return choices[0];
        });

        var result = await console.RequestApprovalAsync(new ApprovalRequest
        {
            ToolName = "ExecuteCommand",
            Arguments = new Dictionary<string, object?> { ["command"] = new string('x', 9_000) },
            RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?")
        }, TestContext.Current.CancellationToken);

        result.Approved.Should().BeTrue();
        asked.Should().HaveCount(2);
        asked[0][0].Should().Be("Show the whole text first");
        asked[1].Should().Equal(asked[0].Skip(1));
    }

    [Fact]
    public async Task Always_approving_one_command_does_not_approve_another()
    {
        var asked = 0;
        var console = new RememberingApprovalService(
            new ConsoleApprovalService(() => true, false, () => _dir, (_, choices) =>
            {
                asked++;
                return choices.Single(c => c.StartsWith("Yes, always", StringComparison.Ordinal));
            }),
            new ApprovalMemory(),
            request => BuiltInApprovalScopes.For(request, _dir));
        Task<ApprovalResult> Ask(string tool, string command) => console.RequestApprovalAsync(new ApprovalRequest
        {
            ToolName = tool,
            Arguments = new Dictionary<string, object?> { ["command"] = command },
            RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?")
        }, TestContext.Current.CancellationToken);

        await Ask("ExecuteCommand", "dotnet test");
        await Ask("ExecuteCommand", "dotnet test");
        asked.Should().Be(1);

        await Ask("ExecuteCommand", "dotnet test && git push");
        await Ask("ExecuteCommand", "git push");
        asked.Should().Be(3);
    }

    [Theory]
    [InlineData("command", "make", "cwd", "/elsewhere")]
    [InlineData("command", "git", "args", "[\"status\"]")]
    public void A_call_with_more_than_a_command_is_not_remembered(string key, string value, string other, string otherValue) =>
        BuiltInApprovalScopes.For(Command("execute_command", new() { [key] = value, [other] = otherValue }), _dir).Should().BeNull();

    [Fact]
    public void The_same_command_of_another_tool_is_another_answer()
    {
        string KeyOf(string tool, object? timeout = null) => BuiltInApprovalScopes.For(
            Command(tool, new() { ["command"] = "make", ["timeoutMs"] = timeout }), _dir)!.Items[0].Key;

        KeyOf("ExecuteCommand").Should().NotBe(KeyOf("execute_command"));
        KeyOf("ExecuteCommand", 5_000).Should().Be(KeyOf("ExecuteCommand"));
    }

    private static ApprovalRequest Command(string tool, Dictionary<string, object?> arguments) => new()
    {
        ToolName = tool,
        Arguments = arguments,
        RiskAssessment = RiskAssessment.Risky(RiskLevel.High, "Shell", "Run it?")
    };

    private async Task<string> Screen(ApprovalRequest request, int width = 100)
    {
        var written = new StringWriter();
        var ansi = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            // Or it turns ANSI back on where a CI service is detected.
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(written)
        });
        ansi.Profile.Width = width;
        ansi.Profile.Capabilities.Unicode = true;
        await new ConsoleApprovalService(() => true, false, () => _dir, (title, choices) =>
        {
            ansi.MarkupLine(title);
            return choices[0];
        }, ansi).RequestApprovalAsync(request, TestContext.Current.CancellationToken);
        return written.ToString();
    }

    private static ApprovalRequest Command(string command, string reason = "Shell", string prompt = "Run it?") => new()
    {
        ToolName = "ExecuteCommand",
        Arguments = new Dictionary<string, object?> { ["command"] = command },
        RiskAssessment = RiskAssessment.Risky(RiskLevel.High, reason, prompt)
    };

    [Fact]
    public async Task The_screen_shows_the_text_itself_and_not_an_emoji_for_it()
    {
        var screen = await Screen(Command("git push origin :x: [red]", "Shell command: git push origin :x:", "Run :x:?"));

        screen.Should().Contain("    git push origin :x: [red]").And.Contain("command: git push origin :x:").And.Contain("Run :x:?");
    }

    [Fact]
    public async Task Nothing_around_the_arguments_reaches_the_terminal_as_a_control_character()
    {
        var screen = await Screen(Command("ls", "Shell command: \u001b[2K\u202Els", "Run \u001b[2Kls?"));

        screen.Should().NotContain("\u001b").And.NotContain("\u202E").And.Contain("\\u{001B}[2K").And.Contain("Run \\u{001B}");
    }

    [Fact]
    public async Task A_line_that_wraps_stays_right_of_the_margin()
    {
        var screen = await Screen(Command("echo " + string.Join(' ', Enumerable.Repeat("word", 60))), width: 60);

        screen.ReplaceLineEndings("\n").Split('\n').Where(line => line.Contains("word word", StringComparison.Ordinal))
            .Should().HaveCountGreaterThan(3).And.OnlyContain(line => line.StartsWith("    ", StringComparison.Ordinal));
    }

    [Fact]
    public void Many_short_lines_are_cut_too()
    {
        var (lines, cut) = Shown("ExecuteCommand", false, ("command", "rm -rf x" + new string('\n', 3_000) + "echo ok"));

        cut.Should().BeTrue();
        lines.Should().HaveCountLessThan(200);
        lines[1].Should().Be("  rm -rf x");
        lines[^1].Should().Be("  echo ok");
    }

    [Fact]
    public void A_write_through_a_link_is_compared_with_the_file_it_changes()
    {
        var target = Path.Combine(_dir, "real.txt");
        File.WriteAllText(target, "lost");
        try
        {
            File.CreateSymbolicLink(Path.Combine(_dir, "link.txt"), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("symbolic links are not available here");
        }

        var lines = Shown("WriteFile", false, ("path", "link.txt"), ("content", "kept")).Lines;

        lines.Should().Contain(["- lost", "+ kept"]).And.Contain(line => line.Contains("real.txt, which the path links to", StringComparison.Ordinal));
    }

    [Fact]
    public void A_path_on_another_machine_is_not_opened_before_the_answer()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "UNC paths");

        Shown("WriteFile", false, ("path", @"\\192.0.2.1\share\x.txt"), ("content", "x")).Lines
            .Should().Contain(line => line.Contains("was not looked at", StringComparison.Ordinal));
    }
}
