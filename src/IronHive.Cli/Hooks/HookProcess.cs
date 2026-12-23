using System.Diagnostics;
using System.Text;
using IronHive.Agent.Tools;

namespace IronHive.Cli.Hooks;

/// <summary>Runs the program of a <c>command</c> hook: the event on its standard input, its verdict on its output.</summary>
internal static class HookProcess
{
    // More than any verdict: what a hook prints past this is read and dropped, so it never blocks on a full pipe.
    private const int MaxOutput = 1_000_000;

    // A program the hook left running may hold the pipes open after the hook itself has ended.
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(2);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <param name="hook">What to start.</param>
    /// <param name="folder">Where.</param>
    /// <param name="input">Its standard input.</param>
    /// <param name="removedVariables">The environment variables it does not get.</param>
    /// <param name="deadline">How long the program may run. It says nothing any more once the program has ended.</param>
    /// <param name="cancellationToken">Stops the program and the wait.</param>
    /// <exception cref="OperationCanceledException">A token was cancelled; the program and what it started are stopped.</exception>
    /// <exception cref="Exception">The program cannot be started.</exception>
    public static async Task<(int ExitCode, string Output, string Error, bool Cut)> RunAsync(
        HookHandler hook, string folder, string input, IEnumerable<string> removedVariables, CancellationToken deadline,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = StartInfoOf(hook, folder, removedVariables) };
        process.Start();
        var output = new Capture(process.StandardOutput);
        var error = new Capture(process.StandardError);
        try
        {
            // Beside the wait, not before it: a hook that never reads its input would otherwise hold the turn on a full pipe.
            var write = WriteAsync(process.StandardInput, input, deadline);
            await process.WaitForExitAsync(deadline);
            await Task.WhenAny(Task.WhenAll(write, output.Done, error.Done), Task.Delay(OutputGrace, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            return (process.ExitCode, output.Text, error.Text, output.Cut);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It ended meanwhile.
        }
    }

    private static async Task WriteAsync(StreamWriter writer, string input, CancellationToken cancellationToken)
    {
        try
        {
            await using (writer)
            {
                await writer.WriteAsync(input.AsMemory(), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // A hook does not have to read its input.
        }
    }

    private static ProcessStartInfo StartInfoOf(HookHandler hook, string folder, IEnumerable<string> removedVariables)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (hook.Arguments is { } arguments)
        {
            start.FileName = ProgramResolver.Resolve(InFolder(hook.Command!, folder));
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(InFolder(argument, folder));
            }
        }
        else if (hook.PowerShell ?? (OperatingSystem.IsWindows() && GitBash() is null))
        {
            start.FileName = ProgramResolver.Resolve(PowerShell());
            foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", PowerShellScript(hook.Command!)])
            {
                start.ArgumentList.Add(argument);
            }
        }
        else
        {
            start.FileName = ProgramResolver.Resolve(Shell());
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(hook.Command!);
        }

        foreach (var name in removedVariables)
        {
            start.Environment.Remove(name);
        }

        start.Environment["IRONHIVE_PROJECT_DIR"] = folder;
        // The name hook scripts written for Claude Code read.
        start.Environment["CLAUDE_PROJECT_DIR"] = folder;
        foreach (var (name, value) in hook.Environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        if (OperatingSystem.IsWindows())
        {
            // A program named without a folder is looked up on PATH only, as in the shell tool.
            start.Environment[ProgramResolver.NoCurrentDirectoryVariable] = "1";
        }

        return start;
    }

    // Without a shell nothing else would put the folder in.
    private static string InFolder(string text, string folder) => text
        .Replace("${IRONHIVE_PROJECT_DIR}", folder, StringComparison.Ordinal)
        .Replace("${CLAUDE_PROJECT_DIR}", folder, StringComparison.Ordinal);

    // The input and the output are UTF-8 whatever the console's code page is, and the exit code is the one of the last program
    // (-Command turns every code but 0 into 1).
    private static string PowerShellScript(string command) =>
        "[Console]::InputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false\n"
        + command
        + "\n$ok = $?\nif ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE }\nif (-not $ok) { exit 1 }";

    private static string PowerShell()
    {
        if (ProgramResolver.TryResolve("pwsh", out var core))
        {
            return core;
        }

        return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
            : throw new FileNotFoundException("PowerShell (pwsh) was not found on PATH.");
    }

    private static string Shell() => !OperatingSystem.IsWindows() ? "/bin/sh"
        : GitBash() ?? throw new FileNotFoundException("Git Bash was not found; set \"shell\": \"powershell\" or install Git for Windows.");

    // Not whatever `bash` is on PATH: on Windows that can be the one of WSL, which sees neither the folder nor the programs the
    // same way.
    private static string? GitBash()
    {
        var roots = new List<string?>
        {
            ProgramResolver.TryResolve("git", out var git) ? Path.GetDirectoryName(Path.GetDirectoryName(git)) : null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git"),
        };
        return roots.OfType<string>().Select(root => Path.Combine(root, "bin", "bash.exe")).FirstOrDefault(File.Exists);
    }

    private sealed class Capture
    {
        private readonly StringBuilder _text = new();

        public Capture(StreamReader reader) => Done = ReadAsync(reader);

        public Task Done { get; }

        public bool Cut { get; private set; }

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        private async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer)) > 0)
                {
                    lock (_text)
                    {
                        var kept = Math.Min(read, MaxOutput - _text.Length);
                        _text.Append(buffer, 0, kept);
                        Cut |= kept < read;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // The program was stopped.
            }
        }
    }
}
