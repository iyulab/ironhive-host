using System.Diagnostics.CodeAnalysis;
using IronHive.Agent.Mcp;

namespace IronHive.Host.Config;

/// <summary>
/// A provider's <c>apiKeySource</c>: <c>env:NAME</c> or <c>file:PATH</c>, the same text a plugin's <c>headerSources</c> takes,
/// read on every request - for a key that expires and is refreshed by something else. The variable or file holds the key alone
/// (the wire writes its own header), so a scheme word is not taken here.
/// </summary>
public static class ProviderKeySource
{
    private const string Form = $"'{McpHeaderSources.EnvironmentPrefix}NAME' or '{McpHeaderSources.FilePrefix}PATH' (the variable or file holds the key alone)";

    /// <summary>Whether a block names a key at all: written out, or as a source.</summary>
    internal static bool HasKey(string? apiKey, string? source) => !string.IsNullOrEmpty(apiKey) || !string.IsNullOrWhiteSpace(source);

    /// <summary>
    /// The key resolver of <paramref name="setting"/>'s source, or <c>null</c> when it names none. The resolver fails when
    /// the source has no value: the request is not sent with an older key or without one.
    /// </summary>
    public static Func<string?>? Resolver(string setting, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!TryParse(text, out var source))
        {
            throw new InvalidOperationException($"{setting}.apiKeySource must be {Form}");
        }

        return () =>
        {
            string? value;
            try
            {
                value = source.GetAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"{setting}.apiKeySource ({text}) could not be read ({ex.GetType().Name}).", ex);
            }

            return string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException($"{setting}.apiKeySource ({text}) gave no value.")
                : value.Trim();
        };
    }

    /// <summary>What is wrong with a block's key settings, by setting. The source's text is never quoted: it may be a pasted key.</summary>
    internal static IEnumerable<string> Problems(string setting, string? apiKey, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        if (!string.IsNullOrEmpty(apiKey))
        {
            yield return $"{setting}.apiKey and {setting}.apiKeySource are both set; set one";
        }

        if (!TryParse(text, out _))
        {
            yield return $"{setting}.apiKeySource must be {Form}";
        }
    }

    /// <summary>The named blocks' key settings, by section.</summary>
    internal static IEnumerable<(string Section, string? ApiKey, string? Source)> Blocks(IronHiveConfig config) =>
    [
        ("gpuStack", config.GpuStack.ApiKey, config.GpuStack.ApiKeySource),
        ("openaiCompatible", config.OpenAICompatible.ApiKey, config.OpenAICompatible.ApiKeySource),
        ("openai", config.OpenAI.ApiKey, config.OpenAI.ApiKeySource),
        ("anthropic", config.Anthropic.ApiKey, config.Anthropic.ApiKeySource),
        ("googleai", config.GoogleAI.ApiKey, config.GoogleAI.ApiKeySource),
        ("xai", config.Xai.ApiKey, config.Xai.ApiKeySource),
    ];

    /// <summary>The environment variables the configured sources read.</summary>
    internal static IReadOnlyList<string> EnvironmentVariables(IronHiveConfig config) =>
    [
        .. Blocks(config).Select(b => b.Source)
            .Concat(config.Providers.Select(p => p.ApiKeySource))
            .Where(s => s is not null && s.StartsWith(McpHeaderSources.EnvironmentPrefix, StringComparison.Ordinal))
            .Select(s => s![McpHeaderSources.EnvironmentPrefix.Length..])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal),
    ];

    // The prefix first: a header source may put a scheme word before the source, a key may not.
    private static bool TryParse(string text, [NotNullWhen(true)] out IMcpHeaderValueSource? source)
    {
        source = null;
        return (text.StartsWith(McpHeaderSources.EnvironmentPrefix, StringComparison.Ordinal)
                || text.StartsWith(McpHeaderSources.FilePrefix, StringComparison.Ordinal))
            && McpHeaderSources.TryParse(text, out source, out _);
    }
}
