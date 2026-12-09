using System.Text.Json;
using IronHive.Host.Protocol;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Server;

/// <summary>The bounds a server puts on a conversation the client holds (<see cref="HistoryMessage"/>).</summary>
/// <remarks>
/// The history arrives with every turn and is untrusted input, so it is bounded rather than passed through. A history past a
/// bound is refused with <see cref="InvalidClientHistoryException"/>, never trimmed: trimming would change what the model
/// reads without the client knowing.
/// </remarks>
public sealed class ClientHistoryLimits
{
    /// <summary>How many messages a history may hold. Default 256.</summary>
    public int MaxMessages { get; init; } = 256;

    /// <summary>
    /// How many characters a history may hold in all: text, call ids, tool names, call arguments (as JSON text) and results.
    /// Default 1,000,000.
    /// </summary>
    public int MaxCharacters { get; init; } = 1_000_000;
}

/// <summary>
/// A conversation the client holds was refused (<see cref="ClientHistory.ToChatMessages"/>). It reaches the client as an
/// <see cref="ErrorEvent"/> coded <see cref="ErrorCodes.InvalidHistory"/>; the turn does not start and nothing in the history
/// runs.
/// </summary>
public sealed class InvalidClientHistoryException : ArgumentException
{
    /// <summary>Creates the exception with the reason, which names the message or call at fault.</summary>
    public InvalidClientHistoryException(string message)
        : base(message, "history")
    {
    }
}

