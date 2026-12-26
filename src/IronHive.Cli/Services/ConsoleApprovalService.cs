using IronHive.Agent.Invocation;
using IronHive.Agent.Mode;
using Spectre.Console;

namespace IronHive.Cli.Services;

/// <summary>
/// Console-based implementation of human approval service.
/// Uses Spectre.Console for rich terminal UI.
/// </summary>
/// <remarks>
/// Only a terminal can answer a prompt. When stdin or stdout is redirected — <c>run --server</c>
/// speaks JSON Lines on exactly those streams, and a piped one-shot run has nobody at the keyboard —
/// the request is rejected with a reason instead of being prompted, so a prompt never lands inside a
/// protocol stream and an unanswerable question never blocks the process.
/// <para>
/// «Always approve» is offered when the request says what it would cover (<see cref="ApprovalRequest.AlwaysCovers"/>), in
/// those words. <see cref="RememberingApprovalService"/> around this service sets that and remembers the answer.
/// </para>
/// </remarks>
public class ConsoleApprovalService : IHumanApprovalService
{
    private readonly Func<bool> _hasInteractiveConsole;
    private readonly bool _showProposalRecommendation;
    private readonly Func<string> _workingDirectory;
    private readonly Func<string, IReadOnlyList<string>, string> _choose;
    private readonly IAnsiConsole? _console;

    /// <summary>
    /// Creates the service, asking on the process console.
    /// </summary>
    public ConsoleApprovalService()
        : this(static () => !Console.IsInputRedirected && !Console.IsOutputRedirected)
    {
    }

    /// <summary>
    /// Creates the service with an explicit "can I prompt here" test — for hosts that know their
    /// surface better than the process streams do, and for tests.
    /// </summary>
    public ConsoleApprovalService(Func<bool> hasInteractiveConsole)
        : this(hasInteractiveConsole, showProposalRecommendation: false)
    {
    }

    /// <summary>
    /// Creates the service asking on the process console, and says whether a model's proposal shows the option the model
    /// recommends (<c>chatBehavior.showProposalRecommendation</c>; off by default).
    /// </summary>
    public ConsoleApprovalService(bool showProposalRecommendation)
        : this(static () => !Console.IsInputRedirected && !Console.IsOutputRedirected, showProposalRecommendation)
    {
    }

    /// <summary>Creates the service with an explicit "can I prompt here" test and the proposal display choice.</summary>
    public ConsoleApprovalService(Func<bool> hasInteractiveConsole, bool showProposalRecommendation)
        : this(hasInteractiveConsole, showProposalRecommendation, Directory.GetCurrentDirectory, Prompt)
    {
    }

    /// <summary>
    /// Creates the service asking on the process console, for tools that work in <paramref name="workingDirectory"/>:
    /// the file a change is shown against is read from there.
    /// </summary>
    public ConsoleApprovalService(bool showProposalRecommendation, Func<string> workingDirectory)
        : this(static () => !Console.IsInputRedirected && !Console.IsOutputRedirected, showProposalRecommendation,
            workingDirectory, Prompt)
    {
    }

