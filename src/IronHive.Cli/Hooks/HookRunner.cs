using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IronHive.Agent.Mcp;
using IronHive.Agent.Mode;
using IronHive.Cli.Services;

namespace IronHive.Cli.Hooks;

/// <summary>What the hooks of one event said together.</summary>
internal sealed record HookVerdict
{
    public static HookVerdict None { get; } = new();

    /// <summary>One hook refusing is enough.</summary>
    public string? Block { get; init; }

    public string? Ask { get; init; }

    public IReadOnlyList<string> Contexts { get; init; } = [];

    public JsonObject? UpdatedInput { get; init; }

    public JsonNode? UpdatedOutput { get; init; }

    public string? EndTurn { get; init; }
}

/// <summary>
/// Runs the hooks of this process: the ones of the person's <c>~/.ironhive/hooks.json</c> and, as far as a person approved
/// them, of the working folder's <c>.ironhive/hooks.json</c>. The hooks of one event run at the same time.
/// </summary>
public sealed partial class HookRunner
{
    // How long a hook may run when it does not say: a prompt waits for its hooks before anything is shown.
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PromptTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IReadOnlyList<HookRule> _rules;
    private readonly string _folder;
    private readonly IMcpPluginManager? _servers;
    private readonly Func<IEnumerable<string>> _removedVariables;
    private readonly IModeManager? _modes;
    private readonly TextWriter _notices;
    private readonly Lock _noticing = new();

    /// <param name="rules">The hooks, in the order their contexts are given to the model.</param>
    /// <param name="folder">The working folder: where a program is started.</param>
    /// <param name="servers">The connected MCP servers, for the hooks that call one.</param>
    /// <param name="removedVariables">The environment variables a program does not get, as the shell tool's commands do not.</param>
    /// <param name="modes">Says whether the session is planning.</param>
    /// <param name="notices">Where a hook's message for the person and a hook's failure go (stderr).</param>
    internal HookRunner(
        IReadOnlyList<HookRule> rules, string folder, IMcpPluginManager? servers = null, Func<IEnumerable<string>>? removedVariables = null,
        IModeManager? modes = null, TextWriter? notices = null)
    {
        _rules = rules;
        _folder = folder;
        _servers = servers;
        _removedVariables = removedVariables ?? (() => []);
        _modes = modes;
        _notices = notices ?? TextWriter.Null;
    }

    /// <summary>A runner without any hook.</summary>
    internal static HookRunner None => new([], string.Empty);

    /// <summary>The session the hooks are told about.</summary>
    internal string? SessionId { get; set; }

    internal bool Has(HookEvent at) => _rules.Any(rule => rule.Event == at);

    /// <summary>
    /// Runs the hooks of an event and puts their verdicts together. A hook that fails, or takes too long, has no verdict and says so
    /// to the person; with <c>onFailure: block</c> it blocks.
    /// </summary>
    /// <param name="at">The event.</param>
    /// <param name="names">What a matcher is compared with; none for an event without one.</param>
    /// <param name="fields">What the hooks are told beside the common fields.</param>
    /// <param name="cancellationToken">Stops the hooks.</param>
    internal async Task<HookVerdict> RunAsync(HookEvent at, IReadOnlyList<string> names, JsonObject fields, CancellationToken cancellationToken)
    {
        var due = _rules.Where(rule => rule.Event == at && rule.Matches(names)).Select(rule => rule.Handler).ToList();
        if (due.Count == 0)
        {
            return HookVerdict.None;
        }

        var input = new JsonObject
        {
            ["session_id"] = SessionId,
            ["cwd"] = _folder,
            ["permission_mode"] = _modes?.CurrentMode == AgentMode.Planning ? "plan" : "default",
            ["hook_event_name"] = at.ToString(),
        };
        foreach (var (name, value) in fields)
        {
            input[name] = value?.DeepClone();
        }

        var results = await Task.WhenAll(due.Select(hook => RunOneAsync(hook, at, input, cancellationToken)));
        return new HookVerdict
        {
            Block = Joined(results.Select(result => result.Block)),
            Ask = Joined(results.Select(result => result.Ask)),
            Contexts = [.. results.Select(result => result.Context).OfType<string>()],
            // Each was given the same input: two changes cannot be put together, so the first in the file's order holds.
            UpdatedInput = results.Select(result => result.UpdatedInput).FirstOrDefault(changed => changed is not null),
            UpdatedOutput = results.Select(result => result.UpdatedOutput).FirstOrDefault(changed => changed is not null),
            EndTurn = Joined(results.Select(result => result.EndTurn)),
        };
    }

