namespace IronHive.Cli.Infrastructure;

/// <summary>
/// The command-line parser reads every argument that starts with a dash as an option, so a prompt that begins with one —
/// a markdown bullet (<c>- You are given ...</c>), a quoted list — ended <c>run -p "&lt;prompt&gt;"</c> with
/// «Option does not have a name» before the agent started. A task statement written as a bullet list is an ordinary prompt.
/// </summary>
internal static class PromptArguments
{
    /// <summary>
    /// Rewrites, for the commands that take a prompt, <c>-p &lt;text&gt;</c> / <c>--prompt &lt;text&gt;</c> to <c>--prompt=&lt;text&gt;</c>
    /// (<c>--instructions</c> likewise) when the text starts with a dash, and the argument after <c>run --</c> to the same form: the
    /// parser reads that whole as the option's value. Whatever stands where the prompt belongs is the prompt, so text from
    /// elsewhere never becomes an option. Everything else is passed through untouched.
    /// </summary>
    public static string[] Normalize(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        // `models -p` names a provider; only the default command and `run` have a prompt.
        var isRun = args is ["run", ..];
        if (!isRun && args is [not ['-', ..], ..])
        {
            return args;
        }

        var result = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-p" or "--prompt" or "--instructions" && i + 1 < args.Length && args[i + 1] is ['-', ..])
            {
                result.Add((args[i] == "--instructions" ? "--instructions=" : "--prompt=") + args[i + 1]);
                i++;
                continue;
            }

            // The parser reads a lone "-" as an option without a name.
            if (args[i] == "--prompt-file" && i + 1 < args.Length && args[i + 1] == "-")
            {
                result.Add("--prompt-file=-");
                i++;
                continue;
            }

            if (isRun && args[i] == "--")
            {
                if (i + 1 < args.Length)
                {
                    result.Add("--prompt=" + args[i + 1]);
                    result.AddRange(args[(i + 2)..]);
                }

                break;
            }

            result.Add(args[i]);
        }

        return [.. result];
    }
}
