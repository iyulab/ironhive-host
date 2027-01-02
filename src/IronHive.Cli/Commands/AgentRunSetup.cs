using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Cli.Infrastructure;
using IronHive.Host.Config;
using IronHive.Host.Session;

namespace IronHive.Cli.Commands;

/// <summary>
/// The steps a one-shot run and an interactive session take before their first turn: the limits of the command line, the
/// session it names, the mode it asks for. <c>notice</c> receives the lines a person reads about them.
/// </summary>
internal static class AgentRunSetup
{
    /// <summary>Puts the command line's limits into the configuration. Before the loop is created: the chat client reads them then.</summary>
    public static void ApplyLimits(OneShotSettings settings, IronHiveConfig? config)
    {
        if (config is null)
        {
            return;
        }

        config.ChatBehavior.MaxOutputTokens = settings.MaxOutputTokens ?? config.ChatBehavior.MaxOutputTokens;
        config.Compaction.MaxContextTokens = settings.MaxContextTokens ?? config.Compaction.MaxContextTokens;
        config.ChatBehavior.ReasoningEffort = settings.ReasoningEffort ?? config.ChatBehavior.ReasoningEffort;
        config.ChatBehavior.MaximumIterationsPerRequest = settings.MaxIterations ?? config.ChatBehavior.MaximumIterationsPerRequest;
        config.ChatBehavior.ToolCallTimeoutSeconds = settings.ToolTimeoutSeconds ?? config.ChatBehavior.ToolCallTimeoutSeconds;
        config.ChatBehavior.BusyWaitSeconds = settings.BusyWaitSeconds ?? config.ChatBehavior.BusyWaitSeconds;
    }

    /// <summary>
    /// The earlier session the command line names, or <see langword="null"/> when it starts a new one. Writes nothing, so it
    /// runs before the loop is created and a start that fails leaves no session behind.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session <c>--resume</c> names does not exist.</exception>
    public static async Task<Session?> FindSessionAsync(
        OneShotSettings settings, ISessionManager sessions, string projectPath, Func<string, Task> notice, CancellationToken cancellationToken)
    {
        if (settings.Continue)
        {
            var latest = await sessions.GetLatestSessionAsync(projectPath, cancellationToken: cancellationToken);
            if (latest is null)
            {
                await notice("No previous session found. Starting new session.");
            }

            return latest;
        }

        if (settings.SessionId is { } named)
        {
            return await sessions.LoadSessionAsync(named, cancellationToken: cancellationToken);
        }

        return string.IsNullOrEmpty(settings.ResumeSessionId)
            ? null
            : await sessions.LoadSessionAsync(settings.ResumeSessionId, cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException($"Session not found: {settings.ResumeSessionId}");
    }

    /// <summary>
    /// The session the turns are written to: <paramref name="found"/> (or its fork) with its history given to
    /// the loop of <paramref name="created"/>, or a new one.
    /// </summary>
    public static async Task<Session> OpenSessionAsync(
        Session? found, OneShotSettings settings, ISessionManager sessions, string projectPath, CreatedAgentLoop created, Func<string, Task> notice, CancellationToken cancellationToken)
    {
        if (found is null)
        {
            var model = ModelOf(created);
            return settings.SessionId is { } named
                ? await sessions.OpenSessionAsync(named, projectPath, model, cancellationToken)
                : await sessions.CreateSessionAsync(projectPath, model, cancellationToken: cancellationToken);
        }

        var session = found;
        if (settings.Fork)
        {
            session = await sessions.ForkSessionAsync(found, cancellationToken: cancellationToken);
            await notice($"Forked session {found.Id} -> {session.Id}");
        }
        else
        {
            await notice($"{(settings.Continue ? "Continuing" : "Resuming")} session: {session.Id}");
        }

        var history = HistoryRepair.CloseUnansweredCalls(
            await sessions.RestoreContextAsync(session, cancellationToken: cancellationToken), skipCallIds: []);
        if (history.Count > 0)
        {
            await created.Loop.InitializeHistoryAsync(history, cancellationToken);
            await notice($"Restored {history.Count} messages from session history.");
        }

        return session;
    }

    /// <summary>The model a session is recorded with: the one its loop calls, or <c>default</c> when nobody knows its name.</summary>
    public static string ModelOf(CreatedAgentLoop created) => string.IsNullOrEmpty(created.ModelId) ? "default" : created.ModelId;

    /// <summary>
    /// Says which provider was started and left incomplete when the run is about to fall back to local inference because of it.
    /// </summary>
    public static async Task NoticeUnusedProvidersAsync(string? provider, IronHiveConfig? config, Func<string, Task> notice)
    {
        if (config is null || !string.IsNullOrWhiteSpace(provider) || ProviderBlocks.Configured(config).Any())
        {
            return;
        }

        foreach (var (_, message) in ProviderBlocks.Incomplete(config))
        {
            await notice(message);
        }
    }

    /// <summary>Planning (read-only) under <c>--plan</c> or <c>--dry-run</c>, otherwise working.</summary>
    public static async Task EnterModeAsync(OneShotSettings settings, IModeManager? modes, Func<string, Task> notice)
    {
        if (!settings.PlanMode && !settings.DryRun)
        {
            modes?.Fire(ModeTrigger.StartWorking);
            return;
        }

        if (modes is null)
        {
            throw new InvalidOperationException("--plan and --dry-run need a mode manager.");
        }

        modes.Fire(ModeTrigger.StartPlanning);
        await notice("Mode: Planning (read-only)");
        if (settings.DryRun)
        {
            await notice("Dry-run: enabled (no execution)");
        }
    }
}
