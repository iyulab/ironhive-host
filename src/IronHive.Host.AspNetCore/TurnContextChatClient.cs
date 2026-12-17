using Microsoft.Extensions.AI;

namespace IronHive.Host.AspNetCore;

/// <summary>
/// Puts the host's context for one turn in front of the conversation of every model call, after the system text. It sits
/// outside function invocation, below the agent: the agent's history, and so the conversation the page gets back, never
/// holds it.
/// </summary>
internal sealed class TurnContextChatClient(IChatClient innerClient, IReadOnlyList<AIContent> context) : DelegatingChatClient(innerClient)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(WithContext(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(WithContext(messages), options, cancellationToken);

    private List<ChatMessage> WithContext(IEnumerable<ChatMessage> messages)
    {
        var conversation = messages.ToList();
        var first = conversation.FindIndex(m => m.Role != ChatRole.System);
        conversation.Insert(first < 0 ? conversation.Count : first, new ChatMessage(ChatRole.User, [.. context]));
        return conversation;
    }
}
