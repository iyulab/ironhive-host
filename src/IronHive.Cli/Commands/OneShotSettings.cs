using System.ComponentModel;
using IronHive.Host.Config;
using Spectre.Console;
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

    [CommandOption("--prompt-file <PATH>")]
    [Description("Read the prompt from this UTF-8 file, or from standard input with '-'. Redirected standard input is read without it when no prompt is given")]
    public string? PromptFile { get; init; }

    [CommandOption("--instructions <TEXT>")]
    [Description("System instructions for this run, beside the agent's own and apart from the prompt; the session does not keep them")]
    public string? Instructions { get; init; }

    [CommandOption("--instructions-file <PATH>")]
    [Description("Read --instructions from this UTF-8 file")]
    public string? InstructionsFile { get; init; }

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

    [CommandOption("-c|--continue")]
    [Description("Continue the most recent session")]
    public bool Continue { get; init; }

    [CommandOption("-r|--resume <SESSION_ID>")]
    [Description("Resume a specific session by ID")]
    public string? ResumeSessionId { get; init; }

    [CommandOption("--session-id <SESSION_ID>")]
    [Description("Continue the session with this ID, or start it under this ID when there is none (letters, digits, '-', '_')")]
    public string? SessionId { get; init; }

    [CommandOption("--fork")]
    [Description("Fork the resumed session (create a new branch from the session)")]
    public bool Fork { get; init; }

    [CommandOption("-o|--output <FORMAT>")]
    [Description("Output format: text (default), json, jsonl (streaming JSON lines)")]
    public string? OutputFormat { get; init; }

    [CommandOption("--max-iterations <N>")]
    [Description("Model-call rounds allowed in this turn (overrides chatBehavior.maximumIterationsPerRequest)")]
    public int? MaxIterations { get; init; }

    [CommandOption("--max-output-tokens <N>")]
    [Description("Output tokens per model call (overrides chatBehavior.maxOutputTokens)")]
    public int? MaxOutputTokens { get; init; }

    [CommandOption("--max-context-tokens <N>")]
    [Description("The model's context window: long runs are kept within it (overrides compaction.maxContextTokens)")]
    public int? MaxContextTokens { get; init; }

    [CommandOption("--reasoning-effort <LEVEL>")]
    [Description("How much the model reasons per call: none, low, medium, high, extra_high (overrides chatBehavior.reasoningEffort)")]
    public string? ReasoningEffort { get; init; }

    [CommandOption("--tool-timeout <SECONDS>")]
    [Description("Longest one tool call may run before it is stopped (overrides chatBehavior.toolCallTimeoutSeconds)")]
    public int? ToolTimeoutSeconds { get; init; }

    [CommandOption("--busy-wait <SECONDS>")]
    [Description("How long one model call waits in all for a provider that answers that it is busy (overrides chatBehavior.busyWaitSeconds)")]
    public int? BusyWaitSeconds { get; init; }

    [CommandOption("--timeout <SECONDS>")]
    [Description("Stop the run after this many seconds (stop_reason \"timeout\", exit code 2)")]
    public int? TimeoutSeconds { get; init; }

    [CommandOption("--no-stream")]
    [Description("Disable streaming output (wait for complete response)")]
    public bool NoStream { get; init; }

    [CommandOption("--plan")]
    [Description("Enter planning mode (read-only exploration)")]
    public bool PlanMode { get; init; }

    [CommandOption("--dry-run")]
    [Description("Show what would be done without executing")]
    public bool DryRun { get; init; }

    [CommandOption("--auto-commit")]
    [Description("Automatically commit changes after successful execution")]
    public bool AutoCommit { get; init; }

    [CommandOption("--commit-message <MESSAGE>")]
    [Description("Custom commit message (default: auto-generated from prompt)")]
    public string? CommitMessage { get; init; }

    /// <summary>The prompt written on the command line.</summary>
    internal virtual string? GivenPrompt => Prompt;

    /// <summary>The format <c>--output</c> names; text when it is not given.</summary>
    internal OneShotFormat RequestedFormat => OneShotWire.Parse(OutputFormat) ?? OneShotFormat.Text;

    /// <summary>
    /// Whether the command line asks for one run and an exit: it gives a prompt (on the command line, in a file or on
    /// redirected standard input), or an option that only such a run has - which then fails for its missing prompt instead of
    /// opening the interactive mode a script cannot answer.
    /// </summary>
    internal bool IsOneShot(PromptInput input) => input.IsRedirected || GivenPrompt is not null || PromptFile is not null || RequestedFormat != OneShotFormat.Text || TimeoutSeconds is not null || AutoCommit
        || Instructions is not null || InstructionsFile is not null;

    public override ValidationResult Validate()
    {
        if (BusyWaitSeconds is < 0)
        {
            return ValidationResult.Error("--busy-wait must be zero or a positive number of seconds.");
        }

        if (MaxIterations is <= 0)
        {
            return ValidationResult.Error("--max-iterations must be a positive number.");
        }

        if (MaxOutputTokens is <= 0)
        {
            return ValidationResult.Error("--max-output-tokens must be a positive number.");
        }

        if (MaxContextTokens is <= 0)
        {
            return ValidationResult.Error("--max-context-tokens must be a positive number.");
        }

        if (ReasoningEffort is not null && !ReasoningEffortName.TryParse(ReasoningEffort, out _))
        {
            return ValidationResult.Error(
                $"--reasoning-effort must be one of {string.Join(", ", ReasoningEffortName.Values)}.");
        }

        if (TimeoutSeconds is <= 0)
        {
            return ValidationResult.Error("--timeout must be a positive number of seconds.");
        }

        if (ToolTimeoutSeconds is <= 0)
        {
            return ValidationResult.Error("--tool-timeout must be a positive number of seconds.");
        }

        if (PromptFile is not null && GivenPrompt is not null)
        {
            return ValidationResult.Error("A prompt and --prompt-file are both given; use one.");
        }

        if (Instructions is not null && InstructionsFile is not null)
        {
            return ValidationResult.Error("--instructions and --instructions-file are both given; use one.");
        }

        if (Instructions is not null && string.IsNullOrWhiteSpace(Instructions))
        {
            return ValidationResult.Error("--instructions is empty.");
        }

        if (OutputFormat is not null && OneShotWire.Parse(OutputFormat) is null)
        {
            return ValidationResult.Error($"--output must be text, json or jsonl, not '{OutputFormat}'.");
        }

        if (SessionId is not null && (Continue || ResumeSessionId is not null || Fork))
        {
            return ValidationResult.Error("--session-id names the session by itself; drop --continue, --resume and --fork.");
        }

        if (Continue && ResumeSessionId is not null)
        {
            return ValidationResult.Error("--continue and --resume both name a session; use one.");
        }

        if (Fork && !Continue && ResumeSessionId is null)
        {
            return ValidationResult.Error("--fork needs the session to fork: add --continue or --resume <SESSION_ID>.");
        }

        return ValidationResult.Success();
    }
}
