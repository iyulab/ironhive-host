using System.Text;
using System.Text.Json.Nodes;
using IronHive.Agent.Mcp;
using IronHive.Agent.Mode;
using IronHive.Cli.Hooks;

namespace IronHive.Host.Tests.Hooks;

/// <summary>A working folder with hooks in it. The commands are written for a POSIX shell, which is Git Bash on Windows.</summary>
internal sealed class HookFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ironhive hooks ").FullName;

    public StringWriter Notices { get; } = new();

    public void Dispose()
    {
        // A program that was just stopped may hold its working folder for a moment.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(100);
            }
        }
    }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public JsonNode Json(string name) => JsonNode.Parse(System.IO.File.ReadAllText(File(name)))!;

    public HookRunner Runner(
        string hooks, IMcpPluginManager? servers = null, IEnumerable<string>? removed = null, IModeManager? modes = null) =>
        new(HooksFile.Parse(Encoding.UTF8.GetBytes(hooks)).Rules, Path, servers, () => removed ?? [], modes, Notices);

    /// <summary>A runner with one command hook; <paramref name="fields"/> are more of its JSON fields.</summary>
    public HookRunner Runner(HookEvent at, string command, string matcher = "", string fields = "") =>
        Runner(One(at, command, matcher, fields));

    public static string One(HookEvent at, string command, string matcher = "", string fields = "") => $$$"""
        {"hooks": {"{{{at}}}": [{"matcher": {{{JsonValue.Create(matcher).ToJsonString()}}}, "hooks": [
            {"type": "command", "command": {{{JsonValue.Create(command).ToJsonString()}}} {{{(fields.Length == 0 ? "" : ", " + fields)}}} }]}]}}
        """;

    /// <summary>A command that prints this JSON.</summary>
    public string Prints(string json)
    {
        var name = $"{Guid.NewGuid():N}.json";
        System.IO.File.WriteAllText(File(name), json);
        return $"cat {name}";
    }
}