/// <summary>
/// Reads a conversation a client holds into the messages an agent loop takes, and writes the loop's messages back, for a
/// server that keeps no history of its own: the page sends the conversation with every turn and gets the grown one back.
/// </summary>
/// <remarks>
/// <para>
/// The history is checked as untrusted input before anything uses it: only user, assistant and tool messages (no system
/// content from the client); every call has exactly one result in the tool messages right after it, and no result stands
/// without its call; call ids are unique; and the bounds of <see cref="ClientHistoryLimits"/> hold. These are the rules a
/// <see cref="ToolResultRequest"/> is held to, applied to the whole conversation.
/// </para>
/// <para>
/// The calls the last assistant message left open are allowed only when this request answers them, exactly (the same rule
/// as <see cref="ErrorCodes.HostResultsMismatch"/>). The answer is appended, so the messages returned never end on an open
/// call - which is why no call found in a client's history is ever run by the server.
/// </para>
/// </remarks>
public static class ClientHistory
{
    /// <summary>
    /// Checks <paramref name="history"/> and turns it into the messages an agent loop takes, with <paramref name="answering"/>
    /// (the results this request carries) appended as the answer to the calls the history left open.
    /// </summary>
    /// <param name="history">The conversation the client sent; <see langword="null"/> or empty for a first turn.</param>
    /// <param name="limits">The bounds; <see langword="null"/> for the defaults.</param>
    /// <param name="answering">The results of this request (a <see cref="ToolResultRequest"/>'s), when it answers the calls the
    /// history's last assistant message left open; <see langword="null"/> or empty for a request that answers none.</param>
    /// <param name="answerableTools">The tools the client runs this turn (the names of its <see cref="TurnOptions.HostTools"/>):
    /// <paramref name="answering"/> may close only calls of these. A call of a tool the server runs is never answered by the
    /// client. <see langword="null"/> or empty: the request answers nothing.</param>
    /// <exception cref="InvalidClientHistoryException">The history, or its answer, is refused.</exception>
    public static IReadOnlyList<ChatMessage> ToChatMessages(
        IReadOnlyList<HistoryMessage?>? history,
        ClientHistoryLimits? limits = null,
        IReadOnlyList<HostToolResult?>? answering = null,
        IReadOnlyCollection<string>? answerableTools = null)
    {
        limits ??= new ClientHistoryLimits();
        history ??= [];
        if (history.Count > limits.MaxMessages)
        {
            throw new InvalidClientHistoryException($"The history holds {history.Count} messages; the server takes at most {limits.MaxMessages}.");
        }

        var messages = new List<ChatMessage>(history.Count + 1);
        var seenCalls = new HashSet<string>(StringComparer.Ordinal);
        var toolOf = new Dictionary<string, string>(StringComparer.Ordinal);
        // The calls of the last assistant message that have no result yet, in the order the model made them
        var open = new List<string>();
        long characters = 0;

        for (var i = 0; i < history.Count; i++)
        {
            var message = history[i] ?? throw new InvalidClientHistoryException($"Message {i} is empty.");
            characters += (message.Text?.Length ?? 0);

            switch (message.Role)
            {
                case HistoryRoles.User:
                    RequireClosed(open, i, "a user message");
                    RequireNone(message.Calls, i, "calls", message.Role);
                    RequireNone(message.Results, i, "results", message.Role);
                    if (string.IsNullOrEmpty(message.Text))
                    {
                        throw new InvalidClientHistoryException($"Message {i} is a user message without text.");
                    }

                    messages.Add(new ChatMessage(ChatRole.User, message.Text));
                    break;

                case HistoryRoles.Assistant:
                    RequireClosed(open, i, "an assistant message");
                    RequireNone(message.Results, i, "results", message.Role);
                    var calls = message.Calls ?? [];
                    if (string.IsNullOrEmpty(message.Text) && calls.Count == 0)
                    {
                        throw new InvalidClientHistoryException($"Message {i} is an assistant message with neither text nor calls.");
                    }

                    var contents = new List<AIContent>(calls.Count + 1);
                    if (!string.IsNullOrEmpty(message.Text))
                    {
                        contents.Add(new TextContent(message.Text));
                    }

                    foreach (var call in calls)
                    {
                        if (call is null || string.IsNullOrEmpty(call.CallId) || string.IsNullOrEmpty(call.Tool))
                        {
                            throw new InvalidClientHistoryException($"Message {i} has a call without an id or a tool name.");
                        }

                        if (!seenCalls.Add(call.CallId))
                        {
                            throw new InvalidClientHistoryException($"Call {call.CallId} appears more than once in the history.");
                        }

                        toolOf[call.CallId] = call.Tool;
                        characters += call.CallId.Length + call.Tool.Length;
                        contents.Add(new FunctionCallContent(call.CallId, call.Tool, Arguments(call, i, ref characters)));
                        open.Add(call.CallId);
                    }

                    messages.Add(new ChatMessage(ChatRole.Assistant, contents));
                    break;

                case HistoryRoles.Tool:
                    RequireNone(message.Calls, i, "calls", message.Role);
                    if (!string.IsNullOrEmpty(message.Text))
                    {
                        throw new InvalidClientHistoryException($"Message {i} is a tool message with text; a tool message carries results only.");
                    }

                    var results = message.Results ?? [];
                    if (results.Count == 0)
                    {
                        throw new InvalidClientHistoryException($"Message {i} is a tool message without results.");
                    }

                    var resultContents = new List<AIContent>(results.Count);
                    foreach (var result in results)
                    {
                        if (result is null || string.IsNullOrEmpty(result.CallId))
                        {
                            throw new InvalidClientHistoryException($"Message {i} has a result without a call id.");
                        }

                        if (!open.Remove(result.CallId))
                        {
                            throw new InvalidClientHistoryException(seenCalls.Contains(result.CallId)
                                ? $"Message {i} answers call {result.CallId} again, or after another message came between."
                                : $"Message {i} answers call {result.CallId}, which no earlier assistant message made.");
                        }

                        characters += result.CallId.Length + (result.Output?.Length ?? 0);
                        resultContents.Add(Result(result));
                    }

                    messages.Add(new ChatMessage(ChatRole.Tool, resultContents));
                    break;

                default:
                    throw new InvalidClientHistoryException(
                        $"Message {i} has the role '{message.Role}'; a client's history takes only {HistoryRoles.User}, {HistoryRoles.Assistant} and {HistoryRoles.Tool}.");
            }

            if (characters > limits.MaxCharacters)
            {
                throw new InvalidClientHistoryException($"The history holds more than {limits.MaxCharacters} characters, the most the server takes.");
            }
        }

        var answer = (answering ?? []).ToList();
        if (open.Count == 0 && answer.Count == 0)
        {
            return messages;
        }

        if (Mismatch(open, answer) is { } problem)
        {
            throw new InvalidClientHistoryException(problem);
        }

        var answerable = answerableTools ?? [];
        var notTheClients = open.Where(id => !answerable.Contains(toolOf[id], StringComparer.Ordinal)).ToList();
        if (notTheClients.Count > 0)
        {
            throw new InvalidClientHistoryException(
                $"Call {string.Join(", ", notTheClients.Select(id => $"{id} ({toolOf[id]})"))} is not a call of a tool the client runs this turn; " +
                "the client answers only the calls of the tools it declares.");
        }

        foreach (var result in answer)
        {
            characters += result!.CallId.Length + (result.Output?.Length ?? 0);
        }

        if (characters > limits.MaxCharacters)
        {
            throw new InvalidClientHistoryException($"The history and its answer hold more than {limits.MaxCharacters} characters, the most the server takes.");
        }

        // In the order the model made the calls, as the host's own turns record them
        var byId = answer.ToDictionary(r => r!.CallId, StringComparer.Ordinal);
        messages.Add(new ChatMessage(ChatRole.Tool, [.. open.Select(id => Result(byId[id]!))]));
        return messages;
    }

