using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Session;

/// <summary>
/// Default implementation of session manager with JSONL transcript persistence.
/// </summary>
public class SessionManager : ISessionManager
{
    private readonly string _baseDirectory;
    private readonly JsonSerializerOptions _jsonOptions;
    /// <summary>
    /// Creates a new session manager with the default base directory (<see cref="Config.IronHiveHome.Resolve"/>: ~/.ironhive unless IRONHIVE_HOME names another folder).
    /// </summary>
    public SessionManager() : this(Config.IronHiveHome.Resolve())
    {
    }

    /// <summary>
    /// Creates a new session manager with a custom base directory.
    /// </summary>
    /// <param name="baseDirectory">Base directory for session storage</param>
    public SessionManager(string baseDirectory)
    {
        _baseDirectory = baseDirectory;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true
        };
    }

    /// <inheritdoc />
    public Task<Session> CreateSessionAsync(string projectPath, string model, CancellationToken cancellationToken = default)
        => CreateSessionCoreAsync(projectPath, model, GenerateSessionId(), cancellationToken);

    /// <inheritdoc />
    public async Task<Session> OpenSessionAsync(string sessionId, string projectPath, string model, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        return await LoadSessionAsync(sessionId, cancellationToken)
            ?? await CreateSessionCoreAsync(projectPath, model, sessionId, cancellationToken);
    }

    // A session ID becomes a file name, so it is held to a shape that cannot leave the project directory
    private static void ValidateSessionId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (sessionId.Length > 128 || !sessionId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException(
                $"'{sessionId}' is not a session ID: use letters, digits, '-' and '_' (at most 128).", nameof(sessionId));
        }
    }

    private async Task<Session> CreateSessionCoreAsync(string projectPath, string model, string sessionId, CancellationToken cancellationToken)
    {
        var projectHash = ComputeProjectHash(projectPath);
        var projectDir = GetProjectDirectory(projectHash);

        Directory.CreateDirectory(projectDir);

        var transcriptPath = Path.Combine(projectDir, $"{sessionId}.jsonl");

        var session = new Session
        {
            Id = sessionId,
            ProjectPath = projectPath,
            TranscriptPath = transcriptPath,
            Model = model,
            CreatedAt = DateTimeOffset.UtcNow,
            Status = SessionStatus.Active,
            ProjectHash = projectHash
        };

        // Write session start entry
        var startEntry = new SessionStartEntry
        {
            Timestamp = session.CreatedAt,
            SessionId = sessionId,
            Model = model,
            ProjectPath = projectPath,
            Cwd = Directory.GetCurrentDirectory(),
            Version = GetVersion()
        };

        await AppendEntryAsync(transcriptPath, startEntry);

        return session;
    }

    /// <inheritdoc />
    public async Task<Session?> LoadSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);

        // Search all project directories for the session
        var projectsDir = Path.Combine(_baseDirectory, "projects");
        if (!Directory.Exists(projectsDir))
        {
            return null;
        }

        foreach (var projectDir in Directory.GetDirectories(projectsDir))
        {
            var transcriptPath = Path.Combine(projectDir, $"{sessionId}.jsonl");
            if (File.Exists(transcriptPath))
            {
                return await LoadSessionFromTranscriptAsync(transcriptPath, Path.GetFileName(projectDir));
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<Session?> GetLatestSessionAsync(string projectPath, CancellationToken cancellationToken = default)
    {
        var projectHash = ComputeProjectHash(projectPath);
        var projectDir = GetProjectDirectory(projectHash);

        if (!Directory.Exists(projectDir))
        {
            return null;
        }

        var transcriptFiles = Directory.GetFiles(projectDir, "*.jsonl")
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
            .ToList();

        if (transcriptFiles.Count == 0)
        {
            return null;
        }

        return await LoadSessionFromTranscriptAsync(transcriptFiles[0], projectHash);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(string projectPath, int limit = 10, CancellationToken cancellationToken = default)
    {
        var projectHash = ComputeProjectHash(projectPath);
        var projectDir = GetProjectDirectory(projectHash);

        if (!Directory.Exists(projectDir))
        {
            return [];
        }

        var transcriptFiles = Directory.GetFiles(projectDir, "*.jsonl")
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
            .Take(limit)
            .ToList();

        var summaries = new List<SessionSummary>();

        foreach (var file in transcriptFiles)
        {
            var summary = await GetSessionSummaryAsync(file);
            if (summary != null)
            {
                summaries.Add(summary);
            }
        }

        return summaries;
    }

    /// <inheritdoc />
    public Task SaveUserMessageAsync(Session session, string content, CancellationToken cancellationToken = default) =>
        SaveUserMessageAsync(session, content, messageId: null, cancellationToken);

    /// <inheritdoc />
    public async Task SaveUserMessageAsync(Session session, string content, string? messageId, CancellationToken cancellationToken)
    {
        var entry = new UserMessageEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Content = content,
            Id = messageId
        };
        await AppendEntryAsync(session.TranscriptPath, entry);
    }

    /// <inheritdoc />
    public async Task SaveMessageAcceptedAsync(Session session, MessageAcceptedEntry accepted, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        await AppendEntryAsync(session.TranscriptPath, accepted);
    }

    /// <inheritdoc />
    public async Task SaveMessageStartedAsync(Session session, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        await AppendEntryAsync(session.TranscriptPath, new MessageStartedEntry { Timestamp = DateTimeOffset.UtcNow, Id = messageId });
    }

    /// <inheritdoc />
    public async Task SaveCallOutcomeAsync(Session session, string content, CallOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        await AppendEntryAsync(session.TranscriptPath, new UserMessageEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Content = content,
            Outcome = outcome
        });
    }

    /// <inheritdoc />
    public async Task SaveAssistantMessageAsync(Session session, string content, CancellationToken cancellationToken = default)
    {
        var entry = new AssistantMessageEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Content = content
        };
        await AppendEntryAsync(session.TranscriptPath, entry);
    }

    /// <inheritdoc />
    public async Task SaveToolUseAsync(Session session, string tool, object input, string toolUseId, CancellationToken cancellationToken = default)
    {
        var entry = new ToolUseEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Tool = tool,
            Input = input,
            ToolUseId = toolUseId
        };
        await AppendEntryAsync(session.TranscriptPath, entry);
    }

    /// <inheritdoc />
    public async Task SaveToolResultAsync(
        Session session, string toolUseId, string output, bool isError = false, string? refusal = null, CancellationToken cancellationToken = default)
    {
        var entry = new ToolResultEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            ToolUseId = toolUseId,
            Output = output,
            IsError = isError,
            Refusal = refusal
        };
        await AppendEntryAsync(session.TranscriptPath, entry);
    }

    /// <inheritdoc />
    public async Task SaveApprovalWaitAsync(Session session, ApprovalWaitEntry wait, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wait);
        await AppendEntryAsync(session.TranscriptPath, wait);
    }

    /// <inheritdoc />
    public async Task SaveApprovalClosedAsync(Session session, string requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        await AppendEntryAsync(session.TranscriptPath, new ApprovalClosedEntry { Timestamp = DateTimeOffset.UtcNow, RequestId = requestId });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalWaitEntry>> GetPendingApprovalsAsync(Session session, CancellationToken cancellationToken = default)
    {
        var entries = await ReadEntriesAsync(session.TranscriptPath);
        var closed = entries.OfType<ApprovalClosedEntry>().Select(e => e.RequestId).ToHashSet(StringComparer.Ordinal);
        // A deferred wait's call already has its result (the "awaiting approval" one); a wait inside a turn has none yet
        var answered = entries.OfType<ToolResultEntry>().Select(e => e.ToolUseId).ToHashSet(StringComparer.Ordinal);
        return [.. entries.OfType<ApprovalWaitEntry>()
            .Where(w => !closed.Contains(w.RequestId))
            .Select(w => answered.Contains(w.ToolUseId) ? w with { Deferred = true } : w)];
    }

    /// <inheritdoc />
    public async Task SaveAwaitingInputAsync(Session session, AwaitingInputEntry awaiting, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(awaiting);
        await AppendEntryAsync(session.TranscriptPath, awaiting);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AwaitingInputEntry>> GetPendingAwaitingInputsAsync(Session session, CancellationToken cancellationToken = default)
    {
        var entries = await ReadEntriesAsync(session.TranscriptPath);
        var closed = entries.OfType<ApprovalClosedEntry>().Select(e => e.RequestId).ToHashSet(StringComparer.Ordinal);
        return [.. entries.OfType<AwaitingInputEntry>().Where(w => !closed.Contains(w.RequestId))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChatMessage>> RestoreContextAsync(Session session, CancellationToken cancellationToken = default)
    {
        var entries = await ReadEntriesAsync(session.TranscriptPath);
        var messages = new List<ChatMessage>();

        foreach (var entry in entries)
        {
            switch (entry)
            {
                case UserMessageEntry userMsg:
                    messages.Add(new ChatMessage(ChatRole.User, userMsg.Content));
                    break;

                case AssistantMessageEntry assistantMsg:
                    messages.Add(new ChatMessage(ChatRole.Assistant, assistantMsg.Content));
                    break;

                case ToolUseEntry toolUse:
                    var call = new FunctionCallContent(toolUse.ToolUseId, toolUse.Tool, ParseToolInput(toolUse.Input));
                    // A call written right after the text before it, or after another call without results between them (a
                    // batch that waited for approval), is part of the same assistant message: the results that follow answer
                    // its calls together
                    if (messages.Count > 0 && messages[^1].Role == ChatRole.Assistant)
                    {
                        messages[^1].Contents.Add(call);
                    }
                    else
                    {
                        messages.Add(new ChatMessage(ChatRole.Assistant, [call]));
                    }

                    break;

                case ToolResultEntry toolResult:
                    messages.Add(new ChatMessage(ChatRole.Tool,
                        [new FunctionResultContent(toolResult.ToolUseId,
                            toolResult.IsError ? $"Error: {toolResult.Output}" : toolResult.Output)]));
                    break;
            }
        }

        return messages;
    }

    /// <inheritdoc />
    public async Task<Session> ForkSessionAsync(Session session, int? forkPoint = null, CancellationToken cancellationToken = default)
    {
        var entries = await ReadEntriesAsync(session.TranscriptPath);

        // Determine fork point
        var entriesToCopy = forkPoint.HasValue
            ? entries.Take(forkPoint.Value + 1).ToList()
            : entries;

        // A call released to wait for the person's answer belongs to the session it was released in: a fork that copied the
        // open entry would ask the person again and send the call a second time
        var settledInputs = entriesToCopy.OfType<ApprovalClosedEntry>().Select(e => e.RequestId).ToHashSet(StringComparer.Ordinal);
        var newSessionId = GenerateSessionId();
        entriesToCopy = [.. entriesToCopy
            .Where(e => e is not AwaitingInputEntry open || settledInputs.Contains(open.RequestId))
            // How the original ended is not how the fork stands, and its first line names the session it belongs to
            .Where(e => e is not SessionEndEntry)
            .Select(e => e is SessionStartEntry start ? start with { SessionId = newSessionId } : e)];

        // Create new session
        var newTranscriptPath = Path.Combine(
            Path.GetDirectoryName(session.TranscriptPath)!,
            $"{newSessionId}.jsonl");

        var newSession = session with
        {
            Id = newSessionId,
            TranscriptPath = newTranscriptPath,
            CreatedAt = DateTimeOffset.UtcNow,
            ResumedAt = DateTimeOffset.UtcNow,
            Status = SessionStatus.Active
        };

        // Write entries to new transcript
        foreach (var entry in entriesToCopy)
        {
            await AppendEntryAsync(newTranscriptPath, entry);
        }

        // Add resume entry
        var resumeEntry = new SessionResumeEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            SessionId = newSessionId,
            ForkedFrom = session.Id
        };
        await AppendEntryAsync(newTranscriptPath, resumeEntry);

        // Mark original session as forked
        await EndSessionAsync(session, "forked", cancellationToken: cancellationToken);

        return newSession;
    }

    /// <inheritdoc />
    public async Task EndSessionAsync(Session session, string reason, CancellationToken cancellationToken = default)
    {
        var entry = new SessionEndEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Reason = reason
        };
        await AppendEntryAsync(session.TranscriptPath, entry);
    }

    /// <summary>
    /// Where a server writes the execution log of a session: <c>logs/&lt;session id&gt;.execlog.jsonl</c> beside the sessions.
    /// <see cref="DeleteSessionAsync"/> removes it with the session.
    /// </summary>
    /// <param name="baseDirectory">Base directory of the session storage.</param>
    /// <param name="sessionId">The session's id.</param>
    public static string ExecutionLogPath(string baseDirectory, string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        ValidateSessionId(sessionId);
        return Path.Combine(baseDirectory, "logs", $"{sessionId}.execlog.jsonl");
    }

    // An id holds no '.', so "<id>.*" names the files of this session only
    private string[] LogFiles(string sessionId)
    {
        var logs = Path.Combine(_baseDirectory, "logs");
        return Directory.Exists(logs) ? Directory.GetFiles(logs, $"{sessionId}.*") : [];
    }

    /// <inheritdoc />
    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);

        var projectsDir = Path.Combine(_baseDirectory, "projects");
        var transcripts = Directory.Exists(projectsDir)
            ? Directory.GetDirectories(projectsDir).Select(d => Path.Combine(d, $"{sessionId}.jsonl")).Where(File.Exists).Take(1).ToArray()
            : [];

        // A server that runs the session holds its log open and would write the transcript again: each file is opened for this
        // call alone first, on every platform, so nothing is deleted then. The transcript goes last - a deletion that stops
        // halfway leaves a session that can still be found and deleted again.
        var logFiles = LogFiles(sessionId);
        foreach (var file in logFiles.Concat(transcripts))
        {
            using var alone = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        foreach (var file in logFiles)
        {
            File.Delete(file);
        }

        foreach (var transcript in transcripts)
        {
            var sessionDir = Path.Combine(Path.GetDirectoryName(transcript)!, sessionId);
            var subagentDir = Path.Combine(sessionDir, "subagents");
            if (Directory.Exists(subagentDir))
            {
                Directory.Delete(subagentDir, true);
            }

            if (Directory.Exists(sessionDir) && !Directory.EnumerateFileSystemEntries(sessionDir).Any())
            {
                Directory.Delete(sessionDir);
            }

            File.Delete(transcript);
        }

        return Task.CompletedTask;
    }

    // A server writes a message it takes while the running turn writes its own entries, and a client may read the session then:
    // on Windows two of these at once fail to open the file.
    private static readonly SemaphoreSlim FileGate = new(1, 1);

    private async Task AppendEntryAsync(string transcriptPath, TranscriptEntry entry)
    {
        // Serialize as base type to include polymorphic type discriminator
        var json = JsonSerializer.Serialize<TranscriptEntry>(entry, _jsonOptions);
        await FileGate.WaitAsync();
        try
        {
            await File.AppendAllTextAsync(transcriptPath, json + Environment.NewLine);
        }
        finally
        {
            FileGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranscriptEntry>> ReadTranscriptAsync(Session session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        return await ReadEntriesAsync(session.TranscriptPath);
    }

    private async Task<List<TranscriptEntry>> ReadEntriesAsync(string transcriptPath)
    {
        var entries = new List<TranscriptEntry>();

        if (!File.Exists(transcriptPath))
        {
            return entries;
        }

        string[] lines;
        await FileGate.WaitAsync();
        try
        {
            lines = await File.ReadAllLinesAsync(transcriptPath);
        }
        finally
        {
            FileGate.Release();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var entry = JsonSerializer.Deserialize<TranscriptEntry>(line, _jsonOptions);
                if (entry != null)
                {
                    entries.Add(entry);
                }
            }
            catch (JsonException)
            {
                // Skip malformed entries
            }
        }

        return entries;
    }

    private async Task<Session?> LoadSessionFromTranscriptAsync(string transcriptPath, string projectHash)
    {
        var entries = await ReadEntriesAsync(transcriptPath);

        var startEntry = entries.OfType<SessionStartEntry>().FirstOrDefault();
        if (startEntry == null)
        {
            return null;
        }

        var endEntry = entries.OfType<SessionEndEntry>().LastOrDefault();
        var resumeEntry = entries.OfType<SessionResumeEntry>().LastOrDefault();

        var status = endEntry?.Reason switch
        {
            "user_exit" or "completed" => SessionStatus.Ended,
            "error" => SessionStatus.Error,
            "forked" => SessionStatus.Forked,
            _ => SessionStatus.Active
        };

        return new Session
        {
            // The file is named after its session; the first line of a fork made before 0.98 names the original
            Id = Path.GetFileNameWithoutExtension(transcriptPath),
            ProjectPath = startEntry.ProjectPath,
            TranscriptPath = transcriptPath,
            Model = startEntry.Model,
            CreatedAt = startEntry.Timestamp,
            ResumedAt = resumeEntry?.Timestamp,
            Status = status,
            ProjectHash = projectHash
        };
    }

    private async Task<SessionSummary?> GetSessionSummaryAsync(string transcriptPath)
    {
        var entries = await ReadEntriesAsync(transcriptPath);

        var startEntry = entries.OfType<SessionStartEntry>().FirstOrDefault();
        if (startEntry == null)
        {
            return null;
        }

        var endEntry = entries.OfType<SessionEndEntry>().LastOrDefault();
        var lastEntry = entries.LastOrDefault();
        var firstUserMsg = entries.OfType<UserMessageEntry>().FirstOrDefault();

        var status = endEntry?.Reason switch
        {
            "user_exit" or "completed" => SessionStatus.Ended,
            "error" => SessionStatus.Error,
            "forked" => SessionStatus.Forked,
            _ => SessionStatus.Active
        };

        var messageCount = entries.Count(e => e is UserMessageEntry or AssistantMessageEntry);

        return new SessionSummary
        {
            // The file is named after its session; the first line of a fork made before 0.98 names the original
            Id = Path.GetFileNameWithoutExtension(transcriptPath),
            CreatedAt = startEntry.Timestamp,
            LastActiveAt = lastEntry?.Timestamp ?? startEntry.Timestamp,
            Status = status,
            Model = startEntry.Model,
            MessageCount = messageCount,
            FirstUserMessage = TruncateMessage(firstUserMsg?.Content, 100)
        };
    }

    private string GetProjectDirectory(string projectHash)
    {
        return Path.Combine(_baseDirectory, "projects", projectHash);
    }

    private static string ComputeProjectHash(string projectPath)
    {
        // Normalize path
        var normalizedPath = Path.GetFullPath(projectPath).ToLowerInvariant();

        var bytes = Encoding.UTF8.GetBytes(normalizedPath);
        var hash = SHA256.HashData(bytes);

        // Use first 8 bytes (16 hex chars) for shorter, readable hash
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    private static string GenerateSessionId()
    {
        // Generate a URL-safe, sortable session ID
        // Format: timestamp-random (sortable by creation time)
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var random = Guid.NewGuid().ToString("N")[..8];
        return $"{timestamp:x}-{random}";
    }

    private static string? TruncateMessage(string? message, int maxLength)
    {
        if (string.IsNullOrEmpty(message))
        {
            return null;
        }

        if (message.Length <= maxLength)
        {
            return message;
        }

        return message[..(maxLength - 3)] + "...";
    }

    private static string? GetVersion()
    {
        var assembly = typeof(SessionManager).Assembly;
        var version = assembly.GetName().Version;
        return version?.ToString();
    }

    // ToolUseEntry.Input round-trips through JSON as a JsonElement. It can surface either as a JSON
    // object (e.g. transcripts written from an already-structured input) or as a JSON string containing
    // pre-serialized arguments (AgentLoopSessionExtensions.SaveTurnAsync passes ToolCallResult.Arguments,
    // which is a JSON string, as the Input). Treat any other shape as "no args" rather than throwing —
    // same convention as IronHive.Extensions.AI.ChatClientAdapter.ParseToolArguments.
    private static Dictionary<string, object?>? ParseToolInput(object input)
    {
        if (input is not JsonElement element)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            try
            {
                element = JsonSerializer.Deserialize<JsonElement>(raw);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var arguments = new Dictionary<string, object?>();
        foreach (var prop in element.EnumerateObject())
        {
            arguments[prop.Name] = ConvertJsonElement(prop.Value);
        }
        return arguments;
    }

    private static object? ConvertJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => element
    };
}
