namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Makes this process, and every program it starts, look a program named without a folder up on PATH only.
/// </summary>
/// <remarks>
/// On Windows <c>CreateProcess</c> and <c>cmd.exe</c> search the current folder first for such a name, and for
/// <c>ironhive run</c> the current folder is the working folder: a file named <c>git.exe</c> or <c>cmd.exe</c> there would
/// run in place of the real program. <c>NoDefaultCurrentDirectoryInExePath=1</c> removes that search.
/// A library must not set it for its host; the CLI is the application, so it sets it for itself at start-up. A value the
/// user has already set is left alone. A program in the working folder is started as <c>.\name</c>.
/// </remarks>
internal static class ProgramLookupHardening
{
    internal const string Variable = "NoDefaultCurrentDirectoryInExePath";

    public static void Apply() => Apply(
        OperatingSystem.IsWindows(),
        Environment.GetEnvironmentVariable,
        Environment.SetEnvironmentVariable);

    internal static void Apply(bool windows, Func<string, string?> get, Action<string, string?> set)
    {
        if (windows && get(Variable) is null)
        {
            set(Variable, "1");
        }
    }
}
