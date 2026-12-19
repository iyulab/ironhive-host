using System.Text.Json;

namespace IronHive.Cli.Commands;

/// <summary>What a one-shot run writes on stdout.</summary>
public enum OneShotFormat
{
    /// <summary>Text for a person.</summary>
    Text,

    /// <summary>One JSON document (<c>--output json</c>, <c>run --json</c>).</summary>
    Json,

    /// <summary>JSON Lines, one object per event (<c>--output jsonl</c>).</summary>
    Jsonl,
}

/// <summary>
/// The machine formats' objects that do not come from a turn: a failure before the run starts - an option the parser refuses,
/// a session that cannot be opened, a provider that cannot be created, no prompt. In the same shape as a turn's error, so a
/// reader parses one kind of failure.
/// </summary>
internal static class OneShotWire
{
    private static readonly JsonSerializerOptions Line = new();

    /// <summary>
    /// The format a command line asks for, read from its words before they are parsed - for a failure of the parse itself.
    /// <c>run --server</c> is not a one-shot format and answers <see langword="null"/>.
    /// </summary>
    public static OneShotFormat? Requested(IReadOnlyList<string> args)
    {
        if (args.Contains("--server"))
        {
            return null;
        }

        if (args.Contains("run") && args.Contains("--json"))
        {
            return OneShotFormat.Json;
        }

        for (var i = 0; i < args.Count; i++)
        {
            var value = args[i] switch
            {
                "-o" or "--output" when i + 1 < args.Count => args[i + 1],
                var word when word.StartsWith("--output=", StringComparison.Ordinal) || word.StartsWith("--output:", StringComparison.Ordinal) => word[9..],
                var word when word.StartsWith("-o=", StringComparison.Ordinal) || word.StartsWith("-o:", StringComparison.Ordinal) => word[3..],
                _ => null,
            };

            if (Parse(value) is { } format)
            {
                return format;
            }
        }

        return OneShotFormat.Text;
    }

    /// <summary>The format an <c>--output</c> value names, or <see langword="null"/> for one it does not.</summary>
    public static OneShotFormat? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "json" => OneShotFormat.Json,
        "jsonl" => OneShotFormat.Jsonl,
        "text" => OneShotFormat.Text,
        _ => null,
    };

    /// <summary>The failure object of <paramref name="format"/> for a run that did not start; <see langword="null"/> for text.</summary>
    public static string? StartFailure(OneShotFormat format, string message, string? sessionId = null, string errorKind = RunOutcome.RunErrorKind) => format switch
    {
        OneShotFormat.Json => RunOutcome.FailureJson(RunOutcome.ErrorReason, message, 0, sessionId, errorKind),
        OneShotFormat.Jsonl => JsonSerializer.Serialize(new
        {
            type = "error",
            error = message,
            error_kind = errorKind,
            stop_reason = RunOutcome.ErrorReason,
            session_id = sessionId,
        }, Line),
        _ => null,
    };
}
