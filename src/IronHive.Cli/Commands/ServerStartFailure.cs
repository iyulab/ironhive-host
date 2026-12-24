using IronHive.Host.Config;
using IronHive.Host.Protocol;
using IronHive.Host.Server;

namespace IronHive.Cli.Commands;

/// <summary>
/// <c>run --server</c> that fails before its loop starts. In server mode stdout is the protocol channel, so the failure is
/// one <see cref="ErrorEvent"/> coded <see cref="ErrorCodes.StartFailed"/> (a client that reads every stdout line as a wire
/// event gets the reason instead of a parser error) and the human sentence goes to stderr.
/// </summary>
internal static class ServerStartFailure
{
    /// <summary>Writes the failure: the <c>error</c> event to <paramref name="stdout"/>, the sentence to <paramref name="stderr"/>.</summary>
    public static async Task ReportAsync(Exception failure, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
    {
        await AgentServerRunner.WriteEventAsync(
            stdout, new ErrorEvent(failure.Message) { Code = ErrorCodes.StartFailed }, cancellationToken: cancellationToken);
        await stderr.WriteLineAsync($"Error: {failure.Message}");
    }

    /// <summary>
    /// Says why <c>--provider</c> names a provider the run cannot use when it is one of the built-in blocks that is not
    /// configured; null when the name is not such a block or the block is complete. Without it the failure reads «Provider
    /// 'x' not found. Available: …», which names neither the block nor what it lacks.
    /// </summary>
    public static string? UnconfiguredProviderMessage(string? provider, IronHiveConfig? config)
    {
        if (config is null || string.IsNullOrWhiteSpace(provider) || ProviderBlocks.Find(provider) is not { } block || block.IsConfigured(config))
        {
            return null;
        }

        var lacks = string.IsNullOrWhiteSpace(block.Model(config))
            ? $"its model is not set (-m, 'model' under '{block.Section}' in config.yaml, or the provider's *_MODEL variable)"
            : $"its settings under '{block.Section}' in config.yaml (or the provider's environment variables) are incomplete";
        return $"Provider '{block.Name}' is built in but not configured: {lacks}.";
    }
}
