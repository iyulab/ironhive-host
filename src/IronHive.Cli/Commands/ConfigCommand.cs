using System.ComponentModel;
using IronHive.Host.Config;
using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// Config command - manages configuration.
/// </summary>
public class ConfigCommand : Command<ConfigCommand.Settings>
{
    private readonly IronHiveConfig _config;
    private readonly ConfigurationManager _configManager;

    public ConfigCommand(IronHiveConfig config, ConfigurationManager configManager)
    {
        _config = config;
        _configManager = configManager;
    }

    public class Settings : CommandSettings
    {
        [CommandArgument(0, "[ACTION]")]
        [Description("Action to perform (show, path)")]
        public string? Action { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var action = settings.Action?.ToLowerInvariant() ?? "show";

        return action switch
        {
            "show" => ShowConfig(),
            "path" => ShowConfigPath(),
            _ => ShowHelp(action)
        };
    }

    private int ShowConfig()
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Section")
            .AddColumn("Key")
            .AddColumn("Value");

        // GpuStack configuration
        AddConfigRow(table, "gpuStack", "endpoint", _config.GpuStack.Endpoint);
        AddSecretRow(table, "gpuStack", "apiKey", _config.GpuStack.ApiKey);
        AddKeySourceRow(table, "gpuStack", _config.GpuStack.ApiKey, _config.GpuStack.ApiKeySource);
        AddConfigRow(table, "gpuStack", "model", _config.GpuStack.Model);
        AddStatusRow(table, "gpuStack", "configured", _config.GpuStack.IsConfigured);

        // OpenAI configuration
        AddSecretRow(table, "openai", "apiKey", _config.OpenAI.ApiKey);
        AddKeySourceRow(table, "openai", _config.OpenAI.ApiKey, _config.OpenAI.ApiKeySource);
        AddConfigRow(table, "openai", "model", _config.OpenAI.Model);
        AddConfigRow(table, "openai", "endpoint", _config.OpenAI.Endpoint);
        AddStatusRow(table, "openai", "configured", _config.OpenAI.IsConfigured);

        // Anthropic configuration
        AddSecretRow(table, "anthropic", "apiKey", _config.Anthropic.ApiKey);
        AddKeySourceRow(table, "anthropic", _config.Anthropic.ApiKey, _config.Anthropic.ApiKeySource);
        AddConfigRow(table, "anthropic", "model", _config.Anthropic.Model);
        AddStatusRow(table, "anthropic", "configured", _config.Anthropic.IsConfigured);

        // Google AI configuration
        AddSecretRow(table, "googleai", "apiKey", _config.GoogleAI.ApiKey);
        AddKeySourceRow(table, "googleai", _config.GoogleAI.ApiKey, _config.GoogleAI.ApiKeySource);
        AddConfigRow(table, "googleai", "model", _config.GoogleAI.Model);
        AddStatusRow(table, "googleai", "configured", _config.GoogleAI.IsConfigured);

        // Xai configuration
        AddConfigRow(table, "xai", "endpoint", _config.Xai.Endpoint);
        AddSecretRow(table, "xai", "apiKey", _config.Xai.ApiKey);
        AddKeySourceRow(table, "xai", _config.Xai.ApiKey, _config.Xai.ApiKeySource);
        AddConfigRow(table, "xai", "model", _config.Xai.Model);
        AddStatusRow(table, "xai", "configured", _config.Xai.IsConfigured);

        // Ollama configuration
        AddBoolRow(table, "ollama", "enabled", _config.Ollama.Enabled);
        AddConfigRow(table, "ollama", "endpoint", _config.Ollama.Endpoint);
        AddConfigRow(table, "ollama", "model", _config.Ollama.Model);

        // LMStudio configuration
        AddBoolRow(table, "lmstudio", "enabled", _config.LMStudio.Enabled);
        AddConfigRow(table, "lmstudio", "endpoint", _config.LMStudio.Endpoint);
        AddConfigRow(table, "lmstudio", "model", _config.LMStudio.Model);

        // Generic OpenAI-compatible (Chat Completions) configuration
        AddConfigRow(table, "openaiCompatible", "endpoint", _config.OpenAICompatible.Endpoint);
        AddSecretRow(table, "openaiCompatible", "apiKey", _config.OpenAICompatible.ApiKey);
        AddKeySourceRow(table, "openaiCompatible", _config.OpenAICompatible.ApiKey, _config.OpenAICompatible.ApiKeySource);
        AddConfigRow(table, "openaiCompatible", "model", _config.OpenAICompatible.Model);
        AddStatusRow(table, "openaiCompatible", "configured", _config.OpenAICompatible.IsConfigured);

        // LMSupply configuration
        AddBoolRow(table, "lmsupply", "enabled", _config.LMSupply.Enabled);
        AddConfigRow(table, "lmsupply", "generatorModel", _config.LMSupply.GeneratorModel);
        table.AddRow("lmsupply", "maxContextLength",
            _config.LMSupply.MaxContextLength.HasValue
                ? $"{_config.LMSupply.MaxContextLength.Value:N0}"
                : "[cyan](auto)[/]");

        AnsiConsole.Write(table);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[grey]Config file: {Markup.Escape(_configManager.GlobalConfigPath)}[/]");

        return 0;
    }

    private static void AddConfigRow(Table table, string section, string key, string? value)
    {
        table.AddRow(section, key, value ?? "[grey](not set)[/]");
    }

    private static void AddSecretRow(Table table, string section, string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            table.AddRow(section, key, "[grey](not set)[/]");
        }
        else
        {
            table.AddRow(section, key, "[green](set)[/]");
        }
    }

    // Shown only when set. A source is not a secret, but a text that is not one may be a pasted key: it is not printed.
    private static void AddKeySourceRow(Table table, string section, string? apiKey, string? source)
    {
        if (!string.IsNullOrWhiteSpace(source))
        {
            table.AddRow(section, "apiKeySource", ProviderKeySource.Problems(section, apiKey, source).Any()
                ? "[red](set, but refused - see doctor)[/]"
                : Markup.Escape(source));
        }
    }

    private static void AddStatusRow(Table table, string section, string key, bool value)
    {
        table.AddRow(section, key, value ? "[green]Yes[/]" : "[yellow]No[/]");
    }

    private static void AddBoolRow(Table table, string section, string key, bool value)
    {
        table.AddRow(section, key, value ? "[green]true[/]" : "[grey]false[/]");
    }

    private int ShowConfigPath()
    {
        AnsiConsole.MarkupLine("[bold]Configuration:[/]");
        AnsiConsole.MarkupLine($"  Config file:   [blue]{Markup.Escape(_configManager.GlobalConfigPath)}[/]");
        AnsiConsole.MarkupLine($"  Directory:     [blue]{Markup.Escape(Path.GetDirectoryName(_configManager.GlobalConfigPath)!)}[/]");

        if (File.Exists(_configManager.GlobalConfigPath))
        {
            AnsiConsole.MarkupLine("  Status:        [green]exists[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("  Status:        [yellow]not created[/]");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Use 'ironhive set <key> <value>' to create settings.[/]");
        }

        return 0;
    }

    private static int ShowHelp(string action)
    {
        AnsiConsole.MarkupLine($"[red]Unknown action: {Markup.Escape(action)}[/]");
        AnsiConsole.MarkupLine("[grey]Available actions: show, path[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]To set values, use: ironhive set <key> <value>[/]");
        AnsiConsole.MarkupLine("[grey]To get values, use: ironhive get <key>[/]");
        return 1;
    }
}
