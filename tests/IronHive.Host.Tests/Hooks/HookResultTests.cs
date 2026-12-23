using AwesomeAssertions;
using IronHive.Cli.Hooks;

namespace IronHive.Host.Tests.Hooks;

/// <summary>What an exit code and an output mean at each event.</summary>
public sealed class HookResultTests
{
    private static HookResult Read(HookEvent at, string output, int exitCode = 0, string error = "", bool strict = false) =>
        HookResult.Read(at, exitCode, output, error, strict);

    [Theory]
    [InlineData("SessionStart", "today is a holiday")]
    [InlineData("UserPromptSubmit", "today is a holiday")]
    [InlineData("PreToolUse", null)]
    [InlineData("PostToolUse", null)]
    [InlineData("Stop", null)]
    public void PlainOutput_IsContext_OnlyWhereAPromptIsMade(string at, string? context) =>
        Read(Enum.Parse<HookEvent>(at), " today is a holiday\n").Should().Be(new HookResult { Context = context });

    [Fact]
    public void ExitCode2_BlocksWithWhatWasPrintedOnStderr()
    {
        Read(HookEvent.PreToolUse, "", 2, "no force push\n").Block.Should().Be("no force push");
        Read(HookEvent.PreToolUse, "", 2).Block.Should().NotBeNullOrEmpty();
        Read(HookEvent.PreToolUse, "{ broken }", 2, "no").Should().Be(new HookResult { Block = "no" });
    }

    [Theory]
    [InlineData("""{"decision": "block", "decision": "approve"}""")]
    [InlineData("""{"systemMessage": "\ud800"}""")]
    public void AnAnswerThatCannotBeRead_IsAFailure_ButExitCode2StillBlocks(string output)
    {
        Read(HookEvent.PreToolUse, output).Failure.Should().Contain("not valid JSON");
        Read(HookEvent.PreToolUse, output, 2, "no").Should().Be(new HookResult { Block = "no" });
    }

    [Fact]
    public void AnAnswerCutOff_IsAFailure_NotAnAnswerWithoutAVerdict()
    {
        HookResult.Read(HookEvent.PostToolUse, 0, """{"hookSpecificOutput": {"updatedToolOutput": "redac""", "", strict: false, cut: true)
            .Failure.Should().Contain("too long");
        HookResult.Read(HookEvent.PreToolUse, 2, "{ long", "no", strict: false, cut: true).Block.Should().Be("no");
    }

    [Fact]
    public void AnotherExitCode_IsAFailure_NotAVerdict()
    {
        var result = Read(HookEvent.PreToolUse, "", 1, "not found");

        result.Block.Should().BeNull();
        result.Failure.Should().Contain("exit code 1").And.Contain("not found");
    }

    [Fact]
    public void AnotherExitCode_WithAReadableVerdict_GivesTheVerdict_UnlessTheHookIsStrict()
    {
        const string Deny = """{"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny", "permissionDecisionReason": "no"}}""";

        Read(HookEvent.PreToolUse, Deny, 1).Block.Should().Be("no");
        Read(HookEvent.PreToolUse, Deny, 1, strict: true).Failure.Should().NotBeNull();
    }

    [Theory]
    [InlineData("deny", "why", null)]
    [InlineData("ask", null, "why")]
    [InlineData("defer", null, "why")]
    [InlineData("allow", null, null)]
    public void APermissionDecision_CanOnlyMakeTheRulesStricter(string decision, string? block, string? ask)
    {
        var result = Read(HookEvent.PreToolUse,
            $$$"""{"hookSpecificOutput": {"permissionDecision": "{{{decision}}}", "permissionDecisionReason": "why"}}""");

        result.Should().Be(new HookResult { Block = block, Ask = ask });
    }

    [Fact]
    public void TheFields_AreRead()
    {
        var result = Read(HookEvent.PostToolUse, """
            {"decision": "block", "reason": "lint failed", "systemMessage": "ran lint", "continue": false, "stopReason": "enough",
             "hookSpecificOutput": {"hookEventName": "PostToolUse", "additionalContext": "see lint.log", "updatedToolOutput": {"a": 1}}}
            """);

        result.Block.Should().Be("lint failed");
        result.Message.Should().Be("ran lint");
        result.EndTurn.Should().Be("enough");
        result.Context.Should().Be("see lint.log");
        result.UpdatedOutput!.ToJsonString().Should().Be("""{"a":1}""");
    }

    [Theory]
    [InlineData("""{"decision": "maybe"}""")]
    [InlineData("""{"hookSpecificOutput": {"permissionDecision": "yes"}}""")]
    [InlineData("""{"hookSpecificOutput": {"hookEventName": "Stop"}}""")]
    [InlineData("""{"hookSpecificOutput": {"updatedInput": "x"}}""")]
    [InlineData("""{"decision": "block", }}""")]
    public void AnUnreadableVerdict_IsAFailure(string output) =>
        Read(HookEvent.PreToolUse, output).Failure.Should().NotBeNull();

    [Fact]
    public void JsonThatIsNotAVerdict_IsText() =>
        Read(HookEvent.SessionStart, """{"branch": "main"}""").Context.Should().Be("""{"branch": "main"}""");

    [Fact]
    public void ALongText_IsCut_AndSaysSo() =>
        Read(HookEvent.SessionStart, new string('x', HookResult.MaxText + 1)).Context.Should().EndWith($"(cut at {HookResult.MaxText} of {HookResult.MaxText + 1} characters)");
}
