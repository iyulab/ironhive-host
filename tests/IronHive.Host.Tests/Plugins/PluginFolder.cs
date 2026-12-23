using System.Diagnostics;
using System.Text.RegularExpressions;
using IronHive.Agent.Tools;
using IronHive.Cli.Plugins;

namespace IronHive.Host.Tests.Plugins;

/// <summary>An IronHive home, a working folder and the sources plugins come from.</summary>
internal sealed class PluginFolder : IDisposable
{
    public PluginFolder()
    {
        Home = Directory.CreateDirectory(Path.Combine(Root, "home")).FullName;
        Work = Directory.CreateDirectory(Path.Combine(Root, "work")).FullName;
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("ironhive plugins ").FullName;

    public string Home { get; }

    public string Work { get; }

    public StringWriter Output { get; } = new();

    public Dictionary<string, string> Variables { get; } = [];

    public Func<PluginOption, string?, string?>? Ask { get; set; }

    public PluginActions Actions => new(Home, Work, Ask, Output, Variables.GetValueOrDefault);

    public PluginBundle Installed => PluginSet.Load(Home, Work) is { Bundles: [var only], Problems: [] } ? only : throw new InvalidOperationException(Output.ToString());

    public string Said
    {
        get
        {
            var said = Output.ToString().ReplaceLineEndings("\n");
            Output.GetStringBuilder().Clear();
            return said;
        }
    }

    public string Write(string path, string content)
    {
        var file = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    /// <summary>A plugin as one is published for Claude Code, with a server, a hook and a skill.</summary>
    public string Hub(string folder = "source", string version = "0.3.0")
    {
        Write($"{folder}/.claude-plugin/plugin.json", $$"""
            {
              "name": "hub", "version": "{{version}}", "description": "The hub",
              "userConfig": { "server_url": { "type": "string", "title": "Hub server", "description": "Its address" } }
            }
            """);
        Write($"{folder}/.mcp.json", """
            { "mcpServers": { "hub": {
                "type": "http",
                "url": "${HUB_URL:-${user_config.server_url}}/mcp",
                "headers": { "X-Hub-Actor": "${HUB_ACTOR:-}" } } } }
            """);
        Write($"{folder}/hooks/hooks.json", """
            { "hooks": { "UserPromptSubmit": [ { "hooks": [
                { "type": "mcp_tool", "server": "plugin:hub:hub", "tool": "brief", "input": { "session": "${session_id}" } } ] } ] } }
            """);
        Write($"{folder}/skills/handover/SKILL.md", """
            ---
            name: handover
            description: Use when work is handed over.
            argument-hint: "[task]"
            ---
            Ask ${user_config.server_url} and read ${CLAUDE_PLUGIN_ROOT}/notes.md. ${session_id} stays.
            """);
        return Path.Combine(Root, folder);
    }

    /// <summary>Makes a repository of a folder, or commits what changed in it, and returns the commit.</summary>
    public string Commit(string folder)
    {
        var place = Path.Combine(Root, folder);
        if (!Directory.Exists(Path.Combine(place, ".git")))
        {
            Git(place, "init", "--quiet", "--initial-branch=main");
        }

        Git(place, "add", "--all");
        Git(place, "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "x");
        return Git(place, "rev-parse", "HEAD").Trim();
    }

    public static string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo { FileName = ProgramResolver.Resolve("git"), WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', arguments)}");
    }

    public void Dispose() => PluginStore.TryDelete(Root);
}
