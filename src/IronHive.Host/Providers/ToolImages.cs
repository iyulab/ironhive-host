using IronHive.Abstractions.Messages;
using IronHive.Providers.Anthropic;
using IronHive.Providers.GoogleAI;
using IronHive.Providers.OpenAI;
using Microsoft.Extensions.AI;
using TokenMeter;

namespace IronHive.Host.Providers;

/// <summary>
/// Whether an image a tool returns reaches the model. Two things decide it: the provider's wire has to carry it - Anthropic, OpenAI's
/// Responses API and Gemini do; Chat Completions only where the configuration sends it in a user message
/// (<c>carryToolImages</c>) - and the model has to read images.
/// </summary>
public static class ToolImages
{
    /// <summary>
    /// <see langword="true"/> when <paramref name="client"/> carries tool images and nothing says that <paramref name="modelId"/>
    /// does not read them. A model the catalog does not know is taken at the configuration's word.
    /// </summary>
    public static bool AreShown(IChatClient client, string? modelId)
    {
        ArgumentNullException.ThrowIfNull(client);
        var carried = client.GetService<Carried>() is not null
            || client.GetService<IMessageGenerator>() is AnthropicMessageGenerator or OpenAIMessageGenerator or GoogleAIMessageGenerator;
        return carried && (modelId is null ? null : ModelCatalog.FindModel(modelId))?.SupportsImageInput != false;
    }

    /// <summary>Marks a Chat Completions client that is configured to send tool images in a user message.</summary>
    internal static IChatClient Carrying(IChatClient client) => new MarkedClient(client);

    internal sealed class Carried;

    private sealed class MarkedClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        private static readonly Carried Mark = new();

        public override object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType == typeof(Carried) ? Mark : base.GetService(serviceType, serviceKey);
    }
}
