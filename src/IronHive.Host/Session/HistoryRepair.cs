using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

/// <summary>
/// Makes a restored conversation valid for the next model request. A transcript can end - or pause - on a tool call nobody
/// answered: the server stopped while a turn still waited for the client's tools. A provider refuses a history with such a
/// call, so the call is closed with a failed result before the history goes to the loop.
/// </summary>
public static class HistoryRepair
{
    /// <summary>What the model reads for a call that was left unanswered when the server stopped.</summary>
    internal const string StoppedText = "The server stopped before the client answered this call, so it was not run.";

    /// <summary>
    /// Closes every tool call of <paramref name="history"/> that has no result - right after the assistant message that made it
    /// (and the results already there) - with a failed result. Returns <paramref name="history"/> itself when nothing is open.
    /// </summary>
    /// <param name="history">The restored messages.</param>
    /// <param name="skipCallIds">Calls that are legitimately open and stay so: those waiting for an approval a restarted
    /// server offers again (<see cref="SuspendedTurnResumer"/>), which writes their results itself.</param>
    public static IReadOnlyList<ChatMessage> CloseUnansweredCalls(IReadOnlyList<ChatMessage> history, IEnumerable<string> skipCallIds)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(skipCallIds);

        var skip = new HashSet<string>(skipCallIds, StringComparer.Ordinal);
        var output = new List<ChatMessage>(history.Count + 1);
        var changed = false;
        for (var i = 0; i < history.Count; i++)
        {
            var message = history[i];
            output.Add(message);
            var calls = message.Role == ChatRole.Assistant
                ? message.Contents.OfType<FunctionCallContent>().Select(c => c.CallId).ToList()
                : [];
            if (calls.Count == 0)
            {
                continue;
            }

            // The results that follow answer this message's calls
            var answered = new HashSet<string>(StringComparer.Ordinal);
            while (i + 1 < history.Count && history[i + 1].Role == ChatRole.Tool)
            {
                i++;
                output.Add(history[i]);
                foreach (var result in history[i].Contents.OfType<FunctionResultContent>())
                {
                    answered.Add(result.CallId);
                }
            }

            var missing = calls.Where(id => !answered.Contains(id) && !skip.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            output.Add(new ChatMessage(ChatRole.Tool, [.. missing.Select(id => (AIContent)new FunctionResultContent(id, StoppedText)
            {
                Exception = new InvalidOperationException(StoppedText),
            })]));
            changed = true;
        }

        return changed ? output : history;
    }
}
