using System.Text.Json;
using AwesomeAssertions;
using IronHive.Agent.Mcp;
using IronHive.Cli.Hooks;
using IronHive.Cli.Plugins;

namespace IronHive.Host.Tests.Plugins;

public sealed class PluginActionsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PluginFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Task InstallAsync(string source, params string[] values) => _folder.Actions.InstallAsync(source, null, null, values, Ct);

    [Fact]
    public async Task APluginForClaudeCode_IsInstalledAsItIs_UpdatedAndRemoved()
    {
        var source = _folder.Hub();
        var first = _folder.Commit("source");

        await _folder.Actions.InstallAsync(source, "main", null, ["server_url=https://hub.example.com"], Ct);

        _folder.Said.Should().Contain("Installed hub 0.3.0.").And.Contain(first[..7]).And.Contain("https://hub.example.com/mcp").And.Contain("hub:handover");
        var bundle = _folder.Installed;
        var server = bundle.Servers.Plugins.Should().ContainSingle().Subject;
        server.Key.Should().Be("plugin:hub:hub");
        server.Value.Url.Should().Be("https://hub.example.com/mcp");
        bundle.Hooks.Should().ContainSingle(hook => hook.Event == HookEvent.UserPromptSubmit && hook.Handler.Server == "plugin:hub:hub");
        bundle.Skills.Should().ContainSingle(skill => skill.Name == "hub:handover");
        bundle.Notes.Should().BeEmpty();

        await _folder.Actions.UpdateAsync("hub", Ct);
        _folder.Said.Should().Be("hub 0.3.0 is up to date.\n");

        _folder.Hub(version: "0.4.0");
        _folder.Write("source/skills/second/SKILL.md", "---\nname: second\ndescription: d\n---\n");
        _folder.Commit("source");
        await _folder.Actions.UpdateAsync(null, Ct);

        _folder.Said.Should().Contain("Updated hub from 0.3.0 to 0.4.0.");
        _folder.Installed.Skills.Select(skill => skill.Name).Should().Equal("hub:handover", "hub:second");
        _folder.Installed.Servers.Plugins["plugin:hub:hub"].Url.Should().Be("https://hub.example.com/mcp", "the values stay");
        Directory.Exists(bundle.Root).Should().BeTrue("a session that is open uses it");

        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(bundle.Root)!, DateTime.UtcNow.AddDays(-8));
        _folder.Write("source/notes.md", "x");
        _folder.Commit("source");
        await _folder.Actions.UpdateAsync("hub", Ct);
        _folder.Said.Should().Contain("Updated hub 0.4.0: its files changed.");
        Directory.Exists(bundle.Root).Should().BeFalse("a week later nobody does");

        _folder.Actions.Remove("hub");

        Directory.GetDirectories(Path.Combine(_folder.Home, "plugins")).Should().BeEmpty();
        PluginSet.Load(_folder.Home, _folder.Work).Bundles.Should().BeEmpty();
    }

    [Fact]
    public async Task AFolder_IsInstalledAsItIsNow_AndUpdatedWhenItsFilesChange()
    {
        var source = _folder.Hub();
        await InstallAsync(source, "server_url=http://a");
        await _folder.Actions.UpdateAsync("hub", Ct);
        _folder.Said.Should().EndWith("hub 0.3.0 is up to date.\n");

        _folder.Write("source/notes.md", "new");
        await _folder.Actions.UpdateAsync("hub", Ct);

        _folder.Said.Should().Contain("Updated hub");
        File.Exists(Path.Combine(_folder.Installed.Root, "notes.md")).Should().BeTrue();
    }

    [Fact]
    public async Task WhatTheSourceNoLongerHolds_LeavesTheInstalledVersionInUse()
    {
        var source = _folder.Hub();
        await InstallAsync(source, "server_url=http://a");
        _folder.Write("source/hooks/hooks.json", "{ broken");

        await FluentActions.Awaiting(() => _folder.Actions.UpdateAsync(null, Ct)).Should().ThrowAsync<PluginException>().WithMessage("hub stays at 0.3.0: *hooks*");

        _folder.Installed.Hooks.Should().ContainSingle();
    }

    [Fact]
    public async Task ABrokenPlugin_IsNotInstalled()
    {
        var source = _folder.Hub();
        _folder.Write("source/.mcp.json", "[]");

        await FluentActions.Awaiting(() => InstallAsync(source)).Should().ThrowAsync<PluginException>().WithMessage("*.mcp.json*");

        PluginSet.Load(_folder.Home, _folder.Work).Should().BeEquivalentTo(PluginSet.None);
        Directory.GetDirectories(Path.Combine(_folder.Home, "plugins")).Should().BeEmpty();
    }

    [Fact]
    public async Task AValueThatIsNeededAndNotThere_KeepsTheServerFromConnecting_AndSaysHowToSetIt()
    {
        await InstallAsync(_folder.Hub());

        _folder.Said.Should().Contain("plugin:hub:hub is not connected: it needs server_url: set it with `ironhive plugin configure hub server_url=<value>`");
        _folder.Installed.Servers.Plugins.Should().BeEmpty();

        _folder.Actions.Configure("hub", ["server_url=http://b"]);

        _folder.Installed.Servers.Plugins["plugin:hub:hub"].Url.Should().Be("http://b/mcp");
    }

    [Fact]
    public async Task AtATerminal_TheValuesAreAskedFor_AndAnUpdateAsksOnlyForNewOnes()
    {
        var asked = new List<string>();
        _folder.Ask = (option, _) =>
        {
            asked.Add(option.Key);
            return option.Key == "server_url" ? "http://asked" : option.Type == "number" && asked.Count(key => key == option.Key) == 1 ? "many" : "3";
        };
        var source = _folder.Hub();

        await InstallAsync(source);
        _folder.Write("source/.claude-plugin/plugin.json", """
            { "name": "hub", "version": "0.4.0", "userConfig": { "server_url": { "type": "string" }, "limit": { "type": "number", "max": 5 } } }
            """);
        await _folder.Actions.UpdateAsync("hub", Ct);

        asked.Should().Equal("server_url", "limit", "limit");
        _folder.Said.Should().Contain("limit is a number, not \"many\"").And.Contain("limit = 3");
        _folder.Installed.Variables.ValueOf("server_url").Should().Be("http://asked");
    }

    [Fact]
    public async Task ASensitiveValue_IsNeverShown_AndTheFileIsThePersonsOwn()
    {
        var source = _folder.Hub();
        _folder.Write("source/.claude-plugin/plugin.json", """
            { "name": "hub", "userConfig": { "server_url": { "type": "string" }, "key": { "type": "string", "sensitive": true } } }
            """);

        await InstallAsync(source, "server_url=http://a", "key=sk-1");
        _folder.Actions.List();

        _folder.Said.Should().Contain("key = (set)").And.NotContain("sk-1");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(Path.Combine(_folder.Home, "plugins", "hub", "config.json")).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task ASensitiveValue_IsNotShownWhereItIsUsed()
    {
        _folder.Variables["TOKEN"] = "t-1";
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json", """
            { "name": "p", "userConfig": { "key": { "type": "string", "sensitive": true }, "host": { "type": "string" } },
              "mcpServers": {
                "far": { "type": "http", "url": "https://${user_config.host}/${user_config.key}/${TOKEN}" },
                "near": { "command": "run", "args": ["--key", "${user_config.key}", "${NONE:-otherwise}"] } },
              "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "guard", "args": ["${user_config.key}"] } ] } ] } }
            """)))!;

        await InstallAsync(source, "key=sk-1", "host=example.com");

        _folder.Said.Should().Contain("https://example.com/(key)/${TOKEN}").And.Contain("run --key (key) otherwise").And.Contain("guard (key)")
            .And.NotContain("sk-1").And.NotContain("t-1");
        var hook = _folder.Installed.Hooks.Single().Handler;
        hook.Name.Should().Be("guard (key)");
        hook.Arguments.Should().Equal("sk-1");
    }

    [Fact]
    public async Task AShell_GetsTheWorkingFolderAsAVariable_NotAsText()
    {
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json", """
            { "name": "p", "hooks": { "Stop": [ { "hooks": [
                { "type": "command", "command": "cat \"${CLAUDE_PROJECT_DIR}/x\"" },
                { "type": "command", "command": "cat \"${CLAUDE_PROJECT_DIR}/x\"", "shell": "powershell" } ] } ] } }
            """)))!;

        await InstallAsync(source);

        _folder.Installed.Hooks.Select(hook => hook.Handler.Command).Should().Equal("cat \"${CLAUDE_PROJECT_DIR}/x\"", "cat \"${env:CLAUDE_PROJECT_DIR}/x\"");
    }

    [Fact]
    public async Task AFolderReachedThroughALink_IsRefused()
    {
        _folder.Write("private/id", "s");
        _folder.Write("market/.claude-plugin/marketplace.json", """{ "name": "m", "plugins": [ { "name": "p", "source": "./plugins/p" } ] }""");
        Directory.CreateDirectory(Path.Combine(_folder.Root, "market", "plugins"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_folder.Root, "market", "plugins", "p"), Path.Combine(_folder.Root, "private"));
        }
        catch (IOException)
        {
            Assert.Skip("This account may not create links.");
        }

        await _folder.Actions.AddMarketplaceAsync(Path.Combine(_folder.Root, "market"), null, Ct);

        await FluentActions.Awaiting(() => InstallAsync("p@m")).Should().ThrowAsync<PluginException>().WithMessage("*is a link*");
    }

    [Fact]
    public async Task AChangedEntry_IsAnUpdate_WhenItIsThePluginsManifest()
    {
        void Market(string server) => _folder.Write("market/.claude-plugin/marketplace.json",
            $$$"""{ "name": "m", "plugins": [ { "name": "p", "source": "./p", "mcpServers": { "{{{server}}}": { "command": "x" } } } ] }""");
        Market("one");
        _folder.Write("market/p/file", "");
        _folder.Commit("market");
        await _folder.Actions.AddMarketplaceAsync(Path.Combine(_folder.Root, "market"), "main", Ct);
        await InstallAsync("p@m");
        await _folder.Actions.UpdateAsync("p", Ct);
        _folder.Said.Should().EndWith("Installed p.\n" + "p (no version)  p@m, " + PluginSource.Shortened(new PluginStore(_folder.Home).Find("p")!.Revision)
            + "\n  MCP server plugin:p:one: x\np is up to date.\n");

        Market("two");
        _folder.Commit("market");
        await _folder.Actions.UpdateAsync("p", Ct);

        _folder.Installed.Servers.Plugins.Keys.Should().Equal("plugin:p:two");
    }

    [Fact]
    public async Task WhileOneCommandIsAtWork_AnotherChangesNothing()
    {
        var source = _folder.Hub();
        using (new PluginStore(_folder.Home).Lock())
        {
            await FluentActions.Awaiting(() => InstallAsync(source)).Should().ThrowAsync<PluginException>().WithMessage("another*at work*");
        }

        await InstallAsync(source, "server_url=http://a");
    }

    [Theory]
    [InlineData("""{ "name": "p", "experimental": "x" }""", null)]
    [InlineData("""{ "name": "p", "skills": "./a\u0000b" }""", "*")]
    [InlineData("""{ "name": "p", "skills": 1 }""", "*skills*")]
    [InlineData("""{ "name": "p", "hooks": [1] }""", "*hooks*")]
    [InlineData("""{ "name": "p", "mcpServers": { "a\u001bb": { "command": "x" } } }""", "*server's name*")]
    [InlineData("""{ "name": "p", "userConfig": { "n": { "type": "number", "min": "x" } } }""", null)]
    [InlineData("""{ "name": 1 }""", "*name*")]
    public async Task AnyShapeOfAManifest_IsUsedOrRefused(string manifest, string? refused)
    {
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json", manifest)))!;

        var installing = FluentActions.Awaiting(() => InstallAsync(source));

        if (refused is null)
        {
            await installing.Should().NotThrowAsync();
        }
        else
        {
            await installing.Should().ThrowAsync<PluginException>().WithMessage(refused);
        }
    }

    [Fact]
    public async Task AnInstalledPluginThatBroke_DoesNotKeepTheOthersFromBeingUsed()
    {
        await InstallAsync(_folder.Hub(), "server_url=http://a");
        await InstallAsync(Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("other/.claude-plugin/plugin.json", """{ "name": "other" }""")))!);
        File.WriteAllText(Path.Combine(PluginSet.Load(_folder.Home, _folder.Work).Bundles.Single(bundle => bundle.Manifest.Name == "other").Root, ".claude-plugin", "plugin.json"),
            """{ "name": "other", "skills": "\u0000" }""");

        var set = PluginSet.Load(_folder.Home, _folder.Work);

        set.Bundles.Select(bundle => bundle.Manifest.Name).Should().Equal("hub");
        set.Problems.Should().ContainSingle().Which.Should().StartWith("the plugin other is not used");
        _folder.Actions.Remove("other");
    }

    [Fact]
    public async Task AnUpdate_BringsBackFilesThatAreGone()
    {
        await InstallAsync(_folder.Hub(), "server_url=http://a");
        Directory.Delete(_folder.Installed.Root, recursive: true);
        PluginSet.Load(_folder.Home, _folder.Work).Problems.Should().ContainSingle();

        await _folder.Actions.UpdateAsync("hub", Ct);

        _folder.Installed.Servers.Plugins["plugin:hub:hub"].Url.Should().Be("http://a/mcp");
    }

    [Fact]
    public async Task APluginThatIsOneSkill_IsFoundUnderItsName_AlsoAfterAnUpdate()
    {
        var source = Path.Combine(_folder.Root, "solo");
        _folder.Write("solo/.claude-plugin/plugin.json", """{ "name": "solo", "skills": "./" }""");
        _folder.Write("solo/SKILL.md", "---\nname: solo\ndescription: first\n---\n");
        await InstallAsync(source);
        _folder.Write("solo/SKILL.md", "---\nname: solo\ndescription: second\n---\n");
        await _folder.Actions.UpdateAsync("solo", Ct);

        _folder.Installed.Skills.Should().ContainSingle(skill => skill.Name == "solo:solo" && skill.Description == "second");
    }

    [Theory]
    [InlineData("other=1", "*has no \"other\"*server_url*")]
    [InlineData("server_url", "*server_url=<value>*")]
    public async Task AValueThePluginDoesNotAskFor_IsRefused_AndNothingIsInstalled(string value, string message)
    {
        await FluentActions.Awaiting(() => InstallAsync(_folder.Hub(), value)).Should().ThrowAsync<PluginException>().WithMessage(message);

        Directory.Exists(Path.Combine(_folder.Home, "plugins", "hub")).Should().BeFalse();
    }

    [Fact]
    public async Task ThePluginOfAMarketplace_IsInstalledByName_AndFollowsIt()
    {
        _folder.Hub("market/plugins/hub");
        _folder.Write("market/.claude-plugin/marketplace.json", """
            { "name": "company", "owner": { "name": "o" }, "plugins": [
                { "name": "hub", "source": "./plugins/hub", "description": "The hub" },
                { "name": "bare", "source": "./plugins/bare", "version": "1.0", "mcpServers": { "s": { "command": "run", "args": ["${CLAUDE_PLUGIN_ROOT}/x"] } } },
                { "name": "outside", "source": "../../elsewhere" },
                { "name": "machine", "source": { "source": "url", "url": "file:///etc" } } ] }
            """);
        _folder.Write("market/plugins/bare/x", "");
        var market = Path.Combine(_folder.Root, "market");

        await _folder.Actions.AddMarketplaceAsync(market, null, Ct);
        _folder.Said.Should().Contain("Added the marketplace company").And.Contain("hub@company  The hub");
        await InstallAsync("hub@company", "server_url=http://a");
        _folder.Installed.Skills.Should().ContainSingle();

        _folder.Hub("market/plugins/hub", "0.4.0");
        await _folder.Actions.UpdateAsync("hub", Ct);
        _folder.Said.Should().Contain("Updated hub from 0.3.0 to 0.4.0.");

        // Without a manifest the entry is one.
        await InstallAsync("bare");
        var bare = PluginSet.Load(_folder.Home, _folder.Work).Bundles.Single(bundle => bundle.Manifest.Name == "bare");
        bare.Servers.Plugins["plugin:bare:s"].Arguments.Should().Equal(bare.Root.Replace('\\', '/') + "/x");

        await FluentActions.Awaiting(() => InstallAsync("outside@company")).Should().ThrowAsync<PluginException>().WithMessage("*outside itself*");
        await FluentActions.Awaiting(() => InstallAsync("machine@company")).Should().ThrowAsync<PluginException>().WithMessage("*folder of this machine*");
        await FluentActions.Awaiting(() => InstallAsync("hub@other")).Should().ThrowAsync<PluginException>().WithMessage("*no marketplace named 'other'*");

        _folder.Actions.RemoveMarketplace("company");
        _folder.Said.Should().Contain("hub came from it");
        await FluentActions.Awaiting(() => _folder.Actions.UpdateAsync("hub", Ct)).Should().ThrowAsync<PluginException>().WithMessage("hub stays at 0.4.0*was removed*");
    }

    [Fact]
    public async Task ACommitId_AndAFolderInsideARepository_AreFetched()
    {
        _folder.Hub("mono/clients/agent");
        var first = _folder.Commit("mono");
        _folder.Hub("mono/clients/agent", "9.9.9");
        _folder.Commit("mono");

        await _folder.Actions.InstallAsync(Path.Combine(_folder.Root, "mono"), first, "clients/agent", ["server_url=http://a"], Ct);

        _folder.Installed.Manifest.Version.Should().Be("0.3.0");
        await FluentActions.Awaiting(() => _folder.Actions.InstallAsync(Path.Combine(_folder.Root, "mono"), null, "../x", [], Ct))
            .Should().ThrowAsync<PluginException>().WithMessage("*leads out*");
        await FluentActions.Awaiting(() => _folder.Actions.InstallAsync(Path.Combine(_folder.Root, "mono"), "nowhere", null, [], Ct))
            .Should().ThrowAsync<PluginException>().WithMessage("git fetch failed*nowhere*");
    }

    [Fact]
    public async Task APluginsProgram_IsStartedFromItsFolder_WithItsVariables()
    {
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json", """
            { "name": "tools", "userConfig": { "word": { "type": "string" } },
              "hooks": { "SessionStart": [ { "hooks": [ { "type": "command", "command": "sh \"${CLAUDE_PLUGIN_ROOT}/say.sh\"" } ] } ] } }
            """)))!;
        _folder.Write("source/say.sh", "echo \"$CLAUDE_PLUGIN_OPTION_WORD in $(basename \"$CLAUDE_PLUGIN_ROOT\") data $(test -d \"$CLAUDE_PLUGIN_DATA\" && echo there)\"\n");
        await InstallAsync(source, "word=hello");

        var bundle = _folder.Installed;
        var verdict = await new HookRunner(bundle.Hooks, _folder.Work).RunAsync(HookEvent.SessionStart, [], [], Ct);

        verdict.Contexts.Should().Equal($"hello in {Path.GetFileName(bundle.Root)} data there");
    }

    [Fact]
    public async Task WhatThisHostDoesNotDo_IsSaidWhenThePluginIsInstalled()
    {
        var source = _folder.Hub();
        _folder.Write("source/commands/x.md", "x");
        _folder.Write("source/skills/deploy/SKILL.md", "---\nname: deploy\ndescription: d\ndisable-model-invocation: \"true\"\n---\n");
        _folder.Write("source/hooks/hooks.json", """
            { "hooks": { "Stop": [ { "hooks": [
                { "type": "command", "command": "echo ${user_config.server_url}" },
                { "type": "prompt", "prompt": "x" } ] } ] } }
            """);

        await InstallAsync(source, "server_url=http://a");

        _folder.Said.Should().Contain("not used here: its commands").And.Contain("the skill deploy is not used")
            .And.Contain("CLAUDE_PLUGIN_OPTION_<KEY>").And.Contain("type prompt is not supported");
        _folder.Installed.Hooks.Should().BeEmpty();
        _folder.Installed.Skills.Select(skill => skill.Name).Should().Equal("hub:handover");
    }

    [Theory]
    [InlineData("""{ "name": "../x" }""")]
    [InlineData("""{ "name": "a b" }""")]
    [InlineData("""{ "name": ".." }""")]
    [InlineData("""{ "version": "1" }""")]
    public async Task ANameThatIsNotOne_IsRefused(string manifest)
    {
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json", manifest)))!;

        await FluentActions.Awaiting(() => InstallAsync(source)).Should().ThrowAsync<PluginException>().WithMessage("*\"name\"*");
    }

    [Theory]
    [InlineData("mcpServers", "../outside.json")]
    [InlineData("hooks", "../outside.json")]
    [InlineData("skills", "../..")]
    public async Task APathThatLeadsOutOfThePlugin_IsRefused(string field, string path)
    {
        var source = Path.GetDirectoryName(Path.GetDirectoryName(_folder.Write("source/.claude-plugin/plugin.json",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "p", [field] = path }))))!;
        _folder.Write("outside.json", "{}");

        await FluentActions.Awaiting(() => InstallAsync(source)).Should().ThrowAsync<PluginException>().WithMessage("*leads out of the plugin*");
    }

    [Fact]
    public async Task ALink_IsLeftOutAndNamed()
    {
        var source = _folder.Hub();
        var secret = _folder.Write("secret.txt", "s");
        try
        {
            File.CreateSymbolicLink(Path.Combine(source, "link.txt"), secret);
        }
        catch (IOException)
        {
            Assert.Skip("This account may not create links.");
        }

        await InstallAsync(source, "server_url=http://a");

        _folder.Said.Should().Contain("left out, because it is a link: link.txt");
        File.Exists(Path.Combine(_folder.Installed.Root, "link.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task ASecondInstall_PointsToTheUpdate()
    {
        var source = _folder.Hub();
        await InstallAsync(source, "server_url=http://a");

        await FluentActions.Awaiting(() => InstallAsync(source)).Should().ThrowAsync<PluginException>().WithMessage("hub is already installed*plugin update hub*");
    }

    [Fact]
    public async Task ARecordThatCannotBeRead_IsNamed_AndCanBeRemoved()
    {
        await InstallAsync(_folder.Hub(), "server_url=http://a");
        File.WriteAllText(Path.Combine(_folder.Home, "plugins", "hub", "install.json"), "{");

        var set = PluginSet.Load(_folder.Home, _folder.Work);
        set.Bundles.Should().BeEmpty();
        set.Problems.Should().ContainSingle().Which.Should().Contain("ironhive plugin remove hub");

        _folder.Actions.Remove("hub");
        PluginSet.Load(_folder.Home, _folder.Work).Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task ThePluginsServers_StandBesideTheFoldersOwn_AndCannotBeReplacedByThem()
    {
        await InstallAsync(_folder.Hub(), "server_url=http://a");
        var set = PluginSet.Load(_folder.Home, _folder.Work);
        var own = new McpPluginConfig { Command = "x" };

        var joined = set.Join(new McpPluginsConfig
        {
            AutoConnect = false,
            Plugins = new Dictionary<string, McpPluginConfig> { ["mine"] = own, ["plugin:hub:hub"] = own, ["PLUGIN:hub:other"] = own },
        })!;

        joined.AutoConnect.Should().BeTrue();
        joined.ExcludePlugins.Should().Equal("mine");
        joined.Plugins["plugin:hub:hub"].Url.Should().Be("http://a/mcp");
        joined.Issues.Select(issue => issue.Entry).Should().BeEquivalentTo("plugin:hub:hub", "PLUGIN:hub:other");
        PluginSet.None.Join(null).Should().BeNull();
    }
}
