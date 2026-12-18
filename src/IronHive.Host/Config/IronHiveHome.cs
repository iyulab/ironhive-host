namespace IronHive.Host.Config;

/// <summary>
/// The folder the host keeps its own state in: the global <c>config.yaml</c>, sessions and execution logs.
/// </summary>
/// <remarks>
/// It is <c>~/.ironhive</c> unless the process environment names another folder in <see cref="EnvironmentVariable"/>. A host
/// that runs the engine for someone else (a runner, CI) names its own folder there instead of changing the home directory of
/// everything the run starts. The variable names the folder itself, not its parent, and must be an absolute path. It is read
/// from the process environment only: no file in the working folder can set it.
/// </remarks>
public static class IronHiveHome
{
    /// <summary>The environment variable that names the folder used in place of <c>~/.ironhive</c>.</summary>
    public const string EnvironmentVariable = "IRONHIVE_HOME";

    /// <summary>
    /// The state folder of this process: the value of <see cref="EnvironmentVariable"/> when it is set, otherwise
    /// <c>~/.ironhive</c>. An unset or blank variable names nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The variable holds a relative path.</exception>
    public static string Resolve()
    {
        var named = Environment.GetEnvironmentVariable(EnvironmentVariable)?.Trim();
        if (string.IsNullOrEmpty(named))
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ironhive");
        }

        if (!Path.IsPathFullyQualified(named))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariable} is '{named}': it must be an absolute path (the folder used in place of ~/.ironhive).");
        }

        return named;
    }
}
