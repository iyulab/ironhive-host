using System.Diagnostics;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Hooks;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;
using IronHive.Host.Utils;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Commands;

/// <summary>
/// One prompt, one turn, then exit - the one path behind <c>ironhive -p</c> and <c>ironhive run</c>. The turn is written to a
/// session, and the exit code says how it ended (<see cref="RunOutcome"/>): 0 completed, 1 error, 2 stopped short (a step,
/// output or time limit, or a guard), 3 content filter, 130 cancelled by the caller.
/// </summary>
internal sealed class OneShotRunner(
    IHostAgentLoopFactory factory,
    ISessionManager? sessions,
    IModeManager? modes,
    IronHiveConfig? config,
    WorkspaceConfigPolicy workspace,
    HookRunner? hooks = null)
{
    public async Task<int> RunAsync(
        OneShotSettings settings, OneShotFormat format, PromptInput input, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var output = OneShotOutput.Create(format, settings, stdout, stderr);
        using var timeout = settings.TimeoutSeconds is { } seconds ? new CancellationTokenSource(TimeSpan.FromSeconds(seconds)) : null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout?.Token ?? CancellationToken.None);
        var clock = Stopwatch.StartNew();
        // The turn is streamed so a run cut short still reports what it did.
        var progress = new RunProgress();
        IAgentLoop? loop = null;

        // Everything from here is inside the error boundary: a session that does not exist or a provider that cannot be created
        // is reported like any other failure, in the format the caller reads.
        try
        {
            var prompt = await input.ReadAsync(settings, linked.Token);
            if (string.IsNullOrWhiteSpace(prompt))
            {
                throw new InvalidOperationException("A prompt is required.");
            }

            var instructions = await PromptInput.ReadInstructionsAsync(settings, linked.Token);

            if (ServerStartFailure.UnconfiguredProviderMessage(settings.Provider, config) is { } unconfigured)
            {
                throw new InvalidOperationException(unconfigured);
            }

            AgentRunSetup.ApplyLimits(settings, config);
            var commits = settings.AutoCommit && await CanCommitAsync(stderr);

            var projectPath = Directory.GetCurrentDirectory();
            var found = sessions is null
                ? null
                : await AgentRunSetup.FindSessionAsync(settings, sessions, projectPath, stderr.WriteLineAsync, linked.Token);

            // Before a session is created or forked, so a start that fails leaves none behind.
            await AgentRunSetup.NoticeUnusedProvidersAsync(settings.Provider, config, stderr.WriteLineAsync);
            var created = await factory.CreateWithPipelineAsync(new AgentLoopFactoryOptions { Provider = settings.Provider, Model = settings.Model }, linked.Token);
            loop = created.Loop;

            await AgentRunSetup.EnterModeAsync(settings, modes, stderr.WriteLineAsync);
            var session = sessions is null ? null : await OpenSessionAsync(found, settings, sessions, projectPath, created, stderr, linked.Token);

            await output.StartAsync(session?.Id);

            var hookTurns = new HookTurns(hooks ?? HookRunner.None);
            await hookTurns.StartAsync(session?.Id, loop.History, linked.Token);
            var asked = await hookTurns.PrepareAsync(prompt, linked.Token);

            // Per-turn options reach the model as system text and never enter the history, as in server mode.
            var options = instructions is null ? null : new ChatOptions { Instructions = instructions };
            var recorder = session is null ? null : new SessionTurnRecorder(sessions!, session);
            IAsyncEnumerable<AgentResponseChunk> Turn(string text)
            {
                var chunks = loop.RunStreamingAsync(text, options, linked.Token);
                return recorder is null ? chunks : recorder.RecordAsync(text, chunks, linked.Token);
            }

            await foreach (var chunk in hookTurns.RunAsync(Turn(asked), Turn, linked.Token))
            {
                progress.Add(chunk);
                await output.AddAsync(chunk);
            }

            var report = progress.Completed ?? throw new InvalidOperationException("The turn ended without its final record.");
            await output.EndAsync(report, clock.ElapsedMilliseconds);

            var exitCode = RunOutcome.ExitCodeFor(report.StopReason ?? TurnStopReason.Completed);
            if (commits && exitCode == 0)
            {
                await CommitAsync(settings, prompt, stderr);
            }
            else if (commits)
            {
                await stderr.WriteLineAsync("Auto-commit skipped: the run stopped before it was complete");
            }

            return exitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled: neither a failure of the run nor the timeout.
            await output.FailAsync(RunOutcome.CancelledReason, "The run was cancelled.", errorKind: null, progress.SoFar(), clock.ElapsedMilliseconds);
            return RunOutcome.Cancelled;
        }
        catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true)
        {
            await output.FailAsync(
                RunOutcome.Timeout, $"The run did not finish within {settings.TimeoutSeconds} s.", errorKind: null, progress.SoFar(), clock.ElapsedMilliseconds);
            return RunOutcome.Incomplete;
        }
        catch (Exception ex)
        {
            await output.FailAsync(RunOutcome.ErrorReason, ex.Message, RunOutcome.ErrorKindOf(ex), progress.SoFar(), clock.ElapsedMilliseconds);
            return RunOutcome.Error;
        }
        finally
        {
            if (loop is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    // A run that names no session does not depend on one: where the session folder cannot be written it goes on unrecorded.
    private static async Task<Session?> OpenSessionAsync(
        Session? found, OneShotSettings settings, ISessionManager sessions, string projectPath, CreatedAgentLoop created, TextWriter stderr, CancellationToken cancellationToken)
    {
        try
        {
            return await AgentRunSetup.OpenSessionAsync(found, settings, sessions, projectPath, created, stderr.WriteLineAsync, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && found is null && settings.SessionId is null)
        {
            await stderr.WriteLineAsync($"This run is not recorded in a session: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> CanCommitAsync(TextWriter stderr)
    {
        if (workspace.SkipsWorkingFolder)
        {
            await stderr.WriteLineAsync(WorkspaceConfigPolicy.AutoCommitWarning);
        }

        if (GitHelper.IsGitRepository())
        {
            return true;
        }

        await stderr.WriteLineAsync("Auto-commit skipped: the working folder is not a git repository");
        return false;
    }

    // What became of the commit is a notice: stdout holds the run's record only.
    private static async Task CommitAsync(OneShotSettings settings, string prompt, TextWriter stderr)
    {
        var status = GitHelper.GetStatus();
        if (!status.HasChanges)
        {
            await stderr.WriteLineAsync("Auto-commit skipped: No changes detected");
            return;
        }

        if (!GitHelper.StageAll())
        {
            await stderr.WriteLineAsync("Auto-commit failed: Could not stage changes");
            return;
        }

        var message = settings.CommitMessage ?? CommitMessageFor(prompt);
        await stderr.WriteLineAsync(GitHelper.Commit(message)
            ? $"Changes committed: {message} ({status.TotalChangedFiles} file(s) changed)"
            : "Auto-commit failed: Could not create commit");
    }

    private static string CommitMessageFor(string prompt)
    {
        var line = prompt.Length > 50 ? string.Concat(prompt.AsSpan(0, 47), "...") : prompt;
        return $"ironhive: {line.Replace('\n', ' ').Replace("\r", string.Empty, StringComparison.Ordinal).Trim()}";
    }
}
