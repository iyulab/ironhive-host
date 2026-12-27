using System.ComponentModel;
using IronHive.Agent.Mcp;
using IronHive.Agent.Providers;
using IronHive.Agent.Tools;
using IronHive.Cli.Infrastructure;
using IronHive.Cli.Plugins;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using IronHive.Host.Providers;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Doctor command - diagnoses configuration and connectivity issues.
/// </summary>
public class DoctorCommand : AsyncCommand<DoctorCommand.Settings>
{
    private readonly IronHiveConfig _config;
    private readonly ConfigurationManager _configManager;
    private readonly IChatClientFactory _clientFactory;
    private readonly WorkspaceConfigPolicy _workspace;
    private readonly ProviderStartup? _startup;
    private readonly LMSupplyChatClientProvider? _local;

    public DoctorCommand(IronHiveConfig config, ConfigurationManager configManager, IChatClientFactory clientFactory,
        WorkspaceConfigPolicy? workspace = null, ProviderStartup? startup = null, LMSupplyChatClientProvider? local = null)
    {
        _local = local;
        _startup = startup;
        _config = config;
        _configManager = configManager;
        _clientFactory = clientFactory;
        _workspace = workspace ?? WorkspaceConfigPolicy.ReadWorkingFolder;
    }

    public class Settings : CommandSettings
    {
        [CommandOption("--fix")]
        [Description("Attempt to fix common issues automatically")]
        public bool Fix { get; init; }

        [CommandOption("--verbose")]
        [Description("Show detailed diagnostic information")]
        public bool Verbose { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var hasErrors = false;
        var hasWarnings = false;
        var recommendations = new List<string>();

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]IronHive CLI Diagnostics[/]");
        AnsiConsole.WriteLine();

        // 1. Check settings file
        AnsiConsole.MarkupLine("[bold]Configuration[/]");
        hasErrors |= !CheckSettingsFile(recommendations, settings.Verbose);

        // 2. Check providers
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Providers[/]");
        var (providerErrors, providerWarnings) = CheckProviders(recommendations, settings.Verbose);
        hasErrors |= providerErrors;
        hasWarnings |= providerWarnings;

        // 3. Check connectivity
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Connectivity[/]");
        var (connectivityErrors, connectivityWarnings) = await CheckConnectivityAsync(recommendations, settings.Verbose, cancellationToken);
        hasErrors |= connectivityErrors;
        hasWarnings |= connectivityWarnings;

        // 4. Check skills (only when `skills.roots` names a directory - nothing to say otherwise)
        if (_config.Skills.Roots.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Skills[/]");
            hasWarnings |= !CheckSkills(recommendations);
        }

        // 5. Check the installed plugins (only when there are any)
        if (_workspace.Installed is { } plugins && (plugins.Bundles.Count > 0 || plugins.Problems.Count > 0))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Plugins[/]");
            hasWarnings |= !CheckPlugins(plugins);
        }

        // 6. Check environment
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Environment[/]");
        hasWarnings |= !CheckEnvironment(recommendations, settings.Verbose);

        // Summary
        AnsiConsole.WriteLine();
        PrintSummary(hasErrors, hasWarnings, recommendations);

