using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Tests.Mocks;

/// <summary>
/// A model that answers with the responses it was given, in order, and records what it was asked - for facts that need a
/// round with several tool calls, which <see cref="MockChatClient"/> (one call per response) cannot script.
/// </summary>
internal sealed class ScriptedChatClient(params ChatResponse[] script) : IChatClient
{
    private readonly Queue<ChatResponse> _script = new(script);

    /// <summary>The messages of every request, in order.</summary>
    public List<List<ChatMessage>> Requests { get; } = [];

    /// <summary>The tools every request offered, in order.</summary>
    public List<IList<AITool>?> OfferedTools { get; } = [];

    /// <summary>The tool mode every request carried, in order.</summary>
    public List<ChatToolMode?> ToolModes { get; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Requests.Add([.. messages]);
        ToolModes.Add(options?.ToolMode);
        OfferedTools.Add(options?.Tools is null ? null : [.. options.Tools]);
        return Task.FromResult(_script.Count > 0 ? _script.Dequeue() : throw new InvalidOperationException("The script is used up."));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    /// <summary>A model round that calls the named tools (id, name), with no arguments.</summary>
    public static ChatResponse Calls(params (string Id, string Name)[] calls) =>
        new(new ChatMessage(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.Id, c.Name, new Dictionary<string, object?>()))]))
        {
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
        };

    /// <summary>A model round that writes some text and then calls the named tools (id, name).</summary>
    public static ChatResponse SaysThenCalls(string text, params (string Id, string Name)[] calls) =>
        new(new ChatMessage(ChatRole.Assistant,
            [new TextContent(text), .. calls.Select(c => (AIContent)new FunctionCallContent(c.Id, c.Name, new Dictionary<string, object?>()))]))
        {
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
        };

    /// <summary>A model round that answers with text.</summary>
    public static ChatResponse Says(string text) =>
        new(new ChatMessage(ChatRole.Assistant, text))
        {
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
        };
}
