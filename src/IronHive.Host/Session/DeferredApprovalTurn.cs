using System.Runtime.CompilerServices;
using System.Text.Json;
using IronHive.Agent.Invocation;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

/// <summary>
/// The turn a deferred approval's answer opens (<see cref="HitlBridge.DeferAfter"/>). The request is settled first - an
/// answer is used once, even when the process stops before the call finishes - then the call runs through the loop's tool
/// pipeline with the answer given to the bridge in advance (so the gate, the guards and the tool behave as in a live turn),
/// its outcome is relayed as the call's result (a second <c>tool_end</c> for the same call id), and the model is told the
/// outcome in a message and goes on from there.
/// </summary>
public static class DeferredApprovalTurn
{
    /// <summary>
    /// Runs the deferred call and the turn that tells the model its outcome.
    /// </summary>
    /// <param name="loop">The session's loop.</param>
    /// <param name="outcome">The answer (or expiry) the bridge handed to the runner.</param>
    /// <param name="bridge">The approval bridge.</param>
    /// <param name="recorder">The session's recorder, when the session is recorded; the message and the turn are written
    /// like any other.</param>
    /// <param name="tools">The loop's tools, to find the call's function.</param>
    /// <param name="pipeline">The loop's tool pipeline; without one, an approved call runs its function directly.</param>
    /// <param name="cancellationToken">Cancels the turn.</param>
    public static async IAsyncEnumerable<AgentResponseChunk> RunAsync(
        IAgentLoop loop,
        DeferredApproval outcome,
        HitlBridge bridge,
        SessionTurnRecorder? recorder,
        IReadOnlyList<AITool> tools,
        ToolInvocationPipeline? pipeline,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(tools);

        var wait = outcome.Wait;
        var approved = outcome.Answer.Approved && !outcome.Expired;
        if (approved && cancellationToken.IsCancellationRequested)
        {
            // Nothing ran, so the answer is not used up: the request waits again, here and on record
            bridge.ReopenDeferred(wait);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (bridge.WaitLog is { } log)
        {
            try
            {
                await log.SettledAsync(wait.RequestId, CancellationToken.None);
            }
            catch when (approved)
            {
                // Not closed on record, and not run: it still waits
                bridge.ReopenDeferred(wait);
                throw;
            }
        }

        string output;
        bool isError;
        var awaitingInput = false;
        var cancelled = false;
        var unconfirmed = false;
        ToolCallRefusalKind? refusal = null;
        try
        {
            var ran = await ApprovedCall.RunAsync(wait, outcome.Answer, bridge, tools, pipeline, cancellationToken);
            (output, isError, awaitingInput, refusal, unconfirmed) =
                (ran.Output, ran.IsError, ran.AwaitingInput, ran.Refusal, ran.Unconfirmed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            isError = true;
            output = approved
                ? "The turn was cancelled while the call ran; it is not confirmed what it did."
                : "The turn was cancelled; the call did not run.";
        }

        var status = awaitingInput ? CallOutcomeCodes.AwaitingInput
            : outcome.Expired || (cancelled && !approved) ? CallOutcomeCodes.NotRun
            : cancelled || unconfirmed ? CallOutcomeCodes.Unconfirmed
            : refusal is { } kind ? CallOutcomes.Of(kind)
            : isError ? CallOutcomeCodes.Failed
            : CallOutcomeCodes.Finished;
        var result = new AgentResponseChunk
        {
            ToolResult = new ToolCallResult
            {
                CallId = wait.ToolUseId,
                ToolName = wait.Tool,
                Arguments = wait.Arguments is { } args ? args.GetRawText() : "{}",
                Result = output,
                Success = !isError,
                RefusalKind = refusal,
            }
        };

        var note = Note(wait, outcome.Expired, status, refusal, output);
        var kept = new CallOutcome
        {
            CallId = wait.ToolUseId,
            Tool = wait.Tool,
            Status = status,
            Refusal = awaitingInput ? ToolRefusalCodes.AwaitingInput
                : refusal is { } refused ? AgentResponseMapper.WireName(refused) : null,
        };
        var modelTurnRan = false;
        await foreach (var chunk in CallOutcomes.TellAsync(loop, recorder, result, note, kept, cancelled, cancellationToken))
        {
            modelTurnRan |= !ReferenceEquals(chunk, result);
            yield return chunk;
        }

        // The outcome is out and kept; a turn cancelled before the model heard of it still ends as cancelled (a cancel that
        // lands after the model's turn finished must not end it a second time)
        if (!modelTurnRan)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The message that tells the model what became of its deferred call.</summary>
    internal static string Note(ApprovalWaitEntry wait, bool expired, string status, ToolCallRefusalKind? refusal, string output)
    {
        var what = status switch
        {
            CallOutcomeCodes.AwaitingInput =>
                "It was approved and started, and now waits for the person to answer a question from the server. It has not finished.",
            CallOutcomeCodes.NotRun => expired ? "No answer came in time, so it did not run." : "It did not run.",
            CallOutcomeCodes.Unconfirmed =>
                "It was approved and started, and ended without a confirmed outcome; it is not confirmed what it did.",
            CallOutcomeCodes.Failed => "It was approved and ran, and failed.",
            _ => refusal == ToolCallRefusalKind.ResultWithheld
                ? "It was approved and ran; its result was withheld."
                : "It was approved and has now run.",
        };
        return $"[Approval outcome] Your earlier call to {wait.Tool} (call {wait.ToolUseId}) was waiting for approval. {what}\n"
            + $"Result:\n{output}";
    }
}
