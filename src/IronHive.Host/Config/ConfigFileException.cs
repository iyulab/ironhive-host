namespace IronHive.Host.Config;

/// <summary>
/// A <c>config.yaml</c> that exists and cannot be used: it cannot be opened, it is not YAML, or a value does not fit its
/// setting. The load stops instead of leaving the file out — the file may hold the rules that limit the agent, and
/// without it the built-in ones would apply.
/// </summary>
public sealed class ConfigFileException : Exception
{
    /// <summary>Creates the exception for <paramref name="filePath"/>.</summary>
    /// <param name="filePath">The file that could not be used.</param>
    /// <param name="reason">What is wrong with it.</param>
    /// <param name="innerException">The reader's or parser's own exception, when there is one.</param>
    public ConfigFileException(string filePath, string reason, Exception? innerException = null)
        : base($"Config file '{filePath}' cannot be used: {reason}", innerException)
    {
        FilePath = filePath;
    }

    /// <summary>The file that could not be used.</summary>
    public string FilePath { get; }
}
