using System.ComponentModel;
using IronHive.Cli.Plugins;
using IronHive.Cli.Services;
using IronHive.Host.Config;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>What the commands of <c>ironhive plugin</c> share: the person at the terminal, and how a failure is said.</summary>
/// <typeparam name="TSettings">The command's arguments.</typeparam>
public abstract class PluginCommand<TSettings> : AsyncCommand<TSettings>
    where TSettings : CommandSettings
{
    /// <inheritdoc />
    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            var atTerminal = !Console.IsInputRedirected && !Console.IsOutputRedirected;
            await RunAsync(new PluginActions(IronHiveHome.Resolve(), Directory.GetCurrentDirectory(), atTerminal ? Ask : null, Console.Out), settings, cancellationToken);
            return 0;
        }
        catch (PluginException ex)
        {
            await Console.Error.WriteLineAsync($"Error: {string.Join(Environment.NewLine, ex.Message.ReplaceLineEndings("\n").Split('\n').Select(ApprovalArguments.Visible))}");
            return 1;
        }
    }

    private protected abstract Task RunAsync(PluginActions plugins, TSettings settings, CancellationToken cancellationToken);

    private static string? Ask(PluginOption option, string? current)
    {
        AnsiConsole.MarkupLine($"[bold]{Shown(option.Title ?? option.Key)}[/]{(option.Required ? "" : " [grey](optional: press Enter to leave it)[/]")}");
        if (option.Description is { } about)
        {
            AnsiConsole.MarkupLine($"[grey]{Shown(about)}[/]");
        }

        if (option.Choices.Count > 0)
        {
            AnsiConsole.MarkupLine($"[grey]One of: {Shown(string.Join(", ", option.Choices))}[/]");
        }

        var now = current is null ? "" : option.Sensitive ? " (keeps the one that is set)" : $" ({Shown(current)})";
        var prompt = new TextPrompt<string>($"{Shown(option.Key)}{now}:") { AllowEmpty = true };
        return AnsiConsole.Prompt(option.Sensitive ? prompt.Secret() : prompt);
    }

    private static string Shown(string text) => Markup.Escape(ApprovalArguments.Visible(text.ReplaceLineEndings(" ")));
}

/// <summary><c>ironhive plugin install</c>.</summary>
public sealed class PluginInstallCommand : PluginCommand<PluginInstallCommand.Settings>
{
    /// <summary>Its arguments.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>Where the plugin is.</summary>
        [CommandArgument(0, "<source>")]
        [Description("owner/repo on GitHub, a git address, a folder (./my-plugin), or name@marketplace")]
        public string Source { get; init; } = string.Empty;

        /// <summary>The version of the repository.</summary>
        [CommandOption("--ref <REF>")]
        [Description("The branch, tag or full commit id to install (default: the repository's default branch)")]
        public string? Ref { get; init; }

        /// <summary>The folder in the source.</summary>
        [CommandOption("--path <FOLDER>")]
        [Description("The plugin's folder inside the source, when it is not the root")]
        public string? Folder { get; init; }

        /// <summary>Values the plugin asks for.</summary>
        [CommandOption("--config <KEY=VALUE>")]
        [Description("A value the plugin asks for; can be given several times. At a terminal the others are asked for")]
        public string[] Values { get; init; } = [];
    }

    private protected override Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken) =>
        plugins.InstallAsync(settings.Source, settings.Ref, settings.Folder, settings.Values, cancellationToken);
}

/// <summary><c>ironhive plugin list</c>.</summary>
public sealed class PluginListCommand : PluginCommand<PluginListCommand.Settings>
{
    /// <summary>It has no arguments.</summary>
    public sealed class Settings : CommandSettings;

    private protected override Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken)
    {
        plugins.List();
        return Task.CompletedTask;
    }
}

/// <summary><c>ironhive plugin update</c>.</summary>
public sealed class PluginUpdateCommand : PluginCommand<PluginUpdateCommand.Settings>
{
    /// <summary>Its arguments.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>The plugin; every one when it is not given.</summary>
        [CommandArgument(0, "[name]")]
        [Description("The plugin to update (default: all)")]
        public string? Name { get; init; }
    }

    private protected override Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken) =>
        plugins.UpdateAsync(settings.Name, cancellationToken);
}

/// <summary><c>ironhive plugin configure</c>.</summary>
public sealed class PluginConfigureCommand : PluginCommand<PluginConfigureCommand.Settings>
{
    /// <summary>Its arguments.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>The plugin.</summary>
        [CommandArgument(0, "<name>")]
        [Description("The plugin")]
        public string Name { get; init; } = string.Empty;

        /// <summary>The values.</summary>
        [CommandArgument(1, "[key=value]")]
        [Description("What to set; an empty value goes back to the plugin's own. Without any, every value is asked for")]
        public string[] Values { get; init; } = [];
    }

    private protected override Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken)
    {
        plugins.Configure(settings.Name, settings.Values);
        return Task.CompletedTask;
    }
}

/// <summary><c>ironhive plugin remove</c>.</summary>
public sealed class PluginRemoveCommand : PluginCommand<PluginRemoveCommand.Settings>
{
    /// <summary>Its arguments.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>The plugin.</summary>
        [CommandArgument(0, "<name>")]
        [Description("The plugin")]
        public string Name { get; init; } = string.Empty;
    }

    private protected override Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken)
    {
        plugins.Remove(settings.Name);
        return Task.CompletedTask;
    }
}

/// <summary><c>ironhive plugin marketplace</c>.</summary>
public sealed class PluginMarketplaceCommand : PluginCommand<PluginMarketplaceCommand.Settings>
{
    /// <summary>Its arguments.</summary>
    public sealed class Settings : CommandSettings
    {
        /// <summary>list, add or remove.</summary>
        [CommandArgument(0, "[action]")]
        [Description("list (default), add <source> or remove <name>")]
        [DefaultValue("list")]
        public string Action { get; init; } = "list";

        /// <summary>The source to add, or the name to remove.</summary>
        [CommandArgument(1, "[source]")]
        [Description("What to add (owner/repo, a git address, a folder), or the name to remove")]
        public string? Target { get; init; }

        /// <summary>The version of the repository.</summary>
        [CommandOption("--ref <REF>")]
        [Description("With add: the branch or tag the marketplace is read from")]
        public string? Ref { get; init; }
    }

    private protected override async Task RunAsync(PluginActions plugins, Settings settings, CancellationToken cancellationToken)
    {
        switch (settings.Action.ToLowerInvariant())
        {
            case "list":
                plugins.ListMarketplaces();
                break;
            case "add" when settings.Target is { } source:
                await plugins.AddMarketplaceAsync(source, settings.Ref, cancellationToken);
                break;
            case "remove" when settings.Target is { } name:
                plugins.RemoveMarketplace(name);
                break;
            default:
                throw new PluginException("use: ironhive plugin marketplace list | add <source> | remove <name>");
        }
    }
}
