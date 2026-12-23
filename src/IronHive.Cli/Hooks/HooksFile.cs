using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IronHive.Cli.Hooks;

/// <summary>The moments of a session a hook can run at. The names are the ones the file and the hook's input use.</summary>
internal enum HookEvent
{
    /// <summary>A session was opened: its context joins the first prompt.</summary>
    SessionStart,

    /// <summary>A person's prompt, before the model gets it: it can add context or refuse the prompt.</summary>
    UserPromptSubmit,

    /// <summary>A tool call, before the permission rules see it: it can refuse it, make it ask, or change its input.</summary>
    PreToolUse,

    /// <summary>A tool returned: it can add context to the result or replace it.</summary>
    PostToolUse,

    /// <summary>A tool threw: it can add context to the error.</summary>
    PostToolUseFailure,

    /// <summary>The model finished its answer: it can send the model back to work.</summary>
    Stop,
}

/// <summary>What a hook does: a program (<see cref="Command"/>) or a tool of a connected MCP server (<see cref="Server"/>, <see cref="Tool"/>).</summary>
internal sealed record HookHandler
{
    /// <summary>The shell command line, or the program when <see cref="Arguments"/> is set.</summary>
    public string? Command { get; init; }

    /// <summary>Set: <see cref="Command"/> is started directly with these arguments, without a shell.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>The command line is written for PowerShell; null picks the platform's default.</summary>
    public bool? PowerShell { get; init; }

    public string? Server { get; init; }

    public string? Tool { get; init; }

    public JsonObject? Input { get; init; }

    /// <summary>What the program finds in its environment beside what every hook does.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public TimeSpan? Timeout { get; init; }

    /// <summary>A hook that could not give its verdict stops what it was asked about.</summary>
    public bool BlocksOnFailure { get; init; }

    /// <summary>The hook as a person recognises it.</summary>
    public string Name => Label ?? (Server is null
        ? string.Join(' ', new[] { Command! }.Concat(Arguments ?? []))
        : $"{Server}: {Tool}");

    /// <summary>What <see cref="Name"/> says when the arguments hold something nobody should read.</summary>
    public string? Label { get; init; }
}

/// <summary>One hook, the event it runs at and what it is run for.</summary>
internal sealed record HookRule(HookEvent Event, string Matcher, HookHandler Handler)
{
    private readonly Regex? _pattern = PatternOf(Matcher);
    private readonly HashSet<string> _names = [.. NamesIn(Matcher)];

    /// <summary>Whether the rule covers a call or a start known by any of these names. None: the event has nothing to match.</summary>
    public bool Matches(IReadOnlyList<string> names) =>
        names.Count == 0 || Matcher is "" or "*" || names.Any(name => _pattern is null ? _names.Contains(name) : Matches(_pattern, name));

    private static bool Matches(Regex pattern, string name)
    {
        try
        {
            return pattern.IsMatch(name);
        }
        catch (RegexMatchTimeoutException)
        {
            // Run once too often rather than let a call pass a check it was meant for.
            return true;
        }
    }

