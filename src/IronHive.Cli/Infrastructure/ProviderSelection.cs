using IronHive.Host.Config;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// The provider and model the command line names, read before the configuration registers the providers: a provider block
/// without a model is not registered, so a model given only with <c>-m</c> would arrive too late.
/// </summary>
internal sealed record ProviderSelection(string? Provider, string? Model)
{
    /// <summary>Reads <c>--provider</c> and <c>-m|--model</c> from the command-line tokens, as the parser will read them.</summary>
    public static ProviderSelection From(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string? provider = null;
        string? model = null;
        var tokens = PromptArguments.Normalize([.. arguments]).ToList();
        for (var i = 0; i < tokens.Count && tokens[i] != "--"; i++)
        {
            if (WorkspaceConfigPolicy.TryReadValue(tokens, ref i, "--provider", out var value))
            {
                provider = value;
            }
            else if (WorkspaceConfigPolicy.TryReadValue(tokens, ref i, "--model", out value)
                || WorkspaceConfigPolicy.TryReadValue(tokens, ref i, "-m", out value))
            {
                model = value;
            }
            else if (tokens[i] is "-p" or "--prompt" or "--instructions" or "--commit-message")
            {
                // Its value is text, whatever it looks like.
                i++;
            }
        }

        return new ProviderSelection(provider, model);
    }

    /// <summary>
    /// Gives the block of the named provider the model of the command line when the configuration sets none. A block with a
    /// model keeps it: the command line's model then applies to the calls of this run, as before.
    /// </summary>
    public void Complete(IronHiveConfig config)
    {
        if (!string.IsNullOrWhiteSpace(Provider) && !string.IsNullOrWhiteSpace(Model)
            && ProviderBlocks.Find(Provider) is { } block && string.IsNullOrWhiteSpace(block.Model(config)))
        {
            block.SetModel(config, Model.Trim());
        }
    }
}
