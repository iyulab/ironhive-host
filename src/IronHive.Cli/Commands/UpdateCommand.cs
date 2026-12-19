using System.ComponentModel;
using IronHive.Host.Config;
using IronHive.Host.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Command to check for and install updates.
/// </summary>
public class UpdateCommand : AsyncCommand<UpdateCommand.Settings>
{
    private readonly IUpdateService _updateService;

    public UpdateCommand(IUpdateService updateService)
    {
        _updateService = updateService;
    }

    public class Settings : CommandSettings
    {
        [CommandOption("--check")]
        [Description("Check for updates without installing")]
        public bool CheckOnly { get; init; }

        [CommandOption("--force")]
        [Description("Force update even if already up to date")]
        public bool Force { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var installType = _updateService.IsDotnetToolInstallation ? "dotnet tool" : "standalone";
        AnsiConsole.MarkupLine($"[grey]Current version: [cyan]v{_updateService.CurrentVersion}[/] ({installType})[/]");
        AnsiConsole.WriteLine();

        // Check for updates
        UpdateInfo updateInfo;
        try
        {
            updateInfo = await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("blue"))
                .StartAsync("Checking for updates...", _ => _updateService.CheckForUpdateAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine($"[red]Failed to check for updates: {Markup.Escape(ex.Message)}[/]");
            AnsiConsole.MarkupLine("[grey]Please check your network connection and try again.[/]");
            return 1;
        }

        if (!updateInfo.IsUpdateAvailable && !settings.Force)
        {
            AnsiConsole.MarkupLine("[green]You are already running the latest version.[/]");
            return 0;
        }

        // Display update info
        DisplayUpdateInfo(updateInfo);

        if (settings.CheckOnly)
        {
            return updateInfo.IsUpdateAvailable ? 2 : 0; // Exit code 2 = update available
        }

        // Confirm update
        if (!settings.Force && !AnsiConsole.Confirm("Do you want to install this update?"))
        {
            AnsiConsole.MarkupLine("[grey]Update cancelled.[/]");
            return 0;
        }

        // Perform update
        UpdateResult result;
        try
        {
            result = await PerformUpdateAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine($"[red]Update failed: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        if (result.AlreadyUpToDate)
        {
            AnsiConsole.MarkupLine($"[green]v{result.UpdatedVersion} is already the latest version.[/]");
            return 0;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[green]Successfully updated to v{result.UpdatedVersion}![/]");

        if (result.RestartRequired)
        {
            AnsiConsole.MarkupLine("[yellow]Please restart ironhive to use the new version.[/]");
        }

        return 0;
    }

    private static void DisplayUpdateInfo(UpdateInfo info)
    {
        var panel = new Panel(new Rows(
            new Markup($"[grey]Current version:[/] [cyan]v{info.CurrentVersion}[/]"),
            new Markup($"[grey]Latest version:[/]  [green]v{info.LatestVersion}[/]" +
                (info.IsPrerelease ? " [yellow](prerelease)[/]" : ""))
        ))
        {
            Header = new PanelHeader("[yellow]Update Available[/]"),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse("yellow")
        };

        AnsiConsole.Write(panel);
        AnsiConsole.WriteLine();

        if (!string.IsNullOrWhiteSpace(info.ReleaseNotes))
        {
            AnsiConsole.MarkupLine("[grey]Release notes:[/]");
            // Truncate long release notes
            var notes = info.ReleaseNotes.Length > 500
                ? info.ReleaseNotes[..497] + "..."
                : info.ReleaseNotes;
            AnsiConsole.WriteLine(notes);
            AnsiConsole.WriteLine();
        }

        if (!string.IsNullOrWhiteSpace(info.ReleaseUrl))
        {
            AnsiConsole.MarkupLine($"[grey]More info:[/] [link={info.ReleaseUrl}]{info.ReleaseUrl}[/]");
            AnsiConsole.WriteLine();
        }
    }

    private async Task<UpdateResult> PerformUpdateAsync(CancellationToken cancellationToken)
    {
        UpdateResult? result = null;

        await AnsiConsole.Progress()
            .AutoClear(false)
            .HideCompleted(false)
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new SpinnerColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask("Updating...", maxValue: 100);

                var progress = new Progress<UpdateProgress>(p =>
                {
                    task.Description = p.Operation;
                    if (p.PercentComplete.HasValue)
                    {
                        task.Value = p.PercentComplete.Value;
                    }
                });

                result = await _updateService.UpdateAsync(progress, cancellationToken);
                task.Value = 100;
            });

        return result!;
    }
}

/// <summary>
/// Helper class for background update checking.
/// </summary>
public static class UpdateChecker
{
    private static UpdateInfo? _cachedUpdateInfo;
    private static Task<UpdateInfo?>? _checkTask;
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>
    /// Starts a background check for updates, unless <c>update.check</c> is off - then no release source is contacted at all.
    /// </summary>
    /// <returns><c>true</c> when a check was started.</returns>
    public static bool StartBackgroundCheck(IUpdateService updateService, UpdateHostConfig settings)
    {
        ArgumentNullException.ThrowIfNull(updateService);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.Check)
        {
            return false;
        }

        _checkTask = Task.Run(async () =>
        {
            try
            {
                _cachedUpdateInfo = await updateService.CheckForUpdateAsync();
                return _cachedUpdateInfo;
            }
            catch
            {
                return null;
            }
        });
        return true;
    }

    /// <summary>
    /// Gets the cached update info if available.
    /// </summary>
    public static UpdateInfo? GetCachedUpdateInfo() => _cachedUpdateInfo;

    /// <summary>
    /// Waits for the background check to complete and returns the result.
    /// </summary>
    public static async Task<UpdateInfo?> WaitForCheckAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (_checkTask is null)
        {
            return null;
        }

        try
        {
            if (timeout.HasValue)
            {
                var completed = await Task.WhenAny(_checkTask, Task.Delay(timeout.Value, cancellationToken: cancellationToken));
                if (completed == _checkTask)
                {
                    return await _checkTask;
                }
                return null;
            }

            return await _checkTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Displays update notification if an update is available.
    /// </summary>
    /// <param name="console">Where the notice goes - stderr when the run writes machine output to stdout.</param>
    public static void DisplayUpdateNotificationIfAvailable(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        var info = _cachedUpdateInfo;
        if (info?.IsUpdateAvailable == true)
        {
            console.WriteLine();
            console.Write(new Rule("[yellow]Update Available[/]").RuleStyle("grey"));
            console.MarkupLine($"[grey]A new version ([green]v{info.LatestVersion}[/]) is available. Run [cyan]ironhive update[/] to update.[/]");
            console.WriteLine();
        }
    }
}
