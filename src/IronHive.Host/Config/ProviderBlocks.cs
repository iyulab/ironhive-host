namespace IronHive.Host.Config;

/// <summary>One provider block of <see cref="IronHiveConfig"/>: its <c>--provider</c> name, aliases and config section.</summary>
/// <param name="Name">The provider name (<c>--provider</c>, <c>advisor.provider</c>, …).</param>
/// <param name="Section">The <c>config.yaml</c> section that configures it.</param>
/// <param name="Aliases">Other names it answers to.</param>
/// <param name="IsConfigured">Whether the block is complete enough to register the provider.</param>
/// <param name="Model">The block's model.</param>
/// <param name="SetModel">Sets the block's model.</param>
internal sealed record ProviderBlock(
    string Name,
    string Section,
    IReadOnlyList<string> Aliases,
    Func<IronHiveConfig, bool> IsConfigured,
    Func<IronHiveConfig, string?> Model,
    Action<IronHiveConfig, string> SetModel);

/// <summary>
/// The remote providers an <see cref="IronHiveConfig"/> can configure, in the order the default provider is chosen (the
/// first configured one). The one list the registration, the «is any provider configured» checks, <c>doctor</c> and
/// <c>models</c> read — so a new provider is added here once. LMSupply (local, in-process) is not one of them.
/// </summary>
internal static class ProviderBlocks
{
    public static IReadOnlyList<ProviderBlock> All { get; } =
    [
        new("gpustack", "gpuStack", [], c => c.GpuStack.IsConfigured, c => c.GpuStack.Model, (c, model) => c.GpuStack.Model = model),
        new("openaiCompatible", "openaiCompatible", ["openai-compatible"], c => c.OpenAICompatible.IsConfigured, c => c.OpenAICompatible.Model, (c, model) => c.OpenAICompatible.Model = model),
        new("openai", "openai", [], c => c.OpenAI.IsConfigured, c => c.OpenAI.Model, (c, model) => c.OpenAI.Model = model),
        new("anthropic", "anthropic", ["claude"], c => c.Anthropic.IsConfigured, c => c.Anthropic.Model, (c, model) => c.Anthropic.Model = model),
        new("google", "googleai", ["gemini"], c => c.GoogleAI.IsConfigured, c => c.GoogleAI.Model, (c, model) => c.GoogleAI.Model = model),
        new("xai", "xai", ["grok"], c => c.Xai.IsConfigured, c => c.Xai.Model, (c, model) => c.Xai.Model = model),
        new("ollama", "ollama", [], c => c.Ollama.IsConfigured, c => c.Ollama.Model, (c, model) => c.Ollama.Model = model),
        new("lmstudio", "lmstudio", [], c => c.LMStudio.IsConfigured, c => c.LMStudio.Model, (c, model) => c.LMStudio.Model = model),
    ];

    /// <summary>The configured blocks, in default order: the named blocks, then the declared providers in list order.</summary>
    public static IEnumerable<ProviderBlock> Configured(IronHiveConfig config) => All.Where(p => p.IsConfigured(config)).Concat(Declared(config));

    /// <summary>
    /// The complete entries of the <c>providers:</c> list, each as a block named by its id. An entry <see cref="Problems"/> reports
    /// is still listed here when complete - the registration refuses the whole list, so nothing is dropped silently.
    /// </summary>
    public static IEnumerable<ProviderBlock> Declared(IronHiveConfig config) =>
        config.Providers.Where(e => e.IsConfigured).Select(e => new ProviderBlock(e.Id!.Trim(), "providers", [], _ => true, _ => e.Model, (_, model) => e.Model = model)).ToList();

    /// <summary>The entries of the <c>providers:</c> list as configured, for the registration to build from.</summary>
    internal static IReadOnlyList<DeclaredProviderConfig> DeclaredEntries(IronHiveConfig config) => config.Providers;

