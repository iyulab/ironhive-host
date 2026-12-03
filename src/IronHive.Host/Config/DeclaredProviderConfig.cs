using IronHive.Host.Providers;
using IronHive.Providers.Declarations;

namespace IronHive.Host.Config;

/// <summary>
/// One entry of the <c>providers:</c> list of <see cref="IronHiveConfig"/>: a provider declared as data - any number of them,
/// each named by its <see cref="Id"/> (<c>--provider &lt;id&gt;</c>), none of them tied to a fixed block. The fields are those of
/// <see cref="ProviderDeclaration"/> plus the <see cref="Model"/> the provider answers with by default.
/// </summary>
public class DeclaredProviderConfig
{
    /// <summary>The provider's name: <c>--provider</c>, <c>advisor.provider</c>. Not the name of a built-in block or one of its aliases, and unique in the list.</summary>
    public string? Id { get; set; }

    /// <summary>The wire format the server speaks: <c>OpenAIChatCompletions</c>, <c>OpenAIResponses</c>, <c>Anthropic</c> or <c>GoogleAI</c>.</summary>
    public WireFormat Wire { get; set; }

    /// <summary>The endpoint, as the server documents it, version segment included (<c>https://gateway.example.com/v1</c>).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>The API key; unset for a server that takes none.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Where the key is read from on every request, for a key that rotates: <c>env:NAME</c> or <c>file:PATH</c> (the variable
    /// or file holds the key alone). Set this or <see cref="ApiKey"/>, not both. No value fails the request - nothing is sent.
    /// </summary>
    public string? ApiKeySource { get; set; }

    /// <summary>The header that carries the key, when it is not the wire's own.</summary>
    public string? KeyHeader { get; set; }

    /// <summary>The word before the key in <see cref="KeyHeader"/>; see <see cref="ProviderDeclaration.KeyScheme"/>.</summary>
    public string? KeyScheme { get; set; }

    /// <summary>Extra headers sent on every request.</summary>
    public Dictionary<string, string>? Headers { get; set; }

    /// <summary>The model used when none is chosen.</summary>
    public string? Model { get; set; }

    /// <summary>Models of this provider that are reached over another wire or endpoint, by model id.</summary>
    public Dictionary<string, ModelDeclaration>? Models { get; set; }

    /// <summary>Whether the entry is complete enough to register the provider.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Id) &&
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Model);

    /// <summary>The library declaration this entry stands for.</summary>
    /// <exception cref="InvalidOperationException">The entry takes its key from <see cref="ApiKeySource"/>, which a
    /// declaration cannot carry: build it with <see cref="CreateProvider"/>.</exception>
    public ProviderDeclaration ToDeclaration() => string.IsNullOrWhiteSpace(ApiKeySource)
        ? DeclaredProviderBuilder.Declaration(this)
        : throw new InvalidOperationException(
            $"The providers entry '{Id}' takes its key from apiKeySource, which a declaration cannot carry; use CreateProvider().");

    /// <summary>The chat client provider of a complete entry, its key read from <see cref="ApiKeySource"/> when it names one.</summary>
    public DeclaredChatClientProvider CreateProvider() => DeclaredProviderBuilder.Provider(this);
}

/// <summary>Builds what a <see cref="DeclaredProviderConfig"/> entry stands for.</summary>
internal static class DeclaredProviderBuilder
{
    public static ProviderDeclaration Declaration(DeclaredProviderConfig entry) => new()
    {
        Id = entry.Id ?? string.Empty,
        Wire = entry.Wire,
        BaseUrl = entry.BaseUrl ?? string.Empty,
        ApiKey = entry.ApiKey,
        KeyHeader = entry.KeyHeader,
        KeyScheme = entry.KeyScheme,
        Headers = entry.Headers,
        Models = entry.Models,
    };

    public static DeclaredChatClientProvider Provider(DeclaredProviderConfig entry) =>
        ProviderKeySource.Resolver(entry.Id?.Trim() ?? "providers", entry.ApiKeySource) is { } keySource
            ? new DeclaredChatClientProvider(Declaration(entry), entry.Model!, keySource)
            : new DeclaredChatClientProvider(Declaration(entry), entry.Model!);
}
