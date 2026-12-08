using IronHive.Agent.Loop;

namespace IronHive.Host.Server;

/// <summary>
/// Where <see cref="HostToolTurns"/> writes the turns it runs, so a stored conversation has an answer for every call
/// (<c>SessionTurnRecorder</c> in <c>IronHive.Host</c> writes them to a session).
/// </summary>
public interface ITurnRecorder
{
    /// <summary>
    /// The tools the client declared for the turn being recorded; set before each turn. A call to one of them that ends the
    /// turn without an outcome stays open: its result follows through <see cref="WriteHostResultAsync"/>.
    /// </summary>
    IReadOnlySet<string> HostToolNames { get; set; }

    /// <summary>Passes a turn's stream through unchanged while writing it.</summary>
    /// <param name="userPrompt">The message the turn answers, as the model received it.</param>
    /// <param name="chunks">The turn's stream.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    IAsyncEnumerable<AgentResponseChunk> RecordAsync(
        string userPrompt, IAsyncEnumerable<AgentResponseChunk> chunks, CancellationToken cancellationToken = default);

    /// <summary>Passes the rest of a turn through while writing it: it answers tool results already written, with no new user message.</summary>
    /// <param name="chunks">The continuation's stream.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    IAsyncEnumerable<AgentResponseChunk> RecordContinuationAsync(
        IAsyncEnumerable<AgentResponseChunk> chunks, CancellationToken cancellationToken = default);

    /// <summary>Writes the result of a call the client runs, or the failure the host closed the call with.</summary>
    /// <param name="callId">The call's id.</param>
    /// <param name="output">The text the model reads.</param>
    /// <param name="isError">Whether the call failed.</param>
    /// <param name="refusal">Why the call did not run (<see cref="Protocol.ToolRefusalCodes"/>), or null.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task WriteHostResultAsync(
        string callId, string output, bool isError, string? refusal = null, CancellationToken cancellationToken = default);
}
