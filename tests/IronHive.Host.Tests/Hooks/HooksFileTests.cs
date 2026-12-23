using System.Text;
using AwesomeAssertions;
using IronHive.Cli.Hooks;

namespace IronHive.Host.Tests.Hooks;

/// <summary>What a hooks file declares, and that nothing in it is dropped in silence.</summary>
public sealed class HooksFileTests
{
    private static HooksFile Parse(string text) => HooksFile.Parse(Encoding.UTF8.GetBytes(text));

    private static string Group(string handler, string at = "PreToolUse") => $$$"""{"hooks": {"{{{at}}}": [{"hooks": [{{{handler}}}]}]}}""";

    [Fact]
    public void AFileInTheShapeOfClaudeCode_IsRead()
    {
        var file = Parse("""
            {
              // a comment, and a trailing comma
              "hooks": {
                "PreToolUse": [
                  { "matcher": "ExecuteCommand|WriteFile", "hooks": [
                    { "type": "command", "command": "./check.sh", "timeout": 5, "onFailure": "block" },
                    { "type": "command", "command": "node", "args": ["a b.js"] } ] } ],
                "Stop": [ { "matcher": "ignored", "hooks": [ { "type": "mcp_tool", "server": "ci", "tool": "status", "input": { "ref": "${cwd}" } } ] } ],
              }
            }
            """);

        file.Notes.Should().BeEmpty();
        file.Rules.Should().HaveCount(3);
        file.Rules[0].Handler.Should().BeEquivalentTo(new HookHandler { Command = "./check.sh", Timeout = TimeSpan.FromSeconds(5), BlocksOnFailure = true });
        file.Rules[1].Handler.Arguments.Should().Equal("a b.js");
        file.Rules[2].Matches([]).Should().BeTrue("a stop has nothing to match");
        file.Rules[2].Handler.Name.Should().Be("ci: status");
    }

    [Theory]
    [InlineData("", "ReadFile", true)]
    [InlineData("*", "ReadFile", true)]
    [InlineData("ReadFile", "ReadFile", true)]
    [InlineData("ReadFile", "ReadFiles", false)]
    [InlineData("readfile", "ReadFile", false)]
    [InlineData("WriteFile | ReadFile", "ReadFile", true)]
    [InlineData("WriteFile,ReadFile", "ReadFile", true)]
    [InlineData("^Read", "ReadFile", true)]
    [InlineData("mcp__git__.*", "mcp__git__push", true)]
    [InlineData("mcp__git__.*", "push", false)]
    public void AMatcher_IsAListOfNames_OrAPattern(string matcher, string name, bool matches) =>
        new HookRule(HookEvent.PreToolUse, matcher, new HookHandler()).Matches([name]).Should().Be(matches);

    [Fact]
    public void AToolIsKnownByAnyOfItsNames() =>
        new HookRule(HookEvent.PreToolUse, "push", new HookHandler()).Matches(["mcp__git__push", "push"]).Should().BeTrue();

    [Theory]
    [InlineData("""{"hooks": {"Stop": [], "Stop": []}}""")]
    [InlineData("""{"hooks": {"Stop": [{"matcher": "\ud800", "hooks": []}]}}""")]
    public void AFileThatNamesAFieldTwice_OrHoldsBrokenText_IsNotRead(string json) =>
        FluentActions.Invoking(() => Parse(json)).Should().Throw<FormatException>();

    [Theory]
    [InlineData("""{"disableAllHooks": true, "hooks": {}}""", "the file*disableAllHooks*")]
    [InlineData("""{"hooks": {"PreToolUse": [{"matchers": "ReadFile", "hooks": []}]}}""", "PreToolUse[0]*matchers*")]
    [InlineData("""{"hooks": {"PreToolUse": [{"hooks": [{"type": "command", "command": "x", "onfailure": "block"}]}]}}""", "PreToolUse[0].hooks[0]*onfailure*")]
    public void AFieldNobodyReads_IsSaid(string json, string note) =>
        Parse(json).Notes.Should().ContainSingle().Which.Should().Match(note);

    [Theory]
    [InlineData("""{"type": "prompt", "prompt": "ok?"}""", "PreToolUse", "*type prompt is not supported*", 0)]
    [InlineData("""{"type": "command", "command": "x", "if": "Bash(git *)"}""", "PreToolUse", "*\"if\" is not supported*", 0)]
    [InlineData("""{"type": "command", "command": "x", "async": true}""", "PostToolUse", "*does not run in the background*", 1)]
    [InlineData("""{"type": "command", "command": "x"}""", "SessionEnd", "*no hook runs at SessionEnd*", 0)]
    public void WhatIsNotSupported_IsSaid(string handler, string at, string note, int rules)
    {
        var file = Parse(Group(handler, at));

        file.Notes.Should().ContainSingle().Which.Should().Match(note);
        file.Rules.Should().HaveCount(rules);
    }

    [Theory]
    [InlineData("Bash", "ExecuteCommand")]
    [InlineData("Edit|Write", "EditFile")]
    public void AMatcherWithAToolNameOfClaudeCode_SaysItsCounterpart(string matcher, string counterpart) =>
        Parse($$$"""{"hooks": {"PreToolUse": [{"matcher": "{{{matcher}}}", "hooks": [{"type": "command", "command": "x"}]}]}}""")
            .Notes.Should().Contain(note => note.Contains(counterpart, StringComparison.Ordinal));

    [Fact]
    public void AMatcherThatNamesBoth_NeedsNoNote() =>
        Parse("""{"hooks": {"PreToolUse": [{"matcher": "Bash|ExecuteCommand", "hooks": [{"type": "command", "command": "x"}]}]}}""")
            .Notes.Should().BeEmpty();

    [Theory]
    [InlineData("{", "*not valid JSON*")]
    [InlineData("[]", "*object \"hooks\"*")]
    [InlineData("""{"PreToolUse": []}""", "*object \"hooks\"*")]
    [InlineData("""{"hooks": {"Stop": {}}}""", "*Stop must be a list*")]
    [InlineData("""{"hooks": {"Stop": [{"type": "command"}]}}""", "*list \"hooks\"*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command"}]}]}}""", "*needs \"command\"*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "timeout": 0}]}]}}""", "*timeout*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "timeout": "5"}]}]}}""", "*timeout*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "args": "y"}]}]}}""", "*args*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "shell": "fish"}]}]}}""", "*shell*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "command", "command": "x", "onFailure": "stop"}]}]}}""", "*onFailure*")]
    [InlineData("""{"hooks": {"Stop": [{"hooks": [{"type": "mcp_tool", "tool": "x"}]}]}}""", "*needs \"server\"*")]
    [InlineData("""{"hooks": {"PreToolUse": [{"matcher": "a(", "hooks": [{"type": "command", "command": "x"}]}]}}""", "*not a valid pattern*")]
    public void AFileThatDoesNotSayWhatToRun_IsRefused(string text, string message) =>
        FluentActions.Invoking(() => Parse(text)).Should().Throw<FormatException>().WithMessage(message);
}
