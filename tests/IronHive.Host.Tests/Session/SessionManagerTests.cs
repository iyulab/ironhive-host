using AwesomeAssertions;
using IronHive.Host.Session;

namespace IronHive.Host.Tests.Session;

public class SessionManagerTests : IDisposable
{
    private readonly string _testDir;
    private readonly SessionManager _sessionManager;

    public SessionManagerTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"ironhive-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDir);
        _sessionManager = new SessionManager(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task CreateSessionAsync_CreatesNewSession()
    {
        // Arrange
        var projectPath = "/test/project";
        var model = "gpt-4o";

        // Act
        var session = await _sessionManager.CreateSessionAsync(projectPath, model, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.NotEmpty(session.Id);
        Assert.Equal(projectPath, session.ProjectPath);
        Assert.Equal(model, session.Model);
        Assert.Equal(SessionStatus.Active, session.Status);
        Assert.True(File.Exists(session.TranscriptPath));
    }

    [Fact]
    public async Task CreateSessionAsync_WritesSessionStartEntry()
    {
        // Arrange
        var projectPath = "/test/project";
        var model = "claude-3-opus";

        // Act
        var session = await _sessionManager.CreateSessionAsync(projectPath, model, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("session_start", content);
        Assert.Contains(session.Id, content);
        Assert.Contains(model, content);
    }

    [Fact]
    public async Task LoadSessionAsync_LoadsExistingSession()
    {
        // Arrange
        var projectPath = "/test/project";
        var model = "gpt-4o";
        var created = await _sessionManager.CreateSessionAsync(projectPath, model, cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var loaded = await _sessionManager.LoadSessionAsync(created.Id, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal(created.ProjectPath, loaded.ProjectPath);
        Assert.Equal(created.Model, loaded.Model);
    }

    [Fact]
    public async Task LoadSessionAsync_ReturnsNullForNonexistent()
    {
        // Act
        var session = await _sessionManager.LoadSessionAsync("nonexistent-id", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(session);
    }

    [Fact]
    public async Task GetLatestSessionAsync_ReturnsLatestSession()
    {
        // Arrange
        var projectPath = "/test/project";
        var session1 = await _sessionManager.CreateSessionAsync(projectPath, "model1", cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(10, TestContext.Current.CancellationToken); // Ensure different timestamps
        var session2 = await _sessionManager.CreateSessionAsync(projectPath, "model2", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var latest = await _sessionManager.GetLatestSessionAsync(projectPath, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(latest);
        Assert.Equal(session2.Id, latest.Id);
    }

    [Fact]
    public async Task GetLatestSessionAsync_ReturnsNullForNonexistentProject()
    {
        // Act
        var latest = await _sessionManager.GetLatestSessionAsync("/nonexistent/project", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(latest);
    }

    [Fact]
    public async Task ListSessionsAsync_ReturnsSessionsNewestFirst()
    {
        // Arrange
        var projectPath = "/test/project";
        var session1 = await _sessionManager.CreateSessionAsync(projectPath, "model1", cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(10, TestContext.Current.CancellationToken);
        var session2 = await _sessionManager.CreateSessionAsync(projectPath, "model2", cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(10, TestContext.Current.CancellationToken);
        var session3 = await _sessionManager.CreateSessionAsync(projectPath, "model3", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var sessions = await _sessionManager.ListSessionsAsync(projectPath, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(3, sessions.Count);
        Assert.Equal(session3.Id, sessions[0].Id);
        Assert.Equal(session2.Id, sessions[1].Id);
        Assert.Equal(session1.Id, sessions[2].Id);
    }

    [Fact]
    public async Task ListSessionsAsync_RespectsLimit()
    {
        // Arrange
        var projectPath = "/test/project";
        for (var i = 0; i < 5; i++)
        {
            await _sessionManager.CreateSessionAsync(projectPath, $"model{i}", cancellationToken: TestContext.Current.CancellationToken);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        // Act
        var sessions = await _sessionManager.ListSessionsAsync(projectPath, limit: 3, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(3, sessions.Count);
    }

    [Fact]
    public async Task SaveUserMessageAsync_AppendsToTranscript()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        var message = "Hello, world!";

        // Act
        await _sessionManager.SaveUserMessageAsync(session, message, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("user_message", content);
        Assert.Contains(message, content);
    }

    [Fact]
    public async Task SaveAssistantMessageAsync_AppendsToTranscript()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        var message = "Hello! How can I help?";

        // Act
        await _sessionManager.SaveAssistantMessageAsync(session, message, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("assistant_message", content);
        Assert.Contains(message, content);
    }

    [Fact]
    public async Task SaveToolUseAsync_AppendsToTranscript()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        var tool = "Read";
        var input = new { file_path = "/test/file.txt" };
        var toolUseId = "toolu_01ABC";

        // Act
        await _sessionManager.SaveToolUseAsync(session, tool, input, toolUseId, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("tool_use", content);
        Assert.Contains(tool, content);
        Assert.Contains(toolUseId, content);
    }

    [Fact]
    public async Task SaveToolResultAsync_AppendsToTranscript()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        var toolUseId = "toolu_01ABC";
        var output = "File contents here...";

        // Act
        await _sessionManager.SaveToolResultAsync(session, toolUseId, output, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("tool_result", content);
        Assert.Contains(toolUseId, content);
        Assert.Contains(output, content);
    }

    [Fact]
    public async Task SaveToolResultAsync_RecordsErrors()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        var toolUseId = "toolu_01ABC";
        var error = "File not found";

        // Act
        await _sessionManager.SaveToolResultAsync(session, toolUseId, error, isError: true, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("is_error", content);
        Assert.Contains("true", content);
    }

    [Fact]
    public async Task RestoreContextAsync_RestoresUserAndAssistantMessages()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Hello", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "Hi there!", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "How are you?", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "I'm doing well!", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var messages = await _sessionManager.RestoreContextAsync(session, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(4, messages.Count);
        Assert.Equal(Microsoft.Extensions.AI.ChatRole.User, messages[0].Role);
        Assert.Equal("Hello", messages[0].Text);
        Assert.Equal(Microsoft.Extensions.AI.ChatRole.Assistant, messages[1].Role);
        Assert.Equal("Hi there!", messages[1].Text);
    }

    [Fact]
    public async Task RestoreContextAsync_RestoresToolUseAndToolResult()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Read the file", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveToolUseAsync(session, "Read", new { file_path = "/test/file.txt" }, "toolu_01ABC", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveToolResultAsync(session, "toolu_01ABC", "file contents here", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "Here's the file content.", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var messages = await _sessionManager.RestoreContextAsync(session, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(4, messages.Count);

        var toolUseContent = Assert.Single(messages[1].Contents);
        var functionCall = Assert.IsType<Microsoft.Extensions.AI.FunctionCallContent>(toolUseContent);
        Assert.Equal("toolu_01ABC", functionCall.CallId);
        Assert.Equal("Read", functionCall.Name);
        Assert.Equal("/test/file.txt", functionCall.Arguments?["file_path"]?.ToString());

        var toolResultContent = Assert.Single(messages[2].Contents);
        var functionResult = Assert.IsType<Microsoft.Extensions.AI.FunctionResultContent>(toolResultContent);
        Assert.Equal("toolu_01ABC", functionResult.CallId);
        Assert.Equal("file contents here", functionResult.Result);
    }

    [Fact]
    public async Task RestoreContextAsync_ToolResultError_PrefixesOutputWithError()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveToolUseAsync(session, "Read", new { file_path = "/missing" }, "toolu_01ERR", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveToolResultAsync(session, "toolu_01ERR", "File not found", isError: true, cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var messages = await _sessionManager.RestoreContextAsync(session, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var functionResult = Assert.IsType<Microsoft.Extensions.AI.FunctionResultContent>(
            Assert.Single(messages[1].Contents));
        Assert.Equal("Error: File not found", functionResult.Result);
    }

    [Fact]
    public async Task RestoreContextAsync_ToolUseInputAsPreSerializedJsonString_ParsesArguments()
    {
        // Arrange — mirrors AgentLoopSessionExtensions.SaveTurnAsync, which passes
        // ToolCallResult.Arguments (a JSON string) as the Input object.
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveToolUseAsync(session, "Read", "{\"file_path\":\"/test/file.txt\"}", "toolu_01JSON", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var messages = await _sessionManager.RestoreContextAsync(session, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var functionCall = Assert.IsType<Microsoft.Extensions.AI.FunctionCallContent>(
            Assert.Single(messages[0].Contents));
        Assert.Equal("/test/file.txt", functionCall.Arguments?["file_path"]?.ToString());
    }

    [Fact]
    public async Task AForkedSession_IsListedUnderItsOwnId_BesideTheOriginal()
    {
        var ct = TestContext.Current.CancellationToken;
        var session = await _sessionManager.CreateSessionAsync("/test", "gpt-4o", cancellationToken: ct);
        await _sessionManager.SaveUserMessageAsync(session, "Hello", ct);
        await _sessionManager.EndSessionAsync(session, "completed", cancellationToken: ct);

        var forked = await _sessionManager.ForkSessionAsync(session, cancellationToken: ct);

        var listed = await _sessionManager.ListSessionsAsync("/test", cancellationToken: ct);
        listed.Select(s => (s.Id, s.Status)).Should().BeEquivalentTo(
            [(session.Id, SessionStatus.Forked), (forked.Id, SessionStatus.Active)]);
        (await File.ReadAllLinesAsync(forked.TranscriptPath, ct))[0].Should().Contain(forked.Id).And.NotContain(session.Id);

        // A fork an earlier version wrote: its first line still names the original.
        var lines = await File.ReadAllLinesAsync(forked.TranscriptPath, ct);
        lines[0] = lines[0].Replace(forked.Id, session.Id, StringComparison.Ordinal);
        await File.WriteAllLinesAsync(forked.TranscriptPath, lines, ct);
        (await _sessionManager.ListSessionsAsync("/test", cancellationToken: ct))
            .Select(s => s.Id).Should().BeEquivalentTo([session.Id, forked.Id]);
    }

    [Fact]
    public async Task ForkSessionAsync_CreatesNewSessionWithHistory()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Message 1", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "Response 1", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Message 2", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var forked = await _sessionManager.ForkSessionAsync(session, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEqual(session.Id, forked.Id);
        Assert.Equal(session.ProjectPath, forked.ProjectPath);
        Assert.Equal(session.Model, forked.Model);
        Assert.True(File.Exists(forked.TranscriptPath));

        // Verify forked session has resume entry
        var content = await File.ReadAllTextAsync(forked.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("session_resume", content);
        Assert.Contains(session.Id, content); // forked_from reference
    }

    [Fact]
    public async Task EndSessionAsync_WritesEndEntry()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        await _sessionManager.EndSessionAsync(session, "user_exit", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var content = await File.ReadAllTextAsync(session.TranscriptPath, TestContext.Current.CancellationToken);
        Assert.Contains("session_end", content);
        Assert.Contains("user_exit", content);
    }

    [Fact]
    public async Task DeleteSessionAsync_RemovesTheLogsOfThatSessionOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"ironhive-del-{Guid.NewGuid():N}");
        try
        {
            var sessions = new SessionManager(root);
            await sessions.OpenSessionAsync("work", "/proj", "m", ct);
            await sessions.OpenSessionAsync("work-2", "/proj", "m", ct);
            var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
            var own = SessionManager.ExecutionLogPath(root, "work");
            var others = SessionManager.ExecutionLogPath(root, "work-2");
            await File.WriteAllTextAsync(own, "{}", ct);
            await File.WriteAllTextAsync(Path.Combine(logs, "work.older.log"), "x", ct);
            await File.WriteAllTextAsync(others, "{}", ct);

            await sessions.DeleteSessionAsync("work", ct);

            Assert.Null(await sessions.LoadSessionAsync("work", ct));
            Assert.Equal([others], Directory.GetFiles(logs));
            Assert.NotNull(await sessions.LoadSessionAsync("work-2", ct));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // Another process that reads the transcript right now
    [Fact]
    public async Task DeleteSessionAsync_WhileTheTranscriptIsHeld_DeletesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"ironhive-del-{Guid.NewGuid():N}");
        try
        {
            var sessions = new SessionManager(root);
            var session = await sessions.OpenSessionAsync("held", "/proj", "m", ct);
            var log = SessionManager.ExecutionLogPath(root, "held");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            await File.WriteAllTextAsync(log, "{}", ct);

            await using (new FileStream(session.TranscriptPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAsync<IOException>(() => sessions.DeleteSessionAsync("held", ct));
            }

            Assert.True(File.Exists(log));
            Assert.NotNull(await sessions.LoadSessionAsync("held", ct));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // A server that still runs the session holds its log open, and would write the transcript again after it was deleted
    [Fact]
    public async Task DeleteSessionAsync_WhileAServerRunsTheSession_DeletesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"ironhive-del-{Guid.NewGuid():N}");
        try
        {
            var sessions = new SessionManager(root);
            await sessions.OpenSessionAsync("busy", "/proj", "m", ct);
            var log = SessionManager.ExecutionLogPath(root, "busy");
            await using (var running = new IronHive.Host.Server.ExecutionLogService())
            {
                running.Initialize(log);

                await Assert.ThrowsAsync<IOException>(() => sessions.DeleteSessionAsync("busy", ct));

                Assert.True(File.Exists(log));
                Assert.NotNull(await sessions.LoadSessionAsync("busy", ct));
            }

            await sessions.DeleteSessionAsync("busy", ct);
            Assert.False(File.Exists(log));
            Assert.Null(await sessions.LoadSessionAsync("busy", ct));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DeleteSessionAsync_RemovesTranscript()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(File.Exists(session.TranscriptPath));

        // Act
        await _sessionManager.DeleteSessionAsync(session.Id, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(File.Exists(session.TranscriptPath));
    }

    [Fact]
    public async Task ListSessionsAsync_IncludesMessageCount()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Hello", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "Hi!", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "Bye", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var sessions = await _sessionManager.ListSessionsAsync("/test", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(sessions);
        Assert.Equal(3, sessions[0].MessageCount);
    }

    [Fact]
    public async Task ListSessionsAsync_IncludesFirstUserMessage()
    {
        // Arrange
        var session = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveUserMessageAsync(session, "This is my first message", cancellationToken: TestContext.Current.CancellationToken);
        await _sessionManager.SaveAssistantMessageAsync(session, "Response", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        var sessions = await _sessionManager.ListSessionsAsync("/test", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(sessions);
        Assert.Equal("This is my first message", sessions[0].FirstUserMessage);
    }

    [Fact]
    public async Task SessionId_IsSortable()
    {
        // Arrange & Act
        var session1 = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(10, TestContext.Current.CancellationToken);
        var session2 = await _sessionManager.CreateSessionAsync("/test", "model", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(string.Compare(session1.Id, session2.Id, StringComparison.Ordinal) < 0,
            $"Session IDs should be sortable: {session1.Id} < {session2.Id}");
    }

    [Fact]
    public async Task ProjectHash_IsDeterministic()
    {
        // Arrange
        var projectPath = "/test/project";

        // Act
        var session1 = await _sessionManager.CreateSessionAsync(projectPath, "model", cancellationToken: TestContext.Current.CancellationToken);
        var session2 = await _sessionManager.CreateSessionAsync(projectPath, "model", cancellationToken: TestContext.Current.CancellationToken);

        // Assert - both should be in the same project directory
        Assert.Equal(session1.ProjectHash, session2.ProjectHash);
        Assert.Equal(
            Path.GetDirectoryName(session1.TranscriptPath),
            Path.GetDirectoryName(session2.TranscriptPath));
    }
}
