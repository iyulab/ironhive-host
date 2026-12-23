using System.Text.Json.Nodes;
using AwesomeAssertions;
using IronHive.Cli.Plugins;

namespace IronHive.Host.Tests.Plugins;

public sealed class PluginVariablesTests
{
    private static readonly PluginManifest Manifest = PluginManifest.Parse((JsonObject)JsonNode.Parse("""
        { "name": "p", "userConfig": {
            "url": { "type": "string" },
            "tone": { "type": "string", "default": "plain" },
            "key": { "type": "string", "sensitive": true } } }
        """)!);

    private static PluginVariables With(Dictionary<string, string> values, Dictionary<string, string>? environment = null) =>
        new("/plugin", "/data", "/work", Manifest, values, (environment ?? []).GetValueOrDefault);

    [Theory]
    [InlineData("${URL:-${user_config.url}}/mcp", "http://mine/mcp")]
    [InlineData("${SET:-${user_config.url}}/mcp", "http://set/mcp")]
    [InlineData("${NONE:-}", "")]
    [InlineData("a ${CLAUDE_PLUGIN_ROOT}/x ${IRONHIVE_PLUGIN_ROOT}/y ${CLAUDE_PLUGIN_DATA} ${CLAUDE_PROJECT_DIR}", "a /plugin/x /plugin/y /data /work")]
    [InlineData("${user_config.tone}", "plain")]
    [InlineData("${not a name} $5 ${open", "${not a name} $5 ${open")]
    public void AServersDefinition_IsFilledFromTheUserAndTheEnvironment(string text, string expected)
    {
        var missing = new List<string>();

        With(new() { ["url"] = "http://mine" }, new() { ["SET"] = "http://set" }).FillWithEnvironment(text, missing).Should().Be(expected);

        missing.Should().BeEmpty();
    }

    [Fact]
    public void WhatHasNoValue_IsNamed()
    {
        var missing = new List<string>();

        With([]).FillWithEnvironment("${user_config.url} ${TOKEN} ${OTHER:-${user_config.key}}", missing);

        missing.Should().Equal("user_config.url", "TOKEN", "user_config.key");
    }

    [Fact]
    public void AValue_IsNotReadForMoreVariables()
    {
        With(new() { ["url"] = "${SECRET}" }, new() { ["SECRET"] = "s" }).FillWithEnvironment("${user_config.url}", []).Should().Be("${SECRET}");
    }

    [Fact]
    public void TheEnvironmentAHeaderIsMadeOf_IsReported()
    {
        var read = new List<string>();

        With([], new() { ["TOKEN"] = "t", ["UNUSED"] = "" }).FillWithEnvironment("Bearer ${TOKEN}${UNUSED:-}", [], read).Should().Be("Bearer t");

        read.Should().Equal("TOKEN");
    }

    [Fact]
    public void ASkillsText_NeverHoldsASensitiveValue_AndLeavesTheEnvironmentAlone()
    {
        var text = With(new() { ["key"] = "sk-1" }, new() { ["HOME"] = "/me" })
            .Fill("${user_config.key} ${HOME}", [], nativePaths: false, option => $"[{option.Key}]");

        text.Should().Be("[key] ${HOME}");
    }
}
