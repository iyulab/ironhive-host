using System.Reflection;
using YamlDotNet.Serialization;

namespace IronHive.Host.Config;

/// <summary>
/// Which settings of a folder's <c>config.yaml</c> and <c>.env</c> are a <see cref="ProjectSetting"/> - used only when approved.
/// </summary>
internal static class ProjectSettingNames
{
    // The keys of a section that name an address or a key's source. Before ConfigPaths, which reads it while the type initializes.
    private static readonly string[] SectionKeys = ["endpoint", "apiKeySource"];

    /// <summary>The <c>config.yaml</c> paths: every section's <c>endpoint</c> and <c>apiKeySource</c>, the declared providers, and what the
    /// shell's commands see of the environment. The sections are read off the types, so a new provider block is covered.</summary>
    public static IReadOnlyList<string[]> ConfigPaths { get; } =
    [
        .. ProviderSections().SelectMany(section => section.Keys.Select(key => new[] { section.Name, key })),
        ["providers"],
        ["shell", "environment", "passthrough"],
        ["shell", "environment", "remove"],
    ];

    /// <summary>The sections that name one provider each.</summary>
    public static IReadOnlyList<string> Sections { get; } = [.. ProviderSections().Select(section => section.Name)];

    /// <summary>The key a section keeps beside its address: it was written for that address and goes with it.</summary>
    public const string ApiKey = "apiKey";

    private static IEnumerable<(string Name, IReadOnlyList<string> Keys)> ProviderSections() =>
        from property in typeof(IronHiveConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        where property.PropertyType.IsClass
        let keys = property.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(YamlName).Intersect(SectionKeys).ToList()
        where keys.Count > 0
        select (YamlName(property), (IReadOnlyList<string>)keys);

    private static string YamlName(PropertyInfo property) =>
        property.GetCustomAttribute<YamlMemberAttribute>()?.Alias ?? char.ToLowerInvariant(property.Name[0]) + property.Name[1..];

    // The variables of the model vendors, of this host's providers and of the model downloads. Within these, only the endings
    // below say nothing about where a request goes; a name the vendor's library learns later is asked about, not let through.
    private static readonly string[] VendorPrefixes =
    [
        "OPENAI_", "ANTHROPIC_", "GOOGLE_", "GOOGLEAI_", "GEMINI_", "XAI_", "GPUSTACK_", "OLLAMA_", "LMSTUDIO_",
        "LMSUPPLY_", "LLAMA_", "HF_", "HUGGINGFACE_",
    ];

    private static readonly string[] PlainEndings = ["_API_KEY", "_MODEL", "_ENABLED", "HF_TOKEN"];

    // Read by the runtimes, the version control and the shells of the programs the host starts. Not a complete list of what
    // some program somewhere loads code or an address from - the README says so.
    private static readonly string[] ProgramPrefixes =
        [
        "GIT_", "LD_", "DYLD_", "CORECLR_", "COR_", "OTEL_", "DOTNET_ROOT", "BASH_FUNC_",

        // Where the per-user data, caches and settings are: the local inference runtime is started from there.
        "XDG_",

        // The native libraries of local inference.
        "GGML_", "CUDA_PATH", "CUDATOOLKIT_", "CUDNN_",

        // Where package runners (npx, uvx, dotnet) fetch the programs they start.
        "NPM_CONFIG_", "UV_", "PIP_", "NUGET_",
    ];

    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Where requests go, and what they trust.
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "GATEWAY_INTERFACE",
        "SSL_CERT_FILE", "SSL_CERT_DIR", "SSLKEYLOGFILE", "CURL_CA_BUNDLE", "REQUESTS_CA_BUNDLE",
        "NODE_EXTRA_CA_CERTS", "NODE_TLS_REJECT_UNAUTHORIZED",

        // What a started program loads.
        "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE", "DOTNET_CLI_HOME", "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES",
        "NODE_OPTIONS", "NODE_PATH", "PYTHONSTARTUP", "PYTHONPATH", "PYTHONHOME", "PERL5OPT", "PERL5LIB", "RUBYOPT", "RUBYLIB",
        "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "MAVEN_OPTS", "GRADLE_OPTS",

        // Where a program is found and what a shell runs first.
        "PATH", "PATHEXT", "PSMODULEPATH", "COMSPEC", "SHELL", "BASH_ENV", "ENV", "ZDOTDIR", "PROMPT_COMMAND", "PS4", "IFS",
        "SSH_ASKPASS", "SSH_ASKPASS_REQUIRE", "SUDO_ASKPASS",
        "EDITOR", "VISUAL", "PAGER", "LESSOPEN", "LESSCLOSE", "BROWSER",

        // Where programs read the user's own settings.
        "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "CURL_HOME",

        // Where programs put files they read again, some of them to run.
        "TMP", "TEMP", "TMPDIR",
    };

    /// <summary>Whether a <c>.env</c> variable of this name is used only when approved. The case of the name does not matter.</summary>
    public static bool IsProjectSetting(string variable)
    {
        bool StartsWith(string prefix) => variable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        return Names.Contains(variable)
            || ProgramPrefixes.Any(StartsWith)
            || (VendorPrefixes.Any(StartsWith) && !PlainEndings.Any(ending => variable.EndsWith(ending, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The variable that holds the key sent to the address <paramref name="variable"/> names
    /// (<c>OPENAI_ENDPOINT</c>: <c>OPENAI_API_KEY</c>), or <c>null</c> when it names no such address.</summary>
    public static string? KeyBeside(string variable)
    {
        foreach (var ending in (string[])["_ENDPOINT", "_BASE_URL"])
        {
            if (variable.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            {
                return variable[..^ending.Length] + "_API_KEY";
            }
        }

        return null;
    }

    /// <summary>The variable that holds the key of a <c>config.yaml</c> section (<c>openaiCompatible</c>: <c>OPENAI_COMPATIBLE_API_KEY</c>).</summary>
    public static string KeyVariable(string section) =>
        (string.Equals(section, "openaiCompatible", StringComparison.Ordinal) ? "OPENAI_COMPATIBLE" : section.ToUpperInvariant()) + "_API_KEY";
}
