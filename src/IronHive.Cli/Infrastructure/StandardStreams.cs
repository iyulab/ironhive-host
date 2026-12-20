using System.Text;

namespace IronHive.Cli.Infrastructure;

/// <summary>
/// Makes redirected standard streams UTF-8. .NET decodes and encodes them with the console's code page, so on Windows the
/// same bytes meant different text on different machines: an answer outside the code page was written as <c>?</c>, and a
/// <c>--server</c> client's UTF-8 request was read as other characters.
/// </summary>
/// <remarks>A terminal's own streams are left alone: the terminal decides how they are shown.</remarks>
internal static class StandardStreams
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void UseUtf8WhenRedirected()
    {
        if (Console.IsInputRedirected)
        {
            Console.SetIn(Reader(Console.OpenStandardInput()));
        }

        if (Console.IsOutputRedirected)
        {
            Console.SetOut(Writer(Console.OpenStandardOutput()));
        }

        if (Console.IsErrorRedirected)
        {
            Console.SetError(Writer(Console.OpenStandardError()));
        }
    }

    internal static TextReader Reader(Stream stream) => new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);

    internal static TextWriter Writer(Stream stream) => new StreamWriter(stream, Utf8) { AutoFlush = true };
}
