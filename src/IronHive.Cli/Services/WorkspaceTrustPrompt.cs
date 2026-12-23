using IronHive.Cli.Infrastructure;
using Spectre.Console;

namespace IronHive.Cli.Services;

/// <summary>Asks the person at the terminal about what the working folder brings.</summary>
internal static class WorkspaceTrustPrompt
{
    internal const string Refuse = "Start without them";
    internal const string Approve = "Use them, and ask again when they change";

    /// <summary>Shows every request whole and returns whether the person approves them all.</summary>
    public static bool Ask(string folder, IReadOnlyList<WorkspaceRequest> requests) => Ask(AnsiConsole.Console, folder, requests);

    internal static bool Ask(IAnsiConsole console, string folder, IReadOnlyList<WorkspaceRequest> requests)
    {
        console.MarkupLine($"[bold yellow]This folder brings its own addresses or programs:[/] {Literal(folder)}");
        foreach (var request in requests)
        {
            console.MarkupLine($"  [bold]{Literal(request.File)}[/]{(request.Changed ? " [yellow](changed since you approved it)[/]" : string.Empty)}");
            foreach (var line in request.Lines)
            {
                // Two columns: a long line that wraps stays right of the margin, so it cannot pass for an entry of its own.
                console.Write(new Grid()
                    .AddColumn(new GridColumn().NoWrap().Width(4).Padding(0, 0))
                    .AddColumn(new GridColumn().Padding(0, 0))
                    .AddRow(string.Empty, Literal(line)));
            }
        }

        console.MarkupLine("They decide where your requests and API keys go, and which programs start on this computer.");
        return console.Prompt(new SelectionPrompt<string>()
            .Title("Use them only if you trust whoever wrote this folder.")
            .AddChoices(Refuse, Approve)) == Approve;
    }

    private static string Literal(string text) => ConsoleApprovalService.Literal(text);
}
