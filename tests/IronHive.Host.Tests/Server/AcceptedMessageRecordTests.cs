using System.Runtime.CompilerServices;
using AwesomeAssertions;
using IronHive.Agent.Loop;
using IronHive.Host.Protocol;
using IronHive.Host.Server;
using IronHive.Host.Session;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace IronHive.Host.Tests.Server;

/// <summary>
/// A message with an id is in the session from the moment the server takes it, so one that waited when the process was killed is
/// found by whoever reads the session next.
/// </summary>
public sealed class AcceptedMessageRecordTests : IDisposable
{
    private const string Project = "/test/project";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ironhive-accepted-{Guid.NewGuid():N}");
    private readonly SessionManager _manager;

    public AcceptedMessageRecordTests()
    {
        Directory.CreateDirectory(_dir);
        _manager = new SessionManager(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What another process would read: nothing but the files
    private async Task<IReadOnlyList<SessionEntryItem>> ReadAsync(string sessionId) =>
        ((SessionPageEvent)await new StoredSessionReader(new SessionManager(_dir), Project).ReadAsync(new ReadSessionRequest(sessionId), Ct)).Entries;

    [Fact]
    public async Task AWaitingMessage_IsReadAsAccepted_AndItsTurnCarriesTheSameId()
    {
        var session = await _manager.CreateSessionAsync(Project, "m", Ct);
        var recorder = new SessionTurnRecorder(_manager, session);
        var firstRuns = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async IAsyncEnumerable<AgentResponseChunk> Reply(string prompt, [EnumeratorCancellation] CancellationToken token)
        {
            if (prompt == "slow")
            {
                firstRuns.SetResult();
                await gate.Task.WaitAsync(token);
            }

            yield return new AgentResponseChunk { TextDelta = "done " + prompt };
        }

        async IAsyncEnumerable<ServerEvent> Turn(UserMessageRequest msg, [EnumeratorCancellation] CancellationToken token)
        {
            recorder.MessageId = msg.Id;
            await foreach (var _ in recorder.RecordAsync(msg.Content, Reply(msg.Content, token), token))
            {
            }

            yield return new TurnEndEvent();
        }

        var runner = new AgentServerRunner((msg, token) => Turn(msg, token), NullLogger<AgentServerRunner>.Instance) { MessageLog = recorder };
        using var input = new StringReader(
            """
            {"type":"user_message","id":"m1","content":"slow"}
            {"type":"user_message","id":"m2","content":"next"}
            {"type":"user_message","content":"no id"}
            {"type":"shutdown"}
            """);
        await using var output = new StringWriter();

        var run = runner.RunAsync(input, TextWriter.Synchronized(output), Ct);
        await firstRuns.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        IReadOnlyList<SessionEntryItem> waiting = [];
        for (var i = 0; i < 500 && waiting.All(e => e.Id != "m2"); i++)
        {
            await Task.Delay(20, Ct);
            waiting = await ReadAsync(session.Id);
        }

        waiting.Where(e => e.Kind == "accepted").Select(e => (e.Id, e.Text, e.Started))
            .Should().BeEquivalentTo([("m1", "slow", (bool?)true), ("m2", "next", (bool?)false)], "a kill at this moment loses neither message");
        waiting.Where(e => e.Kind == "user").Select(e => e.Id).Should().Equal(["m1"], "the second message's turn has not begun");

        gate.SetResult();
        await run;

        var after = await ReadAsync(session.Id);
        after.Where(e => e.Kind == "accepted").Should().OnlyContain(e => e.Started == true).And.HaveCount(2);
        after.Where(e => e.Kind == "user").Select(e => (e.Id, e.Text)).Should().Equal(("m1", "slow"), ("m2", "next"), (null, "no id"));
    }

    [Fact]
    public async Task AWaitingMessage_IsNotPartOfTheRestoredConversation()
    {
        var session = await _manager.CreateSessionAsync(Project, "m", Ct);
        await _manager.SaveUserMessageAsync(session, "first", "m1", Ct);
        await _manager.SaveAssistantMessageAsync(session, "reply", Ct);
        await new SessionTurnRecorder(_manager, session).AcceptedAsync("m2", "never processed", DateTimeOffset.UtcNow, Ct);

        var restored = await _manager.RestoreContextAsync(session, Ct);
        var summary = (await _manager.ListSessionsAsync(Project, cancellationToken: Ct)).Single();

        restored.Select(m => (m.Role, m.Text)).Should().Equal((ChatRole.User, "first"), (ChatRole.Assistant, "reply"));
        summary.MessageCount.Should().Be(2);
    }

    // The input loop writes while the running turn writes, and a client reads the session meanwhile.
    [Fact]
    public async Task WritesAndReadsAtTheSameTime_LoseNothing()
    {
        var session = await _manager.CreateSessionAsync(Project, "m", Ct);

        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(
            async () =>
            {
                await _manager.SaveAssistantMessageAsync(session, $"text {i}", Ct);
                await _manager.SaveMessageStartedAsync(session, $"m{i}", Ct);
                await _manager.ReadTranscriptAsync(session, Ct);
            },
            Ct)));

        var entries = await _manager.ReadTranscriptAsync(session, Ct);
        entries.OfType<AssistantMessageEntry>().Should().HaveCount(60);
        entries.OfType<MessageStartedEntry>().Should().HaveCount(60);
    }

    private sealed class FailingLog : IUserMessageLog
    {
        public Task AcceptedAsync(string id, string content, DateTimeOffset acceptedAt, CancellationToken cancellationToken) => throw new IOException("disk full");

        public Task StartedAsync(string id, CancellationToken cancellationToken) => throw new IOException("disk full");
    }

    [Fact]
    public async Task ARecordThatCannotBeWritten_DoesNotStopTheMessage()
    {
        static async IAsyncEnumerable<ServerEvent> Turn()
        {
            await Task.Yield();
            yield return new TextDeltaEvent("answered");
            yield return new TurnEndEvent();
        }

        var runner = new AgentServerRunner((_, _) => Turn(), NullLogger<AgentServerRunner>.Instance) { MessageLog = new FailingLog() };
        using var input = new StringReader("""{"type":"user_message","id":"m1","content":"a"}""" + "\n" + """{"type":"shutdown"}""");
        await using var output = new StringWriter();

        await runner.RunAsync(input, output, Ct);

        output.ToString().Should().Contain("answered").And.Contain("turn_started");
    }
}
