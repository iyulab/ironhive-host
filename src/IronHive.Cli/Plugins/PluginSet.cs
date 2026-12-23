using IronHive.Agent.Mcp;
using IronHive.Agent.Skills;
using IronHive.Cli.Hooks;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Plugins;

/// <summary>The installed plugins as one run uses them.</summary>
/// <param name="Bundles">The plugins, by name.</param>
/// <param name="Problems">The ones that cannot be used, and why.</param>
internal sealed record PluginSet(IReadOnlyList<PluginBundle> Bundles, IReadOnlyList<string> Problems)
{
    public static PluginSet None { get; } = new([], []);

    /// <summary>
    /// Reads what is installed in <paramref name="home"/>. A plugin that cannot be used is left out and named: it must not keep the
    /// program from starting, since `ironhive plugin remove` is the way to be rid of it.
    /// </summary>
    public static PluginSet Load(string home, string project)
    {
        var store = new PluginStore(home);
        var (installed, unreadable) = store.Read();
        var bundles = new List<PluginBundle>();
        var problems = new List<string>(unreadable);
        foreach (var plugin in installed)
        {
            try
            {
                bundles.Add(PluginBundle.Read(store.FolderOf(plugin), store.DataOf(plugin.Name), project, store.ValuesOf(plugin.Name)));
            }
            catch (PluginException ex)
            {
                problems.Add($"the plugin {plugin.Name} is not used: {ex.Message}");
            }
        }

        return new PluginSet(bundles, problems);
    }

    /// <summary>The servers of <paramref name="other"/> and the plugins' own.</summary>
    /// <param name="other">What the run connects beside them: the folder's file, or null.</param>
    public McpPluginsConfig? Join(McpPluginsConfig? other)
    {
        if (Bundles.All(bundle => bundle.Servers.Plugins.Count == 0 && bundle.Servers.Issues.Count == 0))
        {
            return other;
        }

        var servers = new Dictionary<string, McpPluginConfig>(StringComparer.Ordinal);
        var issues = new List<McpConfigIssue>();
        var excluded = new List<string>();
        foreach (var bundle in Bundles)
        {
            foreach (var (name, server) in bundle.Servers.Plugins)
            {
                servers[name] = server;
            }

            issues.AddRange(bundle.Servers.Issues);
            excluded.AddRange(bundle.Servers.ExcludePlugins);
        }

        foreach (var (name, server) in other?.Plugins ?? new Dictionary<string, McpPluginConfig>())
        {
            // The names of installed plugins' servers are theirs, whatever the letters' case and also while one is not connected: their
            // hooks and their credentials go by the name. The file's own settings hold for the file's servers only.
            if (name.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase) || !servers.TryAdd(name, server.TimeoutMs > 0 ? server : server with { TimeoutMs = other!.DefaultTimeoutMs }))
            {
                issues.Add(new McpConfigIssue(name, McpConfigIssueKind.Refused, "names that start with \"plugin:\" are for the servers of installed plugins"));
            }
            else if (!other!.AutoConnect || other.ExcludePlugins.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                excluded.Add(name);
            }
        }

        return new McpPluginsConfig { Plugins = servers, ExcludePlugins = excluded, Issues = [.. issues, .. other?.Issues ?? []] };
    }

    public IEnumerable<(string File, HooksFile Content)> Hooks =>
        Bundles.Where(bundle => bundle.Hooks.Count > 0).Select(bundle => ($"plugin {bundle.Manifest.Name}", new HooksFile(bundle.Hooks, [])));

    /// <summary>The environment variables that hold a credential of one of the servers.</summary>
    public IEnumerable<string> CredentialVariables => Bundles.SelectMany(bundle => bundle.CredentialVariables);

    /// <summary>The skills of the person's own folders, then the plugins'. <see cref="SkillsConfig.Exclude"/> holds for both; <see cref="SkillsConfig.Enabled"/> chooses among the folders'.</summary>
    public SkillsLoader Skills(SkillsConfig config)
    {
        var own = SkillDiscovery.Discover(config);
        return new SkillsLoader(
            own with { Skills = [.. own.Skills, .. Bundles.SelectMany(bundle => bundle.Skills).Where(skill => !config.Exclude.Contains(skill.Name, StringComparer.Ordinal))] },
            config);
    }

    /// <summary>The tool that reads a skill, with the variables of a plugin's skill filled in.</summary>
    public AIFunction Reading(AIFunction loadSkill) => Bundles.Any(bundle => bundle.Skills.Count > 0) ? new PluginSkillTool(loadSkill, this) : loadSkill;

    private sealed class PluginSkillTool(AIFunction inner, PluginSet plugins) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var result = await base.InvokeCoreAsync(arguments, cancellationToken);
            var name = arguments.TryGetValue("name", out var value) ? value?.ToString() : null;
            return plugins.Bundles.FirstOrDefault(bundle => bundle.Skills.Any(skill => skill.Name == name)) is { } owner && result?.ToString() is { } text
                ? owner.SkillText(text)
                : result;
        }
    }
}
