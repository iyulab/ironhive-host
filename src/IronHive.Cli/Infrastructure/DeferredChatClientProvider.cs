using IronHive.Agent.Providers;
using IronHive.Host.Providers;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// A configured provider that is built when it can be. One that cannot (a key source with nothing to give, a configuration
/// problem) fails the use that needs it, with the reason, instead of the program - so the commands that show and repair the
/// configuration still run. A failed build is not kept: the next use tries again.
/// </summary>
internal sealed class DeferredChatClientProvider(string name, Func<IChatClientProvider> create) : IChatClientProvider, IDisposable
{
    private readonly Lock _gate = new();
    private IChatClientProvider? _built;

    public string ProviderName => name;

    public bool IsAvailable => true;

    /// <summary>Builds the provider now when it can be; otherwise says why it cannot. Nothing is sent.</summary>
    public string? TryBuild()
    {
        try
        {
            _ = Usable();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    public async Task<IChatClient> GetChatClientAsync(string? modelOverride = null, CancellationToken cancellationToken = default) =>
        await Built().GetChatClientAsync(modelOverride, cancellationToken);

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        await Usable().CheckHealthAsync(cancellationToken);

    public async Task<IReadOnlyList<AvailableModelInfo>> GetAvailableModelsAsync(CancellationToken cancellationToken = default) =>
        await Usable().GetAvailableModelsAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_built is { } built)
        {
            await built.DisposeAsync();
        }
    }

    // A host that disposes its container synchronously must not fail on the wrapper.
    public void Dispose()
    {
        if (_built is IDisposable disposable)
        {
            disposable.Dispose();
        }
        else
        {
            _built?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    // The provider, known to work for its default model. A declared entry makes a client per model at first use and lists the
    // models it names without one, so its default model's client is made here: a key source with nothing to give, or a setting
    // its wire refuses, then fails the question too instead of listing models that cannot be used.
    private IChatClientProvider Usable()
    {
        var built = Built();
        if (built is DeclaredChatClientProvider declared)
        {
            _ = declared.GetChatClientAsync(null, CancellationToken.None).GetAwaiter().GetResult();
        }

        return built;
    }

    private IChatClientProvider Built()
    {
        lock (_gate)
        {
            return _built ??= create();
        }
    }
}

/// <summary>
/// The configured providers that could not be built when the program started: <see cref="Failures"/> by block name (or
/// <c>config.yaml</c> for a problem of the configuration itself) with the reason, and <see cref="Unusable"/> the provider
/// names and aliases that will fail when used. <c>doctor</c> and <c>models</c> report them.
/// </summary>
public sealed record ProviderStartup(IReadOnlyDictionary<string, string> Failures, IReadOnlySet<string> Unusable);
