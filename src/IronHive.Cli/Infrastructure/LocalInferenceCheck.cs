namespace IronHive.Cli.Infrastructure;

/// <summary>
/// What <c>ironhive doctor</c> says about local inference. That it is switched on says nothing about whether it runs: the model
/// may not be here yet, and the runtime may lack a library this machine does not have.
/// </summary>
internal static class LocalInferenceCheck
{
    /// <param name="remainingDownload">The bytes the first use would download; zero when all is here, null when unknown.</param>
    /// <param name="load">Loads the model, or null when a run would not use it: then only its state is told.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public static async Task<Result> RunAsync(
        Func<CancellationToken, Task<long?>> remainingDownload, Func<CancellationToken, Task>? load, CancellationToken cancellationToken)
    {
        var remaining = await remainingDownload(cancellationToken);
        if (remaining != 0)
        {
            var size = remaining is { } bytes ? LocalModelProgress.Size(bytes) : "the model (size unknown: the model host did not answer)";
            return load is null
                ? new Result($"not downloaded; not in use while a remote provider is configured (first use downloads {size})")
                : new Result($"not downloaded and not tested: the first run downloads {size}", IsWarning: true,
                    Recommendation: "Run once with network access to download the local model, then run doctor again to test it");
        }

        if (load is null)
        {
            return new Result("downloaded; not in use while a remote provider is configured");
        }

        try
        {
            await load(cancellationToken);
            return new Result("the local model loads");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new Result($"the local model does not load: {ex.Message}", Failed: true,
                Recommendation: "Fix what keeps the local model from loading, or configure a remote provider");
        }
    }

    internal sealed record Result(string Text, bool Failed = false, bool IsWarning = false, string? Recommendation = null);
}
