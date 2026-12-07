using System.Runtime.CompilerServices;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

// What became of a call whose turn went on without it: how it is judged, kept and told
internal static class CallOutcomes
{
    public static string Of(ToolCallRefusalKind kind) => kind switch
    {
        ToolCallRefusalKind.Denied or ToolCallRefusalKind.ApprovalUnavailable or ToolCallRefusalKind.Rejected
            or ToolCallRefusalKind.InvalidArguments or ToolCallRefusalKind.RepeatedCall or ToolCallRefusalKind.UnknownTool
            or ToolCallRefusalKind.AwaitingApproval => CallOutcomeCodes.NotRun,
        ToolCallRefusalKind.ResultWithheld or ToolCallRefusalKind.RepeatedResult => CallOutcomeCodes.Finished,
        ToolCallRefusalKind.RepeatedError => CallOutcomeCodes.Failed,
        // TimedOut, and any kind added later: nothing says whether it acted
        _ => CallOutcomeCodes.Unconfirmed,
    };

    // Keeps the outcome, relays the call's result, then runs the turn that tells the model. The call's wait is already closed
    // on record, so the note is written before anything that can be cancelled or abandoned: without it a restarted host would
    // read the call's placeholder - "has not run yet" - for a call that may have run. With cancelled set no turn is run.
    public static async IAsyncEnumerable<AgentResponseChunk> TellAsync(
        IAgentLoop loop,
        SessionTurnRecorder? recorder,
        AgentResponseChunk result,
        string note,
        CallOutcome outcome,
        bool cancelled,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var told = false;
        try
        {
            var unwritten = false;
            if (recorder is not null)
            {
                try
                {
                    await recorder.WriteOutcomeNoteAsync(note, outcome);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unwritten = true;
                }
            }

            yield return result;

            if (unwritten)
            {
                // Tried again now that the client has the outcome: a passing failure (the file was being read) leaves the
                // record whole, a lasting one ends the turn with its error
                await recorder!.WriteOutcomeNoteAsync(note, outcome);
            }

            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            var turn = loop.RunStreamingAsync(note, cancellationToken);
            if (recorder is not null)
            {
                turn = recorder.RecordContinuationAsync(turn, cancellationToken);
            }

            await foreach (var chunk in turn.WithCancellation(cancellationToken))
            {
                yield return chunk;
            }

            told = true;
        }
        finally
        {
            // The turn that would tell the model did not finish (cancelled, failed, or the caller stopped reading): the note
            // stays in the loop's history, so the model reads it with the next message instead of believing the call waits
            if (!told)
            {
                await KeepInHistoryAsync(loop, note);
            }
        }
    }

    private static async Task KeepInHistoryAsync(IAgentLoop loop, string note)
    {
        var history = (await loop.GetHistoryAsync(CancellationToken.None)).ToList();
        if (!history.Any(m => m.Role == ChatRole.User && string.Equals(m.Text, note, StringComparison.Ordinal)))
        {
            history.Add(new ChatMessage(ChatRole.User, note));
            await loop.InitializeHistoryAsync(history, CancellationToken.None);
        }
    }
}
