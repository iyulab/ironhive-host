using IronHive.Cli.Commands;
using IronHive.Host.Session;

namespace IronHive.Host.Tests.Cli;

/// <summary>
/// `sessions delete` run by a program: there is nobody to answer a question, so it deletes when it was told to and
/// otherwise says how, without waiting.
/// </summary>
public sealed class SessionsDeleteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ironhive-sessions-{Guid.NewGuid():N}");
    private readonly SessionManager _sessions;

    public SessionsDeleteTests() => _sessions = new SessionManager(_dir);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, true);

    private Task<int> Delete(string id, bool yes = false, string? output = null) =>
        new SessionsCommand(_sessions, atTerminal: static () => false).ExecuteAsync(
            null!, new SessionsCommand.Settings { Action = "delete", SessionId = id, Yes = yes, OutputFormat = output }, Ct);

    [Fact]
    public async Task WithYes_TheSessionIsDeletedWithoutATerminal()
    {
        await _sessions.OpenSessionAsync("gone", "/proj", "m", Ct);

        Assert.Equal(0, await Delete("gone", yes: true));

        Assert.Null(await _sessions.LoadSessionAsync("gone", Ct));
    }

    [Fact]
    public async Task WithoutYesAndWithoutATerminal_NothingIsDeleted_AndTheExitCodeSaysSo()
    {
        await _sessions.OpenSessionAsync("kept", "/proj", "m", Ct);

        Assert.Equal(1, await Delete("kept"));

        Assert.NotNull(await _sessions.LoadSessionAsync("kept", Ct));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("json")]
    public async Task ASessionAServerStillRuns_IsNotDeleted_AndTheExitCodeSaysSo(string? output)
    {
        await _sessions.OpenSessionAsync("busy", "/proj", "m", Ct);
        await using var running = new IronHive.Host.Server.ExecutionLogService();
        running.Initialize(SessionManager.ExecutionLogPath(_dir, "busy"));

        Assert.Equal(1, await Delete("busy", yes: true, output));

        Assert.NotNull(await _sessions.LoadSessionAsync("busy", Ct));
    }
}
