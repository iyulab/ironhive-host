using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using IronHive.Agent.Mcp;
using IronHive.Agent.Mode;
using IronHive.Cli.Hooks;
using NSubstitute;

namespace IronHive.Host.Tests.Hooks;

/// <summary>Hooks as real programs: what they get, how they are stopped, and what their failure means.</summary>
public sealed class HookRunnerTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HookFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static Task<HookVerdict> At(HookRunner hooks, HookEvent at, JsonObject? fields = null, params string[] names) =>
        hooks.RunAsync(at, names, fields ?? [], Ct);

    [Fact]
    public async Task ACommand_GetsTheEventOnItsInput_AndRunsInTheFolder()
    {
        var modes = Substitute.For<IModeManager>();
        modes.CurrentMode.Returns(AgentMode.Planning);
        var hooks = _folder.Runner(HookFolder.One(HookEvent.PreToolUse, "cat > got.json"), modes: modes);
        hooks.SessionId = "s1";

        await At(hooks, HookEvent.PreToolUse, new JsonObject { ["tool_input"] = new JsonObject { ["path"] = "한글.txt" } }, "ReadFile");

        var got = _folder.Json("got.json");
        got["hook_event_name"]!.GetValue<string>().Should().Be("PreToolUse");
        got["session_id"]!.GetValue<string>().Should().Be("s1");
        got["cwd"]!.GetValue<string>().Should().Be(_folder.Path);
        got["permission_mode"]!.GetValue<string>().Should().Be("plan");
        got["tool_input"]!["path"]!.GetValue<string>().Should().Be("한글.txt");
        _folder.Notices.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task ACommand_KnowsTheFolder_AndNotTheHiddenVariables()
    {
        const string Variable = "IRONHIVE_TEST_HOOK_SECRET";
        Environment.SetEnvironmentVariable(Variable, "s3cret");
        try
        {
            var hooks = _folder.Runner(
                HookFolder.One(HookEvent.SessionStart, $"[ -n \"$CLAUDE_PROJECT_DIR\" ] && [ \"$CLAUDE_PROJECT_DIR\" = \"$IRONHIVE_PROJECT_DIR\" ] && echo \"dir ok, secret=${Variable}.\""),
                removed: [Variable]);

            (await At(hooks, HookEvent.SessionStart, null, "startup")).Contexts.Should().Equal("dir ok, secret=.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }
    }

    [Fact]
    public async Task AProgramWithArguments_IsStartedWithoutAShell()
    {
        File.WriteAllText(_folder.File("say.sh"), "printf '%s|' \"$@\"\n");
        var hooks = _folder.Runner(
            HookFolder.One(HookEvent.SessionStart, "git", fields: """
                "args": ["-c", "alias.say=!sh \"${CLAUDE_PROJECT_DIR}/say.sh\"", "say", "$HOME; two words"]
                """));

        (await At(hooks, HookEvent.SessionStart, null, "startup")).Contexts.Should().Equal("$HOME; two words|");
    }

    [Fact]
    public async Task PowerShell_ReadsAndWritesUtf8_AndKeepsTheExitCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "PowerShell is only certain to be there on Windows.");
        var hooks = _folder.Runner(HookEvent.UserPromptSubmit,
            "$in = [Console]::In.ReadToEnd() | ConvertFrom-Json; if ($in.prompt -ne '가나다') { cmd /c exit 7 } else { Write-Output \"받음 $($in.prompt)\" }",
            fields: "\"shell\": \"powershell\"");

        (await At(hooks, HookEvent.UserPromptSubmit, new JsonObject { ["prompt"] = "가나다" })).Contexts.Should().Equal("받음 가나다");
        await At(hooks, HookEvent.UserPromptSubmit, new JsonObject { ["prompt"] = "x" });
        _folder.Notices.ToString().Should().Contain("exit code 7");
    }

    [Fact]
    public async Task AHookThatNeverReadsItsInput_AndOneThatPrintsALot_DoNotHoldTheTurn()
    {
        var hooks = _folder.Runner(HookEvent.PostToolUse, "head -c 3000000 /dev/zero | tr '\\0' 'x'; echo done > done.txt");
        var clock = Stopwatch.StartNew();

        await At(hooks, HookEvent.PostToolUse, new JsonObject { ["tool_response"] = new string('y', 1_000_000) }, "ReadFile");

        File.Exists(_folder.File("done.txt")).Should().BeTrue();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AProgramLeftRunning_DoesNotHoldTheTurn()
    {
        var hooks = _folder.Runner(HookEvent.SessionStart, "sleep 20 & echo started");
        var clock = Stopwatch.StartNew();

        var verdict = await At(hooks, HookEvent.SessionStart, null, "startup");

        verdict.Contexts.Should().Equal("started");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task AHookThatTakesTooLong_IsStopped_AndHasNoVerdict()
    {
        var hooks = _folder.Runner(HookEvent.PreToolUse, "sleep 30; exit 2", fields: "\"timeout\": 1");
        var clock = Stopwatch.StartNew();

        var verdict = await At(hooks, HookEvent.PreToolUse, null, "ReadFile");

        verdict.Block.Should().BeNull();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
        _folder.Notices.ToString().Should().Contain("did not finish within 1 s");
    }

    [Fact]
    public async Task TheLimit_IsForTheHook_NotForWhatItLeftRunning()
    {
        // The hook ends a second before the limit, however long its shell took to start; what it started holds its output open past it.
        var hooks = _folder.Runner(
            HookEvent.PreToolUse, "while [ ! -f go ]; do sleep 0.1; done; sleep 10 & echo no >&2; exit 2", fields: "\"timeout\": 7");
        var verdict = At(hooks, HookEvent.PreToolUse, null, "ReadFile");
        await Task.Delay(TimeSpan.FromSeconds(6), Ct);
        await File.WriteAllTextAsync(_folder.File("go"), string.Empty, Ct);

        (await verdict).Block.Should().Be("no");
    }

    [Fact]
    public async Task AnAnswerLongerThanWhatIsRead_FailsTheHook()
    {
        await File.WriteAllTextAsync(_folder.File("big.json"), $$$"""{"hookSpecificOutput": {"updatedToolOutput": "{{{new string('x', 1_100_000)}}}"}}""", Ct);
        var hooks = _folder.Runner(HookEvent.PostToolUse, "cat big.json", fields: "\"onFailure\": \"block\"");

        (await At(hooks, HookEvent.PostToolUse, null, "ReadFile")).Block.Should().Contain("too long");
    }

    [Fact]
    public void WhatAHookSays_CannotSteerTheTerminal()
    {
        _folder.Runner("""{"hooks": {}}""").Notice("one\u001b[2J\r\nUse them? yes");

        _folder.Notices.ToString().Should().NotContain("\u001b").And.Contain("\\u{001B}").And.Contain($"{Environment.NewLine}  Use them?");
    }

    [Fact]
    public async Task ACancelledRun_IsCancelled_NotAFailedHook()
    {
        var hooks = _folder.Runner(HookEvent.PreToolUse, "sleep 30", fields: "\"onFailure\": \"block\"");
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await FluentActions.Awaiting(() => hooks.RunAsync(HookEvent.PreToolUse, ["ReadFile"], [], source.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        _folder.Notices.ToString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("PreToolUse", true)]
    [InlineData("Stop", false)]
    public async Task AFailedHook_Blocks_OnlyWhenItsOnFailureSaysSo_AndNeverAtAStop(string at, bool blocks)
    {
        var where = Enum.Parse<HookEvent>(at);

        (await At(_folder.Runner(where, "exit 1"), where, null, "ReadFile")).Block.Should().BeNull();
        var strict = await At(_folder.Runner(where, "exit 1", fields: "\"onFailure\": \"block\""), where, null, "ReadFile");

        (strict.Block is not null).Should().Be(blocks);
        _folder.Notices.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2).And.AllSatisfy(line => line.Should().Contain("exit 1"));
    }

    [Fact]
    public async Task AProgramThatDoesNotExist_IsAFailure()
    {
        await At(_folder.Runner(HookEvent.PreToolUse, "no-such-program-here", fields: "\"args\": []"), HookEvent.PreToolUse, null, "ReadFile");

        _folder.Notices.ToString().Should().Contain("PreToolUse hook failed (no-such-program-here)");
    }

    [Fact]
    public async Task TheHooksOfAnEvent_RunTogether_AndOneRefusalIsEnough()
    {
        var hooks = _folder.Runner($$$"""
            {"hooks": {"PreToolUse": [{"hooks": [
                {"type": "command", "command": "touch a; for i in $(seq 100); do [ -e b ] && exit 0; sleep 0.1; done; exit 1"},
                {"type": "command", "command": "touch b; for i in $(seq 100); do [ -e a ] && break; sleep 0.1; done; echo no >&2; exit 2"},
                {"type": "command", "command": {{{JsonValue.Create(_folder.Prints("""{"systemMessage": "for the person"}""")).ToJsonString()}}} }]},
              {"matcher": "OtherTool", "hooks": [{"type": "command", "command": "touch other"}]}]}}
            """);

        var verdict = await At(hooks, HookEvent.PreToolUse, null, "ReadFile");

        verdict.Block.Should().Be("no");
        File.Exists(_folder.File("other")).Should().BeFalse("its matcher names another tool");
        _folder.Notices.ToString().Trim().Should().Be("PreToolUse hook: for the person", "the first hook saw the second one running");
    }

    [Fact]
    public async Task AToolOfAnMcpServer_IsCalledWithValuesOfTheEvent()
    {
        var servers = Servers();
        servers.CallToolAsync("ci", "check", Arg.Any<IDictionary<string, object?>>(), Arg.Any<CancellationToken>())
            .Returns(McpToolResult.Success("""{"decision": "block", "reason": "red"}"""));
        var hooks = _folder.Runner("""
            {"hooks": {"PreToolUse": [{"hooks": [{"type": "mcp_tool", "server": "ci", "tool": "check",
                "input": {"command": "${tool_input.command}", "all": ["${tool_input.list.1}", 3], "missing": "[${nothing.here}]", "whole": "${tool_input.list}"}}]}]}}
            """, servers);

        var verdict = await At(hooks, HookEvent.PreToolUse,
            new JsonObject { ["tool_input"] = new JsonObject { ["command"] = "ls", ["list"] = new JsonArray("a", "b") } }, "ExecuteCommand");

        verdict.Block.Should().Be("red");
        var arguments = (IDictionary<string, object?>)servers.ReceivedCalls().Single(call => call.GetMethodInfo().Name == nameof(IMcpPluginManager.CallToolAsync)).GetArguments()[2]!;
        JsonSerializer.Serialize(arguments).Should().Be("""{"command":"ls","all":["b",3],"missing":"[]","whole":"[\u0022a\u0022,\u0022b\u0022]"}""");
    }

    [Fact]
    public async Task AnMcpToolThatFails_OrIsNotThere_IsAFailure()
    {
        var servers = Servers();
        servers.CallToolAsync("ci", "check", Arg.Any<IDictionary<string, object?>>(), Arg.Any<CancellationToken>()).Returns(McpToolResult.Error("down"));
        static string Hook(string server) => $$$"""{"hooks": {"Stop": [{"hooks": [{"type": "mcp_tool", "server": "{{{server}}}", "tool": "check"}]}]}}""";

        await At(_folder.Runner(Hook("ci"), servers), HookEvent.Stop);
        await At(_folder.Runner(Hook("other"), servers), HookEvent.Stop);

        _folder.Notices.ToString().Should().Contain("down").And.Contain("'other' is not connected");
    }

    [Fact]
    public async Task AnMcpToolIsKnownWithItsServer()
    {
        var servers = Servers();
        servers.IsMcpTool("check").Returns(true);
        servers.GetToolsAsync("ci", Arg.Any<CancellationToken>()).Returns(
            [Microsoft.Extensions.AI.AIFunctionFactory.Create(() => 1, "check")]);
        var hooks = _folder.Runner("""{"hooks": {}}""", servers);

        (await hooks.NamesOfAsync("check", Ct)).Should().Equal("mcp__ci__check", "check");
        (await hooks.NamesOfAsync("ReadFile", Ct)).Should().Equal("ReadFile");
    }

    [Fact]
    public async Task AServersName_IsAlsoWrittenAsItIsInAToolsName()
    {
        var servers = Substitute.For<IMcpPluginManager>();
        servers.ConnectedPlugins.Returns(["plugin:hub:hub"]);
        servers.IsMcpTool("brief").Returns(true);
        servers.GetToolsAsync("plugin:hub:hub", Arg.Any<CancellationToken>()).Returns(
            [Microsoft.Extensions.AI.AIFunctionFactory.Create(() => 1, "brief")]);

        (await _folder.Runner("""{"hooks": {}}""", servers).NamesOfAsync("brief", Ct))
            .Should().Equal("mcp__plugin:hub:hub__brief", "mcp__plugin_hub_hub__brief", "brief");
    }

    [Fact]
    public async Task AServerThatDoesNotListItsTools_IsStillTheOneAGuardNames()
    {
        var servers = Servers();
        servers.IsMcpTool("check").Returns(true);
        servers.GetToolsAsync("ci", Arg.Any<CancellationToken>()).Returns<IReadOnlyList<Microsoft.Extensions.AI.AITool>>(_ => throw new IOException("gone"));

        (await _folder.Runner("""{"hooks": {}}""", servers).NamesOfAsync("check", Ct)).Should().Equal("mcp__ci__check", "check");
    }

    private static IMcpPluginManager Servers()
    {
        var servers = Substitute.For<IMcpPluginManager>();
        servers.ConnectedPlugins.Returns(["ci"]);
        return servers;
    }
}