    /// <summary>The names a matcher can know a tool by: its own and, for the tool of an MCP server, <c>mcp__server__tool</c>.</summary>
    internal async Task<IReadOnlyList<string>> NamesOfAsync(string tool, CancellationToken cancellationToken)
    {
        if (_servers?.IsMcpTool(tool) != true)
        {
            return [tool];
        }

        var names = new List<string>();
        var unsure = new List<string>();
        foreach (var server in _servers.ConnectedPlugins.Order(StringComparer.Ordinal))
        {
            try
            {
                if ((await _servers.GetToolsAsync(server, cancellationToken)).Any(listed => string.Equals(listed.Name, tool, StringComparison.Ordinal)))
                {
                    names.Add($"mcp__{server}__{tool}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A guard on this server's tools must not miss the call because the server did not list them this once.
                unsure.Add($"mcp__{server}__{tool}");
            }
        }

        if (names.Count == 0)
        {
            names = unsure;
        }

        // A server's name can hold what a tool's name cannot ("plugin:hub:hub"); Claude Code writes '_' there.
        return [.. names, .. names.Select(Written).Except(names), tool];
    }

    private static string Written(string name) =>
        new([.. name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);

    /// <summary>
    /// Something for the person. What a hook says can repeat a file or a page it read, so what a terminal would act on is written out,
    /// and only the first line starts at the margin.
    /// </summary>
    internal void Notice(string line)
    {
        lock (_noticing)
        {
            _notices.WriteLine(string.Join($"{Environment.NewLine}  ", line.ReplaceLineEndings("\n").Split('\n').Select(ApprovalArguments.Visible)));
        }
    }

    private static string? Joined(IEnumerable<string?> texts) => string.Join("\n", texts.OfType<string>().Distinct()) is { Length: > 0 } text ? text : null;

    private async Task<HookResult> RunOneAsync(HookHandler hook, HookEvent at, JsonObject input, CancellationToken cancellationToken)
    {
        var limit = hook.Timeout ?? (at == HookEvent.UserPromptSubmit ? PromptTimeout : DefaultTimeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limit);
        HookResult result;
        try
        {
            if (hook.Server is null)
            {
                var (exitCode, output, error, cut) = await HookProcess.RunAsync(
                    hook, _folder, input.ToJsonString(Format), _removedVariables(), deadline.Token, cancellationToken);
                result = HookResult.Read(at, exitCode, output, error, hook.BlocksOnFailure, cut);
            }
            else
            {
                result = await CallAsync(hook, at, input, deadline.Token);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            result = new HookResult
            {
                Failure = deadline.IsCancellationRequested ? $"it did not finish within {limit.TotalSeconds:0.###} s" : ex.Message,
            };
        }

        if (result.Message is { } message)
        {
            Notice($"{at} hook: {message}");
        }

        if (result.Failure is not { } failure)
        {
            // Nothing is left to refuse at the start of a session; the person reads why the hook objected.
            if (at == HookEvent.SessionStart && result.Block is { } objection)
            {
                Notice($"{at} hook ({hook.Name}): {objection}");
            }

            return result;
        }

        // At a stop, blocking would send the model back to work on a hook it cannot repair.
        if (hook.BlocksOnFailure && at != HookEvent.Stop)
        {
            Notice($"{at} hook failed, and blocks because of its onFailure ({hook.Name}): {failure}");
            return new HookResult { Block = $"a hook that has to approve this failed ({failure})" };
        }

        Notice($"{at} hook failed ({hook.Name}): {failure}");
        return new HookResult();
    }

    private async Task<HookResult> CallAsync(HookHandler hook, HookEvent at, JsonObject input, CancellationToken cancellationToken)
    {
        if (_servers?.ConnectedPlugins.Contains(hook.Server!) != true)
        {
            return new HookResult { Failure = $"the MCP server '{hook.Server}' is not connected" };
        }

        var arguments = hook.Input?.ToDictionary(field => field.Key, field => Filled(field.Value, input) as object);
        // A server that does not watch its token must not hold the turn past the hook's limit.
        var answer = await _servers.CallToolAsync(hook.Server!, hook.Tool!, arguments!, cancellationToken).WaitAsync(cancellationToken);
        if (answer.AwaitingInput is not null)
        {
            return new HookResult { Failure = "the server asked a person something before it could answer, which a hook cannot wait for" };
        }

        return answer.IsError
            ? new HookResult { Failure = $"the tool answered with an error: {answer.Content}" }
            : HookResult.Read(at, exitCode: 0, answer.Content ?? string.Empty, error: string.Empty, hook.BlocksOnFailure);
    }

    // "${tool_input.path}" is the value at that path of the hook's input; nothing there is an empty text.
    private static JsonNode? Filled(JsonNode? value, JsonObject input) => value switch
    {
        JsonObject fields => new JsonObject(fields.Select(field => KeyValuePair.Create(field.Key, Filled(field.Value, input)))),
        JsonArray items => new JsonArray([.. items.Select(item => Filled(item, input))]),
        JsonValue text when text.GetValueKind() == JsonValueKind.String => Placeholder().Replace(text.GetValue<string>(), match =>
            At(input, match.Groups[1].Value) switch
            {
                null => string.Empty,
                JsonValue found when found.GetValueKind() == JsonValueKind.String => found.GetValue<string>(),
                var found => found.ToJsonString(Format),
            }),
        _ => value?.DeepClone(),
    };

    private static JsonNode? At(JsonNode input, string path)
    {
        JsonNode? node = input;
        foreach (var step in path.Split('.'))
        {
            node = node switch
            {
                JsonObject fields => fields[step],
                JsonArray items when int.TryParse(step, out var index) && index >= 0 && index < items.Count => items[index],
                _ => null,
            };
        }

        return node;
    }

    [GeneratedRegex(@"\$\{([^{}]+)\}")]
    private static partial Regex Placeholder();
}
