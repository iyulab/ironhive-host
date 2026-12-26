using System.Globalization;
using IronHive.Agent.Mode;
using Spectre.Console;

namespace IronHive.Cli.Services;

/// <summary>The interactive session's <c>/approvals</c>: what is always approved now, and taking it back.</summary>
internal static class ApprovalsPrompt
{
    /// <summary>The command's name.</summary>
    public const string Name = "/approvals";

    /// <summary>Whether a line of input is this command (and not a message that only begins like it).</summary>
    public static bool IsMeant(string prompt) =>
        prompt.Split(' ', 2)[0].Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the command and returns what to show, as markup lines.</summary>
    public static IReadOnlyList<string> Run(string prompt, ApprovalMemory memory)
    {
        var words = prompt.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..];
        var allowed = memory.List();
        switch (words)
        {
            case []:
                return allowed.Count == 0
                    ? ["[grey]Nothing is always approved in this session.[/]"]
                    :
                    [
                        "[yellow]Always approved until this session ends:[/]",
                        .. allowed.Select((item, i) => string.Create(CultureInfo.InvariantCulture,
                            $"  [cyan]{i + 1}[/] {ConsoleApprovalService.Literal(item.Label)}")),
                        "[grey]/approvals forget <number> or /approvals forget all takes it back.[/]",
                    ];

            case [var verb, var all] when Is(verb, "forget") && Is(all, "all"):
                memory.Clear();
                return ["Every call that needs approval is asked about again."];

            case [var verb, var number] when Is(verb, "forget")
                && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= allowed.Count:
                memory.Forget(allowed[n - 1].Key);
                return [$"Asked about again: {ConsoleApprovalService.Literal(allowed[n - 1].Label)}"];

            default:
                return ["[yellow]Use /approvals, /approvals forget <number> or /approvals forget all.[/]"];
        }
    }

    private static bool Is(string word, string name) => word.Equals(name, StringComparison.OrdinalIgnoreCase);
}
