using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using IronHive.Agent.Loop;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Hooks;

/// <summary>A hook refused the prompt: no turn ran. An argument that was not accepted, so a client reads it as a rejected request.</summary>
internal sealed class PromptRefusedException(string reason) : ArgumentException($"A hook refused the prompt: {reason}");

/// <summary>
/// The hooks around the turns of one session: the start of the session, each prompt, and each finished answer. What they add is
/// part of the prompt, so it stays in the history and in the session's record.
/// </summary>
internal sealed class HookTurns(HookRunner hooks)
{
    // How often in a row the stop hooks send the model back to work for one prompt.
    internal const int MaxContinuations = 8;

    private string? _started;
    private string? _refusal;

    /// <summary>Runs the hooks of the session's start; their context joins the first prompt that runs.</summary>
    /// <param name="sessionId">The session's id; null when the run is not recorded.</param>
    /// <param name="history">The conversation the run starts with. The system prompt alone is a new session.</param>
    /// <param name="cancellationToken">Stops the hooks.</param>
    public async Task StartAsync(string? sessionId, IEnumerable<ChatMessage> history, CancellationToken cancellationToken)
    {
        hooks.SessionId = sessionId;
        if (!hooks.Has(HookEvent.SessionStart))
        {
            return;
        }

        var source = history.Any(message => message.Role != ChatRole.System) ? "resume" : "startup";
        var verdict = await hooks.RunAsync(HookEvent.SessionStart, [source], new JsonObject { ["source"] = source }, cancellationToken);
        _started = HookContext.Block(HookEvent.SessionStart, verdict.Contexts);
        _refusal = verdict.EndTurn;
    }

    /// <summary>The prompt as the model gets it: with what the hooks add after it.</summary>
    /// <exception cref="PromptRefusedException">A hook refused it.</exception>
    public async Task<string> PrepareAsync(string prompt, CancellationToken cancellationToken)
    {
        if (_refusal is { } refusal)
        {
            throw new PromptRefusedException(refusal);
        }

        string? said = null;
        if (hooks.Has(HookEvent.UserPromptSubmit))
        {
            var verdict = await hooks.RunAsync(HookEvent.UserPromptSubmit, [], new JsonObject { ["prompt"] = prompt }, cancellationToken);
            if ((verdict.EndTurn ?? verdict.Block) is { } reason)
            {
                throw new PromptRefusedException(reason);
            }

            said = HookContext.Block(HookEvent.UserPromptSubmit, verdict.Contexts);
        }

        var parts = new[] { prompt, _started, said }.OfType<string>();
        _started = null;
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// The turn, and the ones the stop hooks ask for after it, as one: their chunks in order and one final record of them all.
    /// </summary>
    /// <param name="turn">The turn of the prompt.</param>
    /// <param name="again">Starts another turn of the conversation with the given prompt.</param>
    /// <param name="cancellationToken">Stops the hooks.</param>
    public async IAsyncEnumerable<AgentResponseChunk> RunAsync(
        IAsyncEnumerable<AgentResponseChunk> turn,
        Func<string, IAsyncEnumerable<AgentResponseChunk>> again,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        TurnRecord? total = null;
        for (var continued = 0; ; continued++)
        {
            AgentResponseChunk? last = null;
            await foreach (var chunk in turn.WithCancellation(cancellationToken))
            {
                if (chunk.Turn is null)
                {
                    yield return chunk;
                }
                else
                {
                    last = chunk;
                }
            }

            if (last?.Turn is not { } record)
            {
                yield break;
            }

            if (!IsAskedAbout(record.StopReason))
            {
                yield return total is null ? last : last with { Turn = Merge(total, record) };
                yield break;
            }

            // The answer is complete: what came with its end is passed on before the hooks run, which may take minutes or be cut off.
            yield return last with { Turn = null };
            var next = await AfterAsync(record.Content, continued, cancellationToken);
            // What followed the text of the turn belongs to the text of the whole, now that its own chunk has passed.
            record = last.Addendum is { } addendum ? record with { Content = Joined(record.Content, addendum) } : record;
            total = total is null ? record : Merge(total, record);
            if (next is null)
            {
                yield return new AgentResponseChunk { Turn = total };
                yield break;
            }

            if (record.Content.Length > 0)
            {
                yield return new AgentResponseChunk { TextDelta = "\n\n" };
            }

            turn = again(next);
        }
    }

    /// <summary>The answer to a prompt, and the ones the stop hooks ask for after it.</summary>
    public async IAsyncEnumerable<AgentResponse> RunAsync(
        string prompt, Func<string, Task<AgentResponse>> respond, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? next = prompt;
        for (var continued = 0; next is not null; continued++)
        {
            var response = await respond(next);
            yield return response;
            next = IsAskedAbout(response.StopReason) ? await AfterAsync(response.Content, continued, cancellationToken) : null;
        }
    }

    // A turn that did not end by itself - cut off, stopped by a guard, waiting for the client's tools - is not asked about.
    private bool IsAskedAbout(TurnStopReason reason) => reason == TurnStopReason.Completed && hooks.Has(HookEvent.Stop);

    // The prompt that sends the model back to work; null when the turn may end.
    private async Task<string?> AfterAsync(string answer, int continued, CancellationToken cancellationToken)
    {
        var verdict = await hooks.RunAsync(
            HookEvent.Stop, [], new JsonObject { ["stop_hook_active"] = continued > 0, ["last_assistant_message"] = answer }, cancellationToken);
        if (verdict.EndTurn is not null || (verdict.Block is null && verdict.Contexts.Count == 0))
        {
            return null;
        }

        if (continued >= MaxContinuations)
        {
            hooks.Notice($"The Stop hooks sent the model back {MaxContinuations} times in a row; the turn ends here.");
            return null;
        }

        return HookContext.Block(HookEvent.Stop, verdict.Block is { } blocked ? [blocked, .. verdict.Contexts] : verdict.Contexts);
    }

    private static TurnRecord Merge(TurnRecord first, TurnRecord second) => second with
    {
        Content = Joined(first.Content, second.Content),
        ToolCalls = [.. first.ToolCalls, .. second.ToolCalls],
        Messages = [.. first.Messages, .. second.Messages],
        Usage = first.Usage is { } a && second.Usage is { } b
            ? new TokenUsage
            {
                InputTokens = a.InputTokens + b.InputTokens,
                OutputTokens = a.OutputTokens + b.OutputTokens,
                CachedInputTokens = a.CachedInputTokens + b.CachedInputTokens,
            }
            : first.Usage ?? second.Usage,
        ThinkingContent = first.ThinkingContent is { } earlier && second.ThinkingContent is { } later
            ? new ThinkingContent
            {
                Content = Joined(earlier.Content ?? string.Empty, later.Content ?? string.Empty),
                TokenCount = earlier.TokenCount is null && later.TokenCount is null ? null : (earlier.TokenCount ?? 0) + (later.TokenCount ?? 0),
            }
            : first.ThinkingContent ?? second.ThinkingContent,
    };

    private static string Joined(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : $"{first}\n\n{second}";
}