    /// <summary>
    /// Writes an agent loop's messages as the conversation the client holds: text, calls and results. System messages are
    /// left out (the server supplies its own on every turn), and so is everything else a client cannot send back (the model's
    /// reasoning, usage, provider data); a message left with nothing is dropped.
    /// </summary>
    /// <param name="messages">The loop's history after the turn.</param>
    public static IReadOnlyList<HistoryMessage> FromChatMessages(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var history = new List<HistoryMessage>();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.User)
            {
                if (Text(message) is { Length: > 0 } text)
                {
                    history.Add(new HistoryMessage(HistoryRoles.User, text));
                }
            }
            else if (message.Role == ChatRole.Assistant)
            {
                var calls = message.Contents.OfType<FunctionCallContent>()
                    .Select(c => new HistoryCall(c.CallId, c.Name, c.Arguments is null ? null : JsonSerializer.SerializeToElement(c.Arguments, AIJsonUtilities.DefaultOptions)))
                    .ToList();
                var text = Text(message);
                if (text.Length > 0 || calls.Count > 0)
                {
                    history.Add(new HistoryMessage(HistoryRoles.Assistant, text.Length > 0 ? text : null, calls.Count > 0 ? calls : null));
                }
            }
            else if (message.Role == ChatRole.Tool)
            {
                var results = message.Contents.OfType<FunctionResultContent>()
                    .Select(r => new HostToolResult(r.CallId, ResultText(r.Result), r.Exception is not null))
                    .ToList();
                if (results.Count > 0)
                {
                    history.Add(new HistoryMessage(HistoryRoles.Tool, Results: results));
                }
            }
        }

        return history;
    }

    private static string Text(ChatMessage message) =>
        string.Concat(message.Contents.OfType<TextContent>().Select(t => t.Text));

    private static string ResultText(object? result) => result switch
    {
        null => string.Empty,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString() ?? string.Empty,
        _ => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions),
    };

    private static FunctionResultContent Result(HostToolResult result) => new(result.CallId, result.Output ?? string.Empty)
    {
        Exception = result.IsError ? new HostToolFailedException(result.Output ?? string.Empty) : null,
    };

    private static Dictionary<string, object?>? Arguments(HistoryCall call, int index, ref long characters)
    {
        if (call.Input is not { } input || input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        if (input.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidClientHistoryException($"Message {index}: the input of call {call.CallId} is not a JSON object.");
        }

        var raw = input.GetRawText();
        characters += raw.Length;
        return JsonSerializer.Deserialize<Dictionary<string, object?>>(raw, AIJsonUtilities.DefaultOptions);
    }

    private static void RequireClosed(List<string> open, int index, string what)
    {
        if (open.Count > 0)
        {
            throw new InvalidClientHistoryException(
                $"Message {index} is {what}, but call {string.Join(", ", open)} has no result; every call is answered in the tool messages right after it.");
        }
    }

    private static void RequireNone<T>(IReadOnlyList<T>? items, int index, string what, string role)
    {
        if (items is { Count: > 0 })
        {
            throw new InvalidClientHistoryException($"Message {index} is a {role} message with {what}.");
        }
    }

    private static string? Mismatch(List<string> open, List<HostToolResult?> answer)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var repeated = new List<string>();
        var empty = 0;
        foreach (var result in answer)
        {
            if (result is null || string.IsNullOrEmpty(result.CallId))
            {
                empty++;
            }
            else if (!seen.Add(result.CallId))
            {
                repeated.Add(result.CallId);
            }
        }

        var missing = open.Where(id => !seen.Contains(id)).ToList();
        var unknown = seen.Where(id => !open.Contains(id, StringComparer.Ordinal)).ToList();
        if (missing.Count == 0 && unknown.Count == 0 && repeated.Count == 0 && empty == 0)
        {
            return null;
        }

        var parts = new List<string>
        {
            open.Count == 0
                ? "The history leaves no call open, so this request has nothing to answer."
                : $"The request must answer every call the history left open exactly once (open: {string.Join(", ", open)}).",
        };
        if (open.Count > 0 && missing.Count > 0)
        {
            parts.Add($"Missing: {string.Join(", ", missing)}.");
        }

        if (unknown.Count > 0)
        {
            parts.Add($"Not open: {string.Join(", ", unknown)}.");
        }

        if (repeated.Count > 0)
        {
            parts.Add($"Repeated: {string.Join(", ", repeated)}.");
        }

        if (empty > 0)
        {
            parts.Add("An entry is empty.");
        }

        return string.Join(' ', parts);
    }
}
