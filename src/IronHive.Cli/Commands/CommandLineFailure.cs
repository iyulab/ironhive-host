using Spectre.Console;
using Spectre.Console.Cli;

namespace IronHive.Cli.Commands;

/// <summary>
/// A failure the command line raised before a command ran - an option no command declares, a value that does not parse, a
/// settings validation - or one a command let escape. A machine format gets its failure object on stdout (and nothing else
/// there); text gets the parser's own rendering on stderr.
/// </summary>
internal static class CommandLineFailure
{
    public static int Report(Exception failure, IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        // A parser or validation failure is the caller's command line; anything else escaped a command and is classified the
        // way a run's error is.
        var errorKind = failure is CommandAppException ? RunOutcome.RunErrorKind : RunOutcome.ErrorKindOf(failure);
        if (args.Contains("--server") && args.Contains("run"))
        {
            // stdout is the protocol channel: the failure is one wire event, the sentence goes to stderr.
            ServerStartFailure.ReportAsync(failure, stdout, stderr).GetAwaiter().GetResult();
            return RunOutcome.Error;
        }

        if (OneShotWire.Requested(args) is { } format && OneShotWire.StartFailure(format, failure.Message, errorKind: errorKind) is { } line)
        {
            stdout.WriteLine(line);
            return RunOutcome.Error;
        }

        if (failure is CommandAppException { Pretty: { } pretty })
        {
            AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(stderr) }).Write(pretty);
        }
        else
        {
            stderr.WriteLine($"Error: {failure.Message}");
        }

        return RunOutcome.Error;
    }
}