    /// <summary>The names a plain matcher lists; empty for a pattern.</summary>
    public static string[] NamesIn(string matcher) =>
        IsPlain(matcher) ? matcher.Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];

    private static bool IsPlain(string matcher) =>
        matcher.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ' or ',' or '|');

    private static Regex? PatternOf(string matcher) =>
        matcher is "" or "*" || IsPlain(matcher) ? null : new Regex(matcher, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

/// <summary>
/// The hooks one file declares, in the shape Claude Code writes them (<c>{"hooks": {"PreToolUse": [{"matcher": …, "hooks": […]}]}}</c>).
/// What the file asks for and this host does not do is in <see cref="Notes"/>, never dropped in silence.
/// </summary>
internal sealed record HooksFile(IReadOnlyList<HookRule> Rules, IReadOnlyList<string> Notes)
{
    /// <summary>The file's name, in the IronHive home and in a folder's <c>.ironhive</c>.</summary>
    public const string Name = "hooks.json";

    public static HooksFile Empty { get; } = new([], []);

    // What the tools of Claude Code that have a counterpart here are called: a matcher copied from there would never match.
    private static readonly Dictionary<string, string> Counterparts = new(StringComparer.Ordinal)
    {
        ["Bash"] = "ExecuteCommand",
        ["PowerShell"] = "ExecuteCommand",
        ["Read"] = "ReadFile",
        ["Write"] = "WriteFile",
        ["Edit"] = "EditFile",
        ["MultiEdit"] = "EditFile",
        ["Glob"] = "GlobFiles",
        ["Grep"] = "GrepFiles",
    };

    private static readonly string[] FileFields = ["hooks", "$schema", "description"];
    private static readonly string[] GroupFields = ["matcher", "hooks"];

    // The last one is what a terminal of Claude Code shows meanwhile: nothing a hook does depends on it.
    private static readonly string[] HandlerFields =
        ["type", "command", "args", "shell", "server", "tool", "input", "timeout", "onFailure", "async", "asyncRewake", "statusMessage"];

    /// <summary>Reads the file's content.</summary>
    /// <exception cref="FormatException">It is not JSON, or a part of it does not say what to run.</exception>
    public static HooksFile Parse(ReadOnlySpan<byte> content)
    {
        JsonNode? root;
        try
        {
            root = HookJson.Parse(content.StartsWith("\uFEFF"u8) ? content[3..] : content, lenient: true);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"it is not valid JSON ({ex.Message})", ex);
        }

        if (root is not JsonObject document || document["hooks"] is not JsonObject events)
        {
            throw new FormatException("it needs an object \"hooks\" with an entry per event");
        }

        var rules = new List<HookRule>();
        var notes = new List<string>();
        NoteUnread(document, FileFields, "the file", notes);
        foreach (var (name, groups) in events)
        {
            if (!Enum.GetNames<HookEvent>().Contains(name, StringComparer.Ordinal))
            {
                notes.Add($"no hook runs at {name}: the events are {string.Join(", ", Enum.GetNames<HookEvent>())}");
                continue;
            }

            if (groups is not JsonArray list)
            {
                throw new FormatException($"{name} must be a list");
            }

            for (var i = 0; i < list.Count; i++)
            {
                ReadGroup(Enum.Parse<HookEvent>(name), list[i], $"{name}[{i}]", rules, notes);
            }
        }

        return new HooksFile(rules, notes);
    }

    private static void ReadGroup(HookEvent at, JsonNode? node, string place, List<HookRule> rules, List<string> notes)
    {
        if (node is not JsonObject group || group["hooks"] is not JsonArray handlers)
        {
            throw new FormatException($"{place} must be an object with a list \"hooks\"");
        }

        NoteUnread(group, GroupFields, place, notes);
        // These two have nothing to match: every one of their hooks runs.
        var matcher = at is HookEvent.UserPromptSubmit or HookEvent.Stop ? string.Empty : TextOf(group, "matcher", place) ?? string.Empty;
        if (at is HookEvent.PreToolUse or HookEvent.PostToolUse or HookEvent.PostToolUseFailure)
        {
            var named = HookRule.NamesIn(matcher);
            foreach (var foreign in named.Where(name => Counterparts.TryGetValue(name, out var here) && !named.Contains(here)))
            {
                notes.Add($"{place}: no tool here is called {foreign}; its counterpart is {Counterparts[foreign]}");
            }
        }

        for (var i = 0; i < handlers.Count; i++)
        {
            var where = $"{place}.hooks[{i}]";
            if (handlers[i] is not JsonObject handler)
            {
                throw new FormatException($"{where} must be an object");
            }

            if (ReadHandler(handler, where, notes) is not { } read)
            {
                continue;
            }

            try
            {
                rules.Add(new HookRule(at, matcher, read));
            }
            catch (ArgumentException ex)
            {
                throw new FormatException($"{place}: the matcher \"{matcher}\" is not a valid pattern ({ex.Message})", ex);
            }
        }
    }

    // Null: a kind of hook, or a condition on it, that this host does not have.
    private static HookHandler? ReadHandler(JsonObject handler, string place, List<string> notes)
    {
        var type = TextOf(handler, "type", place);
        if (type is not ("command" or "mcp_tool"))
        {
            notes.Add($"{place} is not run: a hook of type {type ?? "(none)"} is not supported, only command and mcp_tool");
            return null;
        }

        if (handler.ContainsKey("if"))
        {
            // Run without its condition it would act on calls it was not meant for.
            notes.Add($"{place} is not run: the field \"if\" is not supported; check the input in the hook itself");
            return null;
        }

        NoteUnread(handler, HandlerFields, place, notes);
        if (IsTrue(handler, "async") || IsTrue(handler, "asyncRewake"))
        {
            notes.Add($"{place} is waited for: a hook does not run in the background");
        }

        var common = new HookHandler
        {
            Timeout = TimeoutOf(handler, place),
            BlocksOnFailure = TextOf(handler, "onFailure", place) switch
            {
                null or "continue" => false,
                "block" => true,
                var other => throw new FormatException($"{place}: onFailure is \"continue\" or \"block\", not \"{other}\""),
            },
        };

        if (type == "mcp_tool")
        {
            return common with
            {
                Server = Required(handler, "server", place),
                Tool = Required(handler, "tool", place),
                Input = handler["input"] switch
                {
                    null => null,
                    JsonObject input => (JsonObject)input.DeepClone(),
                    _ => throw new FormatException($"{place}: input must be an object"),
                },
            };
        }

        return common with
        {
            Command = Required(handler, "command", place),
            Arguments = handler["args"] switch
            {
                null => null,
                JsonArray args when args.All(arg => arg?.GetValueKind() == JsonValueKind.String) => [.. args.Select(arg => arg!.GetValue<string>())],
                _ => throw new FormatException($"{place}: args must be a list of strings"),
            },
            PowerShell = TextOf(handler, "shell", place) switch
            {
                null => null,
                "bash" => false,
                "powershell" => true,
                var other => throw new FormatException($"{place}: shell is \"bash\" or \"powershell\", not \"{other}\""),
            },
        };
    }

    // A misspelt "onFailure" is a guard that lets everything pass, a misspelt "matcher" a hook that runs at every call.
    private static void NoteUnread(JsonObject from, string[] known, string place, List<string> notes)
    {
        foreach (var name in from.Select(field => field.Key).Where(name => !known.Contains(name, StringComparer.Ordinal)))
        {
            notes.Add($"{place}: the field \"{name}\" is not one this host reads");
        }
    }

    private static TimeSpan? TimeoutOf(JsonObject handler, string place)
    {
        if (handler["timeout"] is not { } value)
        {
            return null;
        }

        // The upper bound is what a timer takes; a day is longer than any turn waits.
        return value.GetValueKind() == JsonValueKind.Number && value.GetValue<double>() is > 0 and <= 86400 and var seconds
            ? TimeSpan.FromSeconds(seconds)
            : throw new FormatException($"{place}: timeout is a number of seconds, more than 0 and at most 86400");
    }

    private static string Required(JsonObject from, string field, string place) =>
        TextOf(from, field, place) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException($"{place} needs \"{field}\"");

    private static string? TextOf(JsonObject from, string field, string place) => from[field] switch
    {
        null => null,
        var value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        _ => throw new FormatException($"{place}: {field} must be a string"),
    };

    private static bool IsTrue(JsonObject from, string field) => from[field]?.GetValueKind() == JsonValueKind.True;
}
