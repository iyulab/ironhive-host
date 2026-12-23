using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IronHive.Cli.Hooks;

/// <summary>What one hook said, read the same way whether a program printed it or an MCP tool returned it.</summary>
internal sealed record HookResult
{
    /// <summary>The longest text one field of one hook puts in front of the model.</summary>
    internal const int MaxText = 10_000;

    // An object that sets none of these says nothing to the host: it is the hook's text, like any other output.
    private static readonly string[] Fields =
        ["continue", "stopReason", "suppressOutput", "systemMessage", "terminalSequence", "decision", "reason", "hookSpecificOutput"];

    /// <summary>Why the hook gave no verdict: it could not run, ran too long, or printed what cannot be read.</summary>
    public string? Failure { get; init; }

    /// <summary>Set: refuse the call or the prompt, or go on working at a stop, for this reason.</summary>
    public string? Block { get; init; }

    /// <summary>Set: a person decides about the call.</summary>
    public string? Ask { get; init; }

    /// <summary>For the model.</summary>
    public string? Context { get; init; }

    /// <summary>For the person.</summary>
    public string? Message { get; init; }

    public JsonObject? UpdatedInput { get; init; }

    public JsonNode? UpdatedOutput { get; init; }

    /// <summary>Set: the turn ends here, for this reason.</summary>
    public string? EndTurn { get; init; }

    /// <summary>Reads what a hook left behind.</summary>
    /// <param name="at">The event it ran at.</param>
    /// <param name="exitCode">The program's exit code; 0 for a tool that answered.</param>
    /// <param name="output">What it printed, or the tool's text.</param>
    /// <param name="error">What it printed on stderr.</param>
    /// <param name="cut">Its output was longer than what is read of it.</param>
    /// <param name="strict">A hook whose failure blocks: an exit code other than 0 and 2 is a failure whatever was printed.</param>
    public static HookResult Read(HookEvent at, int exitCode, string output, string error, bool strict, bool cut = false)
    {
        var text = output.Trim();
        var reason = Cut(error.Trim() is { Length: > 0 } said ? said : "the hook gave no reason");
        if (strict && exitCode is not (0 or 2))
        {
            return new HookResult { Failure = $"exit code {exitCode}: {reason}" };
        }

        if (cut && exitCode != 2 && text.StartsWith('{'))
        {
            return new HookResult { Failure = "its output is too long to be read whole" };
        }

        JsonObject? json = null;
        if (text.StartsWith('{') && text.EndsWith('}'))
        {
            try
            {
                json = HookJson.Parse(Encoding.UTF8.GetBytes(text)) as JsonObject;
            }
            catch (FormatException ex)
            {
                return exitCode == 2 ? new HookResult { Block = reason } : new HookResult { Failure = $"its output is not valid JSON ({ex.Message})" };
            }
        }

        if (json is null || (json.Count > 0 && !Fields.Any(json.ContainsKey)))
        {
            return exitCode switch
            {
                2 => new HookResult { Block = reason },
                0 => new HookResult { Context = at is HookEvent.SessionStart or HookEvent.UserPromptSubmit && text.Length > 0 ? Cut(text) : null },
                _ => new HookResult { Failure = $"exit code {exitCode}: {reason}" },
            };
        }

        HookResult result;
        try
        {
            result = FromJson(at, json);
        }
        catch (FormatException ex)
        {
            return exitCode == 2 ? new HookResult { Block = reason } : new HookResult { Failure = $"its output cannot be read: {ex.Message}" };
        }

        // Exit code 2 blocks whatever the fields allow - except the one that ends the turn, which at a stop means the same as stopping.
        return exitCode == 2 && result.Block is null && !(at == HookEvent.Stop && result.EndTurn is not null)
            ? result with { Block = reason }
            : result;
    }

    private static HookResult FromJson(HookEvent at, JsonObject json)
    {
        var specific = json["hookSpecificOutput"] switch
        {
            null => [],
            JsonObject fields => fields,
            _ => throw new FormatException("hookSpecificOutput must be an object"),
        };
        if (Text(specific, "hookEventName") is { } name && !string.Equals(name, at.ToString(), StringComparison.Ordinal))
        {
            throw new FormatException($"hookEventName is {name}, but the hook ran at {at}");
        }

        var reason = Text(json, "reason");
        string? block = null;
        string? ask = null;
        switch (Text(json, "decision"))
        {
            case "block":
                block = reason ?? "the hook gave no reason";
                break;
            case null or "approve":
                break;
            case var other:
                throw new FormatException($"decision is \"block\", not \"{other}\"");
        }

        if (at == HookEvent.PreToolUse)
        {
            var why = Text(specific, "permissionDecisionReason") ?? reason ?? "the hook gave no reason";
            switch (Text(specific, "permissionDecision"))
            {
                case "deny":
                    block = why;
                    break;
                // A call can wait for a person here, not for a later run: both mean that somebody decides.
                case "ask" or "defer":
                    ask = why;
                    break;
                // The permission rules decide as they would without the hook.
                case null or "allow":
                    break;
                case var other:
                    throw new FormatException($"permissionDecision is allow, deny or ask, not \"{other}\"");
            }
        }

        return new HookResult
        {
            Block = Cut(block),
            Ask = Cut(ask),
            Context = Cut(Text(specific, "additionalContext")),
            Message = Cut(Text(json, "systemMessage")),
            UpdatedInput = specific["updatedInput"] switch
            {
                null => null,
                JsonObject input => (JsonObject)input.DeepClone(),
                _ => throw new FormatException("updatedInput must be an object"),
            },
            UpdatedOutput = (specific["updatedToolOutput"] ?? specific["updatedMCPToolOutput"])?.DeepClone(),
            EndTurn = json["continue"]?.GetValueKind() == JsonValueKind.False ? Cut(Text(json, "stopReason")) ?? "a hook ended the turn" : null,
        };
    }

    private static string? Text(JsonObject from, string field) => from[field] switch
    {
        null => null,
        var value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>() is { Length: > 0 } text ? text : null,
        _ => throw new FormatException($"{field} must be a string"),
    };

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    private static string? Cut(string? text) =>
        text is null || text.Length <= MaxText ? text : string.Concat(text.AsSpan(0, MaxText), $"\n(cut at {MaxText} of {text.Length} characters)");
}
