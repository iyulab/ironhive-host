using System.Runtime.CompilerServices;
using System.Text.Json;
using IronHive.Agent.Loop;
using IronHive.Agent.Mode;
using IronHive.Host.Protocol;

namespace IronHive.Host.Server;

/// <summary>
/// Extension methods that convert <see cref="AgentResponseChunk"/> streams
/// into <see cref="ServerEvent"/> streams, optionally recording to an <see cref="IExecutionLogger"/>.
/// </summary>
public static class AgentResponseMapper
{
    /// <summary>
    /// Transforms an async stream of agent response chunks into server events.
    /// If a logger is provided, tool calls are recorded automatically.
    /// </summary>
    public static IAsyncEnumerable<ServerEvent> ToServerEvents(
        this IAsyncEnumerable<AgentResponseChunk> chunks,
        IExecutionLogger? logger = null,
        CancellationToken ct = default)
        => chunks.ToServerEvents(pricing: null, logger, ct);

    /// <summary>
    /// Transforms an async stream of agent response chunks into server events, pricing the turn's usage at
    /// <paramref name="pricing"/>'s rates (<see cref="TurnEndEvent.CostUsd"/>). If a logger is provided, tool calls are
    /// recorded automatically.
    /// </summary>
    /// <param name="chunks">The turn's chunks.</param>
    /// <param name="pricing">The model's catalog entry (<c>TokenMeter.ModelCatalog.FindModel</c>); null leaves the cost
    /// unknown.</param>
    /// <param name="logger">Records tool calls when set.</param>
    /// <param name="ct">Cancels the enumeration.</param>
    public static IAsyncEnumerable<ServerEvent> ToServerEvents(
        this IAsyncEnumerable<AgentResponseChunk> chunks,
        TokenMeter.ModelInfo? pricing,
        IExecutionLogger? logger = null,
        CancellationToken ct = default)
        => chunks.ToServerEvents(pricing, logger, awaitingInput: null, ct);

    /// <summary>
    /// <see cref="ToServerEvents(IAsyncEnumerable{AgentResponseChunk}, TokenMeter.ModelInfo?, IExecutionLogger?, CancellationToken)"/>
    /// for a host that releases MCP calls to wait for the person (<c>HitlBridge.ElicitationDeferAfter</c>): a call
    /// <paramref name="awaitingInput"/> says waits for an answer is reported with <see cref="ToolRefusalCodes.AwaitingInput"/>
    /// and <see cref="ToolEndEvent.Success"/> false - the tool has not finished.
    /// </summary>
    /// <param name="chunks">The turn's chunks.</param>
    /// <param name="pricing">The model's catalog entry; null leaves the cost unknown.</param>
    /// <param name="logger">Records tool calls when set.</param>
    /// <param name="awaitingInput">Whether the call with this model call id is released and waits for the person's answer
    /// (<c>HitlBridge.IsAwaitingInput</c>); null means none is.</param>
    /// <param name="ct">Cancels the enumeration.</param>
    public static async IAsyncEnumerable<ServerEvent> ToServerEvents(
        this IAsyncEnumerable<AgentResponseChunk> chunks,
        TokenMeter.ModelInfo? pricing,
        IExecutionLogger? logger,
        Func<string?, bool>? awaitingInput,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var end = new TurnEndBuilder(pricing);
        // Outcomes already relayed as they arrived; the final turn record repeats them (built by the same rule). Matched by
        // CallId when there is one — two records of one call need not be equal by value (Stats is a dictionary).
        var relayed = new List<ToolCallResult>();

        await foreach (var chunk in chunks.WithCancellation(ct))
        {
            if (logger is not null)
            {
                await logger.ProcessChunkAsync(chunk, cancellationToken: ct);
            }

            if (chunk.TextDelta is not null)
            {
                yield return new TextDeltaEvent(chunk.TextDelta);
            }

            // The loop streams extended-thinking content on its own field and the protocol has an
            // event for it; the two were never connected, so a client with a thinking pane got
            // nothing while the console path rendered it.
            if (chunk.ThinkingDelta is not null)
            {
                yield return new ThinkingDeltaEvent(chunk.ThinkingDelta);
            }

            // An observer's note rides on the final chunk as its own field; relay it as its own event
            // so the client can tell it from the model's text.
            if (chunk.Addendum is not null)
            {
                yield return new AddendumEvent(chunk.Addendum);
            }

            // One start per call: argument fragments of a call still being written (IsComplete false, when the loop
            // streams tool arguments) are progress, and the complete call that follows names the tool again.
            if (chunk.ToolCallDelta is { IsComplete: true, NameDelta: { } toolName } started)
            {
                yield return new ToolStartEvent(toolName, ArgumentsOf(started.ArgumentsDelta), started.Id);
            }

            // A tool's outcome, the moment it arrives — a client's step timeline shows each result as the tool
            // finishes instead of all of them when the turn ends.
            if (chunk.ToolResult is { Success: { } arrivedSuccess } arrived)
            {
                relayed.Add(arrived);
                var waitingForInput = awaitingInput?.Invoke(arrived.CallId) == true;
                yield return new ToolEndEvent(arrived.ToolName, arrivedSuccess && !waitingForInput, arrived.Result, arrived.CallId)
                {
                    Refusal = waitingForInput ? ToolRefusalCodes.AwaitingInput : arrived.RefusalKind is { } refused ? TurnWireNames.Of(refused) : null,
                    Stats = arrived.Stats,
                };
            }

            // The final chunk carries the turn's consolidated tool outcomes. Relay each one whose outcome is known
            // and that did not already arrive on its own chunk — including a permission gate's refusal
            // (Success = false) — so a client sees what every tool returned, not only that it started.
            if (chunk.Turn is not null)
            {
                foreach (var call in chunk.Turn.ToolCalls)
                {
                    if (RemoveRelayed(relayed, call))
                    {
                        continue;
                    }
                    if (call.Success is { } success)
                    {
                        var waitingForInput = awaitingInput?.Invoke(call.CallId) == true;
                        yield return new ToolEndEvent(call.ToolName, success && !waitingForInput, call.Result, call.CallId)
                        {
                            Refusal = waitingForInput ? ToolRefusalCodes.AwaitingInput : call.RefusalKind is { } refused ? TurnWireNames.Of(refused) : null,
                            Stats = call.Stats,
                        };
                    }
                }
            }

            end.Add(chunk);
        }

        yield return end.Build();
    }

    // The arguments the model sent, as the JSON it sent: a client that asks a person to approve a call needs to show them.
    // A complete call carries parseable JSON (or none for a call without arguments); anything unreadable is left out rather
    // than failing the stream.
    private static JsonElement? ArgumentsOf(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(arguments);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool RemoveRelayed(List<ToolCallResult> relayed, ToolCallResult call)
    {
        var index = call.CallId is { } id
            ? relayed.FindIndex(r => r.CallId == id)
            : relayed.IndexOf(call);
        if (index < 0)
        {
            return false;
        }

        relayed.RemoveAt(index);
        return true;
    }
}