    internal ConsoleApprovalService(
        Func<bool> hasInteractiveConsole,
        bool showProposalRecommendation,
        Func<string> workingDirectory,
        Func<string, IReadOnlyList<string>, string> choose,
        IAnsiConsole? console = null)
    {
        _console = console;
        _hasInteractiveConsole = hasInteractiveConsole ?? throw new ArgumentNullException(nameof(hasInteractiveConsole));
        _showProposalRecommendation = showProposalRecommendation;
        _workingDirectory = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));
        _choose = choose ?? throw new ArgumentNullException(nameof(choose));
    }

    private IAnsiConsole Output => _console ?? AnsiConsole.Console;

    /// <summary>The directory a relative path of a call is read from.</summary>
    internal string WorkingDirectory => _workingDirectory();

    /// <inheritdoc />
    public Task<ApprovalResult> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken = default)
    {
        if (!_hasInteractiveConsole())
        {
            return Task.FromResult(ApprovalResult.NobodyToAsk(
                $"'{request.ToolName}' requires approval but there is no interactive console to ask on"));
        }

        // Display the approval request
        var cut = DisplayApprovalRequest(request);

        // Get user decision
        return Task.FromResult(PromptForApproval(request, cut));
    }

    /// <summary>What the tool's server says it does, as a line of the approval panel; empty when it says nothing worth asking about.</summary>
    internal static string HintsMarkup(DeclaredToolHints? hints)
    {
        // Only what gives a reason to look twice: a server's "it only reads" must not read as this host's assurance.
        string[] says =
        [
            .. hints is { Destructive: true, ReadOnly: not true } ? ["it deletes or overwrites"] : Array.Empty<string>(),
            .. hints is { OpenWorld: true } ? ["it reaches outside, such as the web"] : Array.Empty<string>(),
        ];
        return says.Length == 0 ? string.Empty : Environment.NewLine + $"[bold]Its server says:[/] [yellow]{string.Join("; ", says)}[/]";
    }

    // Returns whether an argument was too long to show whole.
    private bool DisplayApprovalRequest(ApprovalRequest request)
    {
        Output.WriteLine();

        // Create panel with risk info
        var riskColor = request.RiskAssessment.Level switch
        {
            RiskLevel.Critical => Color.Red,
            RiskLevel.High => Color.Orange1,
            RiskLevel.Medium => Color.Yellow,
            _ => Color.Grey
        };

        // A delegated agent's calls come through this same prompt; say who asked.
        var askedBy = request.DelegatedBy is { } agent
            ? Environment.NewLine + $"[bold]Requested by:[/] delegated agent [cyan]{Literal(agent)}[/]"
            : string.Empty;
        var panel = new Panel(new Markup($"""
            [bold]Tool:[/] [cyan]{Literal(request.ToolName)}[/]
            [bold]Risk Level:[/] [{riskColor.ToMarkup()}]{request.RiskAssessment.Level}[/]
            [bold]Reason:[/] {Literal(request.RiskAssessment.Reason ?? "Unknown")}
            """ + askedBy + HintsMarkup(request.DeclaredHints)))
            .Header($"[{riskColor.ToMarkup()}]APPROVAL REQUIRED[/]")
            .Border(BoxBorder.Double)
            .BorderColor(riskColor);

        Output.Write(panel);

        var cut = DisplayArguments(request, whole: false);

        // What the model proposed is its own claim, not something this host checked: its own panel, plainly labelled,
        // apart from the tool, risk and arguments above - and every character of it escaped as plain text.
        if (request.ModelProposal is { } proposal)
        {
            Output.Write(new Panel(new Markup(ProposalMarkup(proposal, _showProposalRecommendation)))
                .Header("[grey]MODEL'S PROPOSAL - written by the model, not checked[/]")
                .Border(BoxBorder.Rounded)
                .BorderColor(Color.Grey));
        }

        Output.WriteLine();
        return cut;
    }

    private bool DisplayArguments(ApprovalRequest request, bool whole)
    {
        var (sections, cut) = ApprovalArguments.Describe(request.ToolName, request.Arguments, _workingDirectory(), whole);
        foreach (var section in sections)
        {
            Output.MarkupLine($"[bold]{Literal(section.Title)}[/]");
            foreach (var line in section.Lines)
            {
                var (mark, color) = line.Kind switch
                {
                    ApprovalArguments.LineKind.Removed => ("  - ", "red"),
                    ApprovalArguments.LineKind.Added => ("  + ", "green"),
                    ApprovalArguments.LineKind.Note => ("  ", "yellow"),
                    _ => ("    ", "default"),
                };

                // Two columns: a long line that wraps stays right of its mark, so it cannot pass for a heading or a line of its own.
                Output.Write(new Grid()
                    .AddColumn(new GridColumn().NoWrap().Width(mark.Length).Padding(0, 0))
                    .AddColumn(new GridColumn().Padding(0, 0))
                    .AddRow($"[{color}]{mark}[/]", $"[{color}]{Literal(line.Text)}[/]"));
            }
        }

        return cut;
    }

    /// <summary>
    /// Text as markup that renders as that text: brackets are escaped, what a terminal acts on or hides is written out, and
    /// <c>:name:</c> stays as it is - Spectre draws an emoji for it even in escaped text, so <c>git push origin :x:</c>
    /// would show something other than what runs.
    /// </summary>
    internal static string Literal(string text)
    {
        var escaped = Markup.Escape(ApprovalArguments.Visible(text));

        // Emoji are looked up within one run of text; a tag around the colon ends the run and changes nothing else.
        return Emoji.Replace(escaped) == escaped ? escaped : escaped.Replace(":", "[default]:[/]", StringComparison.Ordinal);
    }

    /// <summary>
    /// The model's proposal as Spectre markup: the model's text is escaped, never read as markup. The option the model
    /// recommends is named only when <paramref name="showRecommendation"/> is set - by default the options and their
    /// reasons are listed in the order the model gave them and the person decides before reading which one it prefers.
    /// </summary>
    internal static string ProposalMarkup(ModelAuthoredProposal proposal, bool showRecommendation = false)
    {
        var lines = new List<string>();
        if (showRecommendation
            && proposal.RecommendedOptionId is { } recommended
            && proposal.Options.FirstOrDefault(o => o.Id == recommended) is { } chosen)
        {
            lines.Add($"[bold]Recommends:[/] {Literal(chosen.Label)} [grey]({Literal(chosen.Id)})[/]");
        }

        foreach (var option in proposal.Options)
        {
            lines.Add(option.Rationale.Length == 0
                ? $"[grey]{Literal(option.Id)}[/] {Literal(option.Label)}"
                : $"[grey]{Literal(option.Id)}[/] {Literal(option.Label)} - {Literal(option.Rationale)}");
        }

        if (proposal.CriterionQuestion is { } question)
        {
            lines.Add($"[bold]Asks:[/] {Literal(question)}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private ApprovalResult PromptForApproval(ApprovalRequest request, bool cut)
    {
        var prompt = request.RiskAssessment.ApprovalPrompt ?? "Allow this operation?";

        const string once = "Yes, approve this time";
        const string reject = "No, reject";
        const string rejectAndStop = "No, reject and stop";
        const string showAll = "Show the whole text first";

        // A choice is rendered as markup, and a folder name may hold brackets.
        var always = request.AlwaysCovers is { } covers ? Literal($"Yes, always approve {covers.Description}") : null;
        string[] choices = always is null ? [once, reject, rejectAndStop] : [once, always, reject, rejectAndStop];

        var choice = _choose($"[yellow]{Literal(prompt)}[/]", cut ? [showAll, .. choices] : choices);
        if (cut && choice == showAll)
        {
            DisplayArguments(request, whole: true);
            choice = _choose($"[yellow]{Literal(prompt)}[/]", choices);
        }

        if (always is not null && choice == always)
        {
            return ApprovalResult.Approve(alwaysApprove: true);
        }

        return choice switch
        {
            once => ApprovalResult.Approve(),
            reject => ApprovalResult.Reject("User rejected"),
            rejectAndStop => ApprovalResult.Reject("User rejected and stopped"),
            _ => ApprovalResult.Reject()
        };
    }

    private static string Prompt(string title, IReadOnlyList<string> choices) =>
        AnsiConsole.Prompt(new SelectionPrompt<string>().Title(title).PageSize(5).AddChoices(choices));
}
