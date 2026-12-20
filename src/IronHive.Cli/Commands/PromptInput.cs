using System.Text;

namespace IronHive.Cli.Commands;

/// <summary>
/// Where a one-shot run gets a prompt that is not on the command line: a file, or the process's standard input. A command
/// line has a length limit and goes through the shell's quoting; neither applies here.
/// </summary>
/// <param name="isRedirected">Whether standard input is a pipe or a file rather than a terminal.</param>
/// <param name="openStandardInput">Opens standard input as bytes - the console's own reader decodes with the code page.</param>
public sealed class PromptInput(bool isRedirected, Func<Stream> openStandardInput)
{
    /// <summary>The <c>--prompt-file</c> value that names standard input.</summary>
    internal const string StandardInputName = "-";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The standard input of this process.</summary>
    public static PromptInput Process { get; } = new(Console.IsInputRedirected, Console.OpenStandardInput);

    /// <summary>Whether standard input is a pipe or a file rather than a terminal.</summary>
    public bool IsRedirected { get; } = isRedirected;

    /// <summary>
    /// The prompt of <paramref name="settings"/>: the command line's own, the text of <c>--prompt-file</c>, or standard input
    /// when it is redirected and nothing else gives one. <see langword="null"/> when there is none.
    /// </summary>
    internal async Task<string?> ReadAsync(OneShotSettings settings, CancellationToken cancellationToken)
    {
        if (settings.GivenPrompt is { } given)
        {
            return given;
        }

        var fromInput = settings.PromptFile is null or StandardInputName;
        if (settings.PromptFile is null && !IsRedirected)
        {
            return null;
        }

        var name = fromInput ? "standard input" : $"'{settings.PromptFile}'";
        string text;
        try
        {
            // A read of standard input cannot be cancelled, so the wait for it is.
            text = await Task.Run(() => Read(fromInput ? openStandardInput() : File.OpenRead(settings.PromptFile!)), cancellationToken)
                .WaitAsync(cancellationToken);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidOperationException($"The prompt in {name} is not UTF-8 text.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The prompt in {name} could not be read: {ex.Message}", ex);
        }

        return string.IsNullOrWhiteSpace(text)
            ? throw new InvalidOperationException($"A prompt is required: {name} is empty.")
            : text;
    }

    // UTF-8 whatever the console's code page is; a byte order mark (also UTF-16's, which a Windows shell may write) is honoured
    // and dropped. The newline a shell ends its output with is not part of the prompt.
    private static string Read(Stream stream)
    {
        using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().TrimEnd('\r', '\n');
    }
}
