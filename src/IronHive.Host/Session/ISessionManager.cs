using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

/// <summary>
/// Manages conversation sessions with JSONL transcript persistence.
/// Compatible with Claude Code session format for interoperability.
/// </summary>
public interface ISessionManager
{
    /// <summary>
    /// Creates a new session for the given project path.
    /// </summary>
    /// <param name="projectPath">The project root directory</param>
    /// <param name="model">The model ID being used</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The newly created session</returns>
    Task<Session> CreateSessionAsync(string projectPath, string model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the session with this ID — loading it when it exists, creating it under this ID when it does not. The
    /// resume key of a long-running process: restarting with the same ID continues the same session.
    /// </summary>
    /// <param name="sessionId">The session ID: letters, digits, '-' and '_' (at most 128).</param>
    /// <param name="projectPath">The project root directory, used when the session is created.</param>
    /// <param name="model">The model ID, used when the session is created.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The existing or new session.</returns>
    /// <exception cref="ArgumentException">The ID is not a valid session ID.</exception>
    Task<Session> OpenSessionAsync(string sessionId, string projectPath, string model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads an existing session by its ID.
    /// </summary>
    /// <param name="sessionId">The session ID to load</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The loaded session, or null if not found</returns>
    Task<Session?> LoadSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recent session for a project.
    /// </summary>
    /// <param name="projectPath">The project root directory</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The latest session, or null if none exists</returns>
    Task<Session?> GetLatestSessionAsync(string projectPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a session's transcript entries in the order they were recorded — the conversation as it was stored, before it
    /// is turned into model context. Read-only. An implementation that cannot read its store back throws
    /// <see cref="NotSupportedException"/> (the default).
    /// </summary>
    /// <param name="session">The session to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<TranscriptEntry>> ReadTranscriptAsync(Session session, CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} cannot read a session transcript back.");

    /// <summary>
    /// Lists all sessions for a project.
    /// </summary>
    /// <param name="projectPath">The project root directory</param>
    /// <param name="limit">Maximum number of sessions to return</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of sessions, newest first</returns>
    Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(string projectPath, int limit = 10, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a user message to the session transcript.
    /// </summary>
    Task SaveUserMessageAsync(Session session, string content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a user message with the id its client gave it (<see cref="UserMessageEntry.Id"/>). A manager that keeps no ids
    /// saves the message without it (the default).
    /// </summary>
    Task SaveUserMessageAsync(Session session, string content, string? messageId, CancellationToken cancellationToken) =>
        SaveUserMessageAsync(session, content, cancellationToken);

    /// <summary>
    /// Saves that a server took a message from its input (<see cref="MessageAcceptedEntry"/>), possibly while a turn is being
    /// written. A manager that keeps no such entries loses a waiting message when the process is killed (the default).
    /// </summary>
    Task SaveMessageAcceptedAsync(Session session, MessageAcceptedEntry accepted, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Saves that the turn of an accepted message began (<see cref="MessageStartedEntry"/>).</summary>
    Task SaveMessageStartedAsync(Session session, string messageId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Saves an assistant message to the session transcript.
    /// </summary>
    Task SaveAssistantMessageAsync(Session session, string content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a tool use to the session transcript.
    /// </summary>
    Task SaveToolUseAsync(Session session, string tool, object input, string toolUseId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a tool result to the session transcript. <paramref name="refusal"/> is the
    /// <see cref="IronHive.Host.Protocol.ToolRefusalCodes"/> value of a call that has no ordinary result.
    /// </summary>
    Task SaveToolResultAsync(
        Session session, string toolUseId, string output, bool isError = false, string? refusal = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a message the engine wrote to the model about a call its turn went on without. It restores as a user message
    /// and reads back to a client as the engine's own entry.
    /// </summary>
    Task SaveCallOutcomeAsync(Session session, string content, CallOutcome outcome, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a tool call that waits for a human answer (<see cref="ApprovalWaitEntry"/>). The call itself is saved with
    /// <see cref="SaveToolUseAsync"/> first.
    /// </summary>
    Task SaveApprovalWaitAsync(Session session, ApprovalWaitEntry wait, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves that the approval request <paramref name="requestId"/> was settled (<see cref="ApprovalClosedEntry"/>).
    /// </summary>
    Task SaveApprovalClosedAsync(Session session, string requestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The approval waits of the session that were never settled - calls a previous process was waiting on when it
    /// stopped - oldest first. A wait whose call already has a result in the transcript is returned with
    /// <see cref="ApprovalWaitEntry.Deferred"/> set: the turn went on without it, and its answer opens a later turn; an
    /// implementation of its own must set it the same way, or the resumed wait's result is appended to history twice.
    /// </summary>
    Task<IReadOnlyList<ApprovalWaitEntry>> GetPendingApprovalsAsync(Session session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a call that is waiting for a person's answer to an MCP server's question (<see cref="AwaitingInputEntry"/>), so a
    /// restarted host can offer the question again. A manager that keeps no such entries loses them on restart (the default).
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="awaiting">The released call.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task SaveAwaitingInputAsync(Session session, AwaitingInputEntry awaiting, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// The session's released calls that were not settled (<see cref="SaveApprovalClosedAsync"/> with their request id).
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<AwaitingInputEntry>> GetPendingAwaitingInputsAsync(Session session, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AwaitingInputEntry>>([]);

    /// <summary>
    /// Restores the conversation context from a session.
    /// </summary>
    /// <param name="session">The session to restore</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of chat messages for context</returns>
    Task<IReadOnlyList<ChatMessage>> RestoreContextAsync(Session session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forks a session, creating a new session with the same history up to a point.
    /// </summary>
    /// <param name="session">The session to fork</param>
    /// <param name="forkPoint">Optional entry index to fork from (default: latest)</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new forked session</returns>
    Task<Session> ForkSessionAsync(Session session, int? forkPoint = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a session as ended.
    /// </summary>
    /// <param name="session">The session to end</param>
    /// <param name="reason">The reason for ending (user_exit, error, etc.)</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task EndSessionAsync(Session session, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes everything stored about a session: its transcript, its delegated agents' files and its execution log.
    /// </summary>
    /// <param name="sessionId">The session ID to delete</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="IOException">A server still runs the session or another process has its files open; the session is still there.</exception>
    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents a conversation session.
/// </summary>
public record Session
{
    /// <summary>
    /// Unique session identifier.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The project path this session belongs to.
    /// </summary>
    public required string ProjectPath { get; init; }

    /// <summary>
    /// Path to the JSONL transcript file.
    /// </summary>
    public required string TranscriptPath { get; init; }

    /// <summary>
    /// The model ID used for this session.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// When the session was created.
    /// </summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// When the session was last resumed (null if never resumed).
    /// </summary>
    public DateTimeOffset? ResumedAt { get; init; }

    /// <summary>
    /// Current session status.
    /// </summary>
    public SessionStatus Status { get; init; } = SessionStatus.Active;

    /// <summary>
    /// Project hash used for directory organization.
    /// </summary>
    public required string ProjectHash { get; init; }
}

/// <summary>
/// Session status enumeration.
/// </summary>
public enum SessionStatus
{
    /// <summary>Session is currently active.</summary>
    Active,

    /// <summary>Session ended normally by user.</summary>
    Ended,

    /// <summary>Session ended due to an error.</summary>
    Error,

    /// <summary>Session was forked into a new session.</summary>
    Forked
}

/// <summary>
/// Summary information for session listing.
/// </summary>
public record SessionSummary
{
    /// <summary>Session ID.</summary>
    public required string Id { get; init; }

    /// <summary>When the session was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the session was last active.</summary>
    public required DateTimeOffset LastActiveAt { get; init; }

    /// <summary>Current session status.</summary>
    public required SessionStatus Status { get; init; }

    /// <summary>The model used.</summary>
    public required string Model { get; init; }

    /// <summary>Number of messages in the session.</summary>
    public int MessageCount { get; init; }

    /// <summary>First user message (truncated for preview).</summary>
    public string? FirstUserMessage { get; init; }
}