        return hasErrors ? 1 : 0;
    }

    private static bool CheckPlugins(PluginSet plugins)
    {
        var good = true;
        foreach (var bundle in plugins.Bundles)
        {
            var refused = bundle.Servers.Issues.Where(issue => issue.Kind == McpConfigIssueKind.Refused).ToList();
            good &= refused.Count == 0;
            PrintCheck(refused.Count == 0, ApprovalArguments.Visible($"{bundle.Manifest.Name} {bundle.Manifest.Version}"), isWarning: refused.Count > 0);
            foreach (var issue in refused)
            {
                AnsiConsole.MarkupLine($"    [yellow]{Markup.Escape(ApprovalArguments.Visible($"{issue.Entry} is not connected: {issue.Message}"))}[/]");
            }
        }

        foreach (var problem in plugins.Problems)
        {
            good = false;
            PrintCheck(false, ApprovalArguments.Visible(problem), isWarning: true);
        }

        return good;
    }

    private bool CheckSettingsFile(List<string> recommendations, bool verbose)
    {
        var configPath = _configManager.GlobalConfigPath;
        var exists = File.Exists(configPath);

        if (exists)
        {
            PrintCheck(true, "Config file exists");
            if (verbose)
            {
                AnsiConsole.MarkupLine($"    [grey]{Markup.Escape(configPath)}[/]");
            }
        }
        else
        {
            PrintCheck(false, "Config file not found", isWarning: true);
            recommendations.Add("Create settings with: ironhive set <key> <value>");
        }

        return true; // Not a fatal error
    }

    private (bool hasErrors, bool hasWarnings) CheckProviders(List<string> recommendations, bool verbose)
    {
        var hasErrors = false;
        var hasWarnings = false;
        var configuredCount = 0;

        // Check each provider
        var providerProblems = ProviderBlocks.Problems(_config);
        foreach (var problem in providerProblems)
        {
            hasErrors = true;
            PrintCheck(false, $"config: {problem}");
        }

        // A complete block that could not be built (its key source gave nothing, a setting the library refuses).
        foreach (var (name, reason) in _startup?.Failures ?? new Dictionary<string, string>())
        {
            if (providerProblems.Count > 0)
            {
                break; // the configuration's own problems are listed above, one by one
            }

            hasErrors = true;
            PrintCheck(false, $"{name}: {reason}");
            recommendations.Add($"Fix the {name} settings or what its key source reads");
        }

        var providers = ProviderBlocks.All
            .Select(p => (name: p.Name, configured: p.IsConfigured(_config), model: p.Model(_config)))
            .Concat(providerProblems.Count > 0 ? [] : ProviderBlocks.Declared(_config).Select(p => (name: p.Name, configured: true, model: p.Model(_config))))
            .Append(("lmsupply", _config.LMSupply.Enabled, _config.LMSupply.GeneratorModel))
            .ToArray();

        foreach (var (name, configured, model) in providers)
        {
            if (configured)
            {
                configuredCount++;
                if (_startup?.Failures.ContainsKey(name) == true)
                {
                    continue; // listed above with what failed; a check mark here would contradict it
                }

                if (_startup?.Unusable.Contains(name) == true)
                {
                    PrintCheck(false, $"{name} - refused until the problems above are fixed", isWarning: true);
                    continue;
                }

                var modelInfo = !string.IsNullOrEmpty(model) ? $" ({model})" : "";
                PrintCheck(true, $"{name}{modelInfo}");
            }
            else if (verbose)
            {
                PrintCheck(false, $"{name} - not configured", isWarning: true);
            }
        }

        // A key without a model is not in use, and nothing else says so: the run goes to the next provider or to local inference.
        foreach (var (_, message) in providerProblems.Count > 0 ? [] : ProviderBlocks.Incomplete(_config))
        {
            hasWarnings = true;
            PrintCheck(false, message, isWarning: true);
        }

        if (providerProblems.Count > 0)
        {
            // What is in use cannot be concluded from a configuration that is refused as it stands.
            recommendations.Add("Fix the configuration problems listed under Providers");
        }
        else if (configuredCount == 0)
        {
            hasErrors = true;
            PrintCheck(false, "No provider configured");
            recommendations.Add("Configure a provider: ironhive set openai.apiKey <your-key>, then ironhive set openai.model <model>");
        }
        else if (configuredCount == 1 && _config.LMSupply.Enabled && !HasAnyRemoteProvider())
        {
            // Local-only is a supported configuration, not a problem to fix: reported as a passing check, with the
            // remote-provider suggestion kept as a recommendation.
            PrintCheck(true, "Using local inference only (lmsupply)");
            recommendations.Add("For better performance, configure a remote provider");
        }

        // Check for model specification
        if (HasAnyRemoteProvider() && !HasModelSpecified())
        {
            hasWarnings = true;
            PrintCheck(false, "Model not specified for configured provider", isWarning: true);
            recommendations.Add("Specify a model: ironhive set <provider>.model <model-name>");
        }

        return (hasErrors, hasWarnings);
    }

    // The same discovery the agent runs at start, so a SKILL.md the agent will silently drop is named here with its reason.
    private bool CheckSkills(List<string> recommendations)
    {
        var result = IronHive.Agent.Skills.SkillDiscovery.Discover(
            _config.Skills.ToSkillsConfig(Directory.GetCurrentDirectory(), allowRelativeRoots: !_workspace.SkipsWorkingFolder));
        foreach (var line in Infrastructure.SkillDiagnosticsReport.DoctorLines(result))
        {
            PrintCheck(line.Ok, line.Text, line.IsWarning);
        }

        // A configured root that does not exist is listed above but is not a finding: the documented example roots name
        // directories many projects do not have.
        var findings = result.Diagnostics.Any(d => d.Code != IronHive.Agent.Skills.SkillDiagnosticCode.RootNotFound);
        if (findings)
        {
            recommendations.Add("Fix or remove the SKILL.md files named under Skills (the agent does not use them)");
        }

        return !findings;
    }

    private bool HasAnyRemoteProvider() => ProviderBlocks.Configured(_config).Any();

    private bool HasModelSpecified() => ProviderBlocks.Configured(_config).All(p => !string.IsNullOrEmpty(p.Model(_config)));

    private async Task<(bool HasErrors, bool HasWarnings)> CheckConnectivityAsync(List<string> recommendations, bool verbose, CancellationToken cancellationToken)
    {
        var hasErrors = false;
        var hasWarnings = false;
        // A provider that cannot be built is reported above; asking it for models would only read as an empty list.
        var availableProviders = _clientFactory.AvailableProviders.Where(name => _startup?.Unusable.Contains(name) != true && (_local is null || name is not ("lmsupply" or "local"))).ToList();
        var checkLocal = _local is { IsAvailable: true } && ProviderBlocks.Problems(_config).Count == 0;

        if (availableProviders.Count == 0 && !checkLocal)
        {
            PrintCheck(false, "No providers available for connectivity test", isWarning: true);
            return (false, false); // Not a fatal error if no providers
        }

        foreach (var providerName in availableProviders.Take(3)) // Test first 3
        {
            try
            {
                var models = await _clientFactory.GetAvailableModelsAsync(providerName, cancellationToken);
                // A provider whose model-list request fails falls back to its static catalog (or just the configured model),
                // so a list made only of Static entries means the endpoint did not answer — not that it is reachable.
                if (models.Count > 0 && models.All(m => m.Source == IronHive.Agent.Providers.ModelSource.Static))
                {
                    PrintCheck(false, $"{providerName} - model list unavailable (endpoint unreachable, or it serves no /models)", isWarning: true);
                    hasWarnings = true;
                    recommendations.Add($"Check {providerName} endpoint and API key");
                }
                else if (models.Count > 0)
                {
                    PrintCheck(true, $"{providerName} - reachable ({models.Count} models)");
                }
                else
                {
                    PrintCheck(true, $"{providerName} - reachable", isWarning: true);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                hasErrors = true;
                PrintCheck(false, $"{providerName} - unreachable");
                if (verbose)
                {
                    AnsiConsole.MarkupLine($"    [grey]{Markup.Escape(ex.Message)}[/]");
                }
                recommendations.Add($"Check {providerName} endpoint and API key");
            }
        }

        if (checkLocal)
        {
            // Loaded only when it is what a run would use: that is the one way to know that it answers, and it takes seconds.
            var result = await LocalInferenceCheck.RunAsync(
                _local!.GetRemainingDownloadAsync, HasAnyRemoteProvider() ? null : ct => _local!.GetChatClientAsync(cancellationToken: ct), cancellationToken);
            hasErrors |= result.Failed;
            hasWarnings |= result.IsWarning;
            PrintCheck(!result.Failed && !result.IsWarning, $"lmsupply - {result.Text}", result.IsWarning);
            if (result.Recommendation is not null)
            {
                recommendations.Add(result.Recommendation);
            }
        }

        return (hasErrors, hasWarnings);
    }

    private bool CheckEnvironment(List<string> recommendations, bool verbose)
    {
        var allOk = true;

        // Check Git
        var gitAvailable = IsCommandAvailable("git", "--version");
        if (gitAvailable)
        {
            PrintCheck(true, "Git available");
        }
        else
        {
            PrintCheck(false, "Git not found", isWarning: true);
            recommendations.Add("Install Git for version control features");
            allOk = false;
        }

        // Check working directory
        var isGitRepo = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), ".git"));
        if (isGitRepo)
        {
            PrintCheck(true, "Current directory is a Git repository");
        }
        else if (verbose)
        {
            PrintCheck(false, "Current directory is not a Git repository", isWarning: true);
        }

        // Check disk space (settings directory)
        try
        {
            var settingsDir = Path.GetDirectoryName(_configManager.GlobalConfigPath)!;
            if (Directory.Exists(settingsDir))
            {
                var drive = new DriveInfo(Path.GetPathRoot(settingsDir) ?? "C:");
                var freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                if (freeGb < 1)
                {
                    PrintCheck(false, $"Low disk space: {freeGb:F1} GB free", isWarning: true);
                    allOk = false;
                }
                else if (verbose)
                {
                    PrintCheck(true, $"Disk space: {freeGb:F1} GB free");
                }
            }
        }
        catch
        {
            // Ignore disk check errors
        }

        return allOk;
    }

    private static bool IsCommandAvailable(string command, string args)
    {
        try
        {
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = ProgramResolver.Resolve(command),
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void PrintCheck(bool success, string message, bool isWarning = false)
    {
        if (success)
        {
            var icon = isWarning ? "[yellow]![/]" : "[green]✓[/]";
            var color = isWarning ? "yellow" : "white";
            AnsiConsole.MarkupLine($"  {icon} [{color}]{Markup.Escape(message)}[/]");
        }
        else
        {
            var icon = isWarning ? "[yellow]![/]" : "[red]✗[/]";
            var color = isWarning ? "yellow" : "red";
            AnsiConsole.MarkupLine($"  {icon} [{color}]{Markup.Escape(message)}[/]");
        }
    }

    private static void PrintSummary(bool hasErrors, bool hasWarnings, List<string> recommendations)
    {
        if (!hasErrors && !hasWarnings)
        {
            AnsiConsole.MarkupLine("[green]All checks passed![/]");
        }
        else if (hasErrors)
        {
            AnsiConsole.MarkupLine("[red]Some checks failed.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[yellow]Some warnings found.[/]");
        }

        if (recommendations.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Recommendations:[/]");
            foreach (var rec in recommendations.Distinct())
            {
                AnsiConsole.MarkupLine($"  [grey]•[/] {Markup.Escape(rec)}");
            }
        }
    }
}
