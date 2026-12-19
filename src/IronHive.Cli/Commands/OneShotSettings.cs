using System.ComponentModel;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// The options every command that runs the agent takes - <c>ironhive</c> itself and <c>ironhive run</c>. Declared once so the
/// two cannot drift, and so a command accepts them because it declares them: the parser refuses an option no command declares.
/// </summary>
public abstract class OneShotSettings : CommandSettings
{
    [CommandOption("-p|--prompt <PROMPT>")]
    [Description("Run this prompt once and exit")]
    public string? Prompt { get; init; }

    [CommandOption("-m|--model <MODEL>")]
    [Description("Model to use (e.g., gpt-4o-mini, llama3.2)")]
    public string? Model { get; init; }

    [CommandOption("--provider <PROVIDER>")]
    [Description("Provider (gpustack, openaiCompatible, openai, anthropic, google, xai, ollama, lmstudio, lmsupply)")]
    public string? Provider { get; init; }

    [CommandOption("--show-tokens")]
    [Description("Show token usage statistics")]
    public bool ShowTokens { get; init; }

    [CommandOption("--show-thinking")]
    [Description("Show thinking/reasoning content from the model")]
    public bool ShowThinking { get; init; }

    // Read before the container is built (Program.cs), because the configuration is assembled then; declared here so the
    // parser accepts it and `--help` lists it. IRONHIVE_NO_WORKSPACE_CONFIG=1 does the same for every command.
    [CommandOption("--no-workspace-config")]
    [Description("Do not read the working folder as configuration: .env, .ironhive/config.yaml, permissions and plugin files, and a plugins.* file at its root are skipped; relative skills.roots and delegation.agentsDirectory are refused (env: IRONHIVE_NO_WORKSPACE_CONFIG=1)")]
    public bool NoWorkspaceConfig { get; init; }

    // Read before the container is built, like the switch above. The host's own plugin source: the one way to give the engine MCP
    // plugins when the working folder is not read as configuration. Read with or without the switch.
    [CommandOption("--plugins-file <PATH>")]
    [Description("MCP plugins file the host supplies (absolute path; .json, .yaml or .yml). It is then the only plugin source: the working folder's plugin files are not read, with or without --no-workspace-config (env: IRONHIVE_PLUGINS_FILE)")]
    public string? PluginsFile { get; init; }

    // Read before the container is built, like the two above. The host's own permission rules: with the switch on, the only
    // other place rules can come from is the global config.yaml.
    [CommandOption("--permissions-file <PATH>")]
    [Description("Permission file the host supplies (absolute path; .json, .yaml or .yml, the format of .ironhive/permissions.*). It is then the only source of permission rules: the working folder's permission file and the permissions section of config.yaml are not used, with or without --no-workspace-config (env: IRONHIVE_PERMISSIONS_FILE)")]
    public string? PermissionsFile { get; init; }
}