    /// <summary>
    /// What is wrong with the providers as configured: in a named block, <c>apiKey</c> and <c>apiKeySource</c> both set or a
    /// source that is not one; in the <c>providers:</c> list, by entry, the same, an incomplete entry (id, baseUrl and model
    /// are needed), an id used twice, an id that is a built-in block's name or alias (or <c>lmsupply</c> / <c>local</c>), an
    /// unknown wire. Nothing is dropped silently.
    /// </summary>
    public static IReadOnlyList<string> Problems(IronHiveConfig config)
    {
        var problems = new List<string>(ProviderKeySource.Blocks(config).SelectMany(b => ProviderKeySource.Problems(b.Section, b.ApiKey, b.Source)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < config.Providers.Count; i++)
        {
            var entry = config.Providers[i];
            if (!entry.IsConfigured)
            {
                problems.Add($"providers[{i}] needs id, baseUrl and model");
                continue;
            }

            problems.AddRange(ProviderKeySource.Problems($"providers[{i}]", entry.ApiKey, entry.ApiKeySource));
            var id = entry.Id!.Trim();
            if (Find(id) is not null || id.Equals("lmsupply", StringComparison.OrdinalIgnoreCase) || id.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"providers[{i}].id '{id}' is the name of a built-in provider");
            }
            else if (!seen.Add(id))
            {
                problems.Add($"providers[{i}].id '{id}' is used twice");
            }

            if (!Enum.IsDefined(entry.Wire))
            {
                problems.Add($"providers[{i}].wire is missing or not a wire format ({string.Join(", ", Enum.GetNames<IronHive.Providers.Declarations.WireFormat>())})");
            }
        }

        return problems;
    }

    /// <summary>
    /// The named blocks that were started and are not complete, each with a sentence that names what is missing: a key without a
    /// model (<c>OPENAI_API_KEY</c> alone), an endpoint without one. Such a block is not registered, so without this the
    /// next provider - or local inference - takes its place and nobody says why.
    /// </summary>
    public static IReadOnlyList<(string Name, string Message)> Incomplete(IronHiveConfig config)
    {
        var withKey = ProviderKeySource.Blocks(config)
            .Where(b => ProviderKeySource.HasKey(b.ApiKey, b.Source))
            .Select(b => b.Section)
            .ToHashSet(StringComparer.Ordinal);
        var found = new List<(string, string)>();
        foreach (var block in All.Where(p => !p.IsConfigured(config)))
        {
            var (endpoint, needsEndpoint, variables) = block.Name switch
            {
                "gpustack" => (config.GpuStack.Endpoint, true, "GPUSTACK"),
                "openaiCompatible" => (config.OpenAICompatible.Endpoint, true, "OPENAI_COMPATIBLE"),
                "openai" => (null, false, "OPENAI"),
                "anthropic" => (null, false, "ANTHROPIC"),
                "google" => (null, false, "GOOGLEAI"),
                "xai" => (config.Xai.Endpoint, true, "XAI"),
                _ => (null, false, null),
            };
            var hasKey = withKey.Contains(block.Section);
            if (variables is null || !(hasKey || (block.Name == "openaiCompatible" && !string.IsNullOrEmpty(endpoint))))
            {
                continue; // the local servers have no key and are switched on by name; the others are not started
            }

            var missing = new List<string>();
            if (needsEndpoint && string.IsNullOrEmpty(endpoint))
            {
                missing.Add($"{block.Section}.endpoint ({variables}_ENDPOINT)");
            }

            if (string.IsNullOrEmpty(block.Model(config)))
            {
                missing.Add($"{block.Section}.model ({variables}_MODEL)");
            }

            found.Add((block.Name, $"{block.Name} has {(hasKey ? "an API key" : "an endpoint")} but is not used: set {string.Join(" and ", missing)}."));
        }

        return found;
    }

    /// <summary>The block a name or alias names, or <c>null</c>.</summary>
    public static ProviderBlock? Find(string name) => All.FirstOrDefault(p =>
        string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
        || p.Aliases.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)));
}
