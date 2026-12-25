using System.Globalization;
using System.Text;

namespace IronHive.Cli.Services;

/// <summary>
/// What a person reads before they approve a call: every argument whole, a file change as the lines that change, and
/// characters a terminal would act on or hide written out. An approval of text nobody was shown approves nothing.
/// </summary>
internal static class ApprovalArguments
{
    // Past this a value is shown as its two ends with the size of the gap; the prompt then offers the whole of it.
    private const int MaxChars = 6000;
    private const int HeadChars = 4000;
    private const int TailChars = 1500;
    private const int ContextLines = 2;
    private const long MaxReadBytes = 1024 * 1024;
    private const int MaxChangedLines = 2000;

    internal enum LineKind { Plain, Removed, Added, Note }

    internal sealed record Line(LineKind Kind, string Text);

    /// <param name="Title">The argument's name, or what the section shows.</param>
    /// <param name="Lines">The lines to print, already safe for a terminal.</param>
    internal sealed record Section(string Title, IReadOnlyList<Line> Lines);

    /// <summary>The sections to show for a call, and whether any of them leaves something out.</summary>
    internal static (IReadOnlyList<Section> Sections, bool Cut) Describe(
        string toolName, IDictionary<string, object?>? arguments, string workingDirectory, bool whole = false)
    {
        var sections = new List<Section>();
        var cut = false;
        if (arguments is null)
        {
            return (sections, cut);
        }

        var shown = new HashSet<string>(StringComparer.Ordinal);
        if (toolName is "EditFile" or "edit_file"
            && Text(arguments, "oldText") is { } oldText && Text(arguments, "newText") is { } newText)
        {
            shown.UnionWith(["oldText", "newText"]);
            AddRest();
            var (title, lines) = Edited(arguments, oldText, newText, workingDirectory);
            Add(title, lines);
        }
        else if (toolName is "WriteFile" or "write_file" && Text(arguments, "content") is { } content)
        {
            shown.Add("content");
            AddRest();
            var (title, lines) = Written(arguments, content, workingDirectory);
            Add(title, lines);
        }
        else
        {
            AddRest();
        }

        return (sections, cut);

        void AddRest()
        {
            foreach (var (key, value) in arguments)
            {
                if (!shown.Contains(key))
                {
                    Add(Visible(key), [.. Split(value?.ToString() ?? "(null)").Select(line => new Line(LineKind.Plain, line))]);
                }
            }
        }

        void Add(string title, IReadOnlyList<Line> lines)
        {
            var safe = lines.Select(line => line with { Text = Visible(line.Text) }).ToList();
            if (!whole && Shorten(safe) is { } shorter)
            {
                cut = true;
                safe = shorter;
            }

            sections.Add(new Section(title, safe));
        }
    }

    private static (string Title, IReadOnlyList<Line> Lines) Written(
        IDictionary<string, object?> arguments, string content, string workingDirectory)
    {
        if (Text(arguments, "path") is not { Length: > 0 } path)
        {
            return ("content", [.. Split(content).Select(line => new Line(LineKind.Plain, line))]);
        }

        var append = IsTrue(arguments, "append");
        try
        {
            var asked = Path.GetFullPath(Path.Combine(workingDirectory, path));
            if (WrittenTo(asked, workingDirectory) is not { } file)
            {
                return ("content (the path leads to another machine or a device; what is there now was not looked at)", Added(content));
            }

            // The write goes through a link, so the file it changes is the one the link leads to.
            var where = file.FullName == asked ? string.Empty : $" {file.FullName}, which the path links to";
            if (!file.Exists)
            {
                return ($"new file{where}", Added(content));
            }

            // A pipe or a device also "exists"; only a file with content is opened.
            if (file.Length is > 0 and <= MaxReadBytes)
            {
                if (append)
                {
                    // Text after a last line without a line break joins that line, so the line itself changes.
                    var there = File.ReadAllText(file.FullName);
                    return ($"added at the end of the file{where}", Diff(there, there + content));
                }

                return ($"change to the existing file{where}", Diff(File.ReadAllText(file.FullName), content));
            }

            if (append)
            {
                return ($"added at the end of the file{where}", Added(content));
            }

            return ($"replaces the existing file{where} ({file.Length.ToString(CultureInfo.InvariantCulture)} bytes, not compared)", Added(content));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ("content (the file there now could not be read)", [.. Split(content).Select(line => new Line(LineKind.Plain, line))]);
        }
    }

    // The lines of the file as the edit leaves them, or the two texts when the file cannot say (it is not there, it is large,
    // or the edit does not match it and will fail).
    private static (string Title, IReadOnlyList<Line> Lines) Edited(
        IDictionary<string, object?> arguments, string oldText, string newText, string workingDirectory)
    {
        var apart = ("change", (IReadOnlyList<Line>)Diff(oldText, newText));
        if (Text(arguments, "path") is not { Length: > 0 } path || oldText.Length == 0)
        {
            return apart;
        }

        try
        {
            if (WrittenTo(Path.GetFullPath(Path.Combine(workingDirectory, path)), workingDirectory) is not { Exists: true, Length: > 0 and <= MaxReadBytes } file)
            {
                return apart;
            }

            var before = File.ReadAllText(file.FullName).ReplaceLineEndings("\n");
            var pieces = before.Split(oldText.ReplaceLineEndings("\n"));
            if (pieces.Length < 2 || (pieces.Length > 2 && !IsTrue(arguments, "replaceAll")))
            {
                return apart;
            }

            return (pieces.Length == 2 ? "change" : $"change in {(pieces.Length - 1).ToString(CultureInfo.InvariantCulture)} places",
                Diff(before, string.Join(newText.ReplaceLineEndings("\n"), pieces)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return apart;
        }
    }

    private static bool IsTrue(IDictionary<string, object?> arguments, string key) =>
        string.Equals(Text(arguments, key), "true", StringComparison.OrdinalIgnoreCase);

    private static List<Line> Added(string content) => [.. Split(content).Select(line => new Line(LineKind.Added, line))];

    // The file at the end of the links, or null when the way there leaves this machine: opening \\host\share signs the
    // person in to that host before they have answered.
    private static FileInfo? WrittenTo(string path, string workingDirectory)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(workingDirectory));
        for (var hops = 0; hops < 40; hops++)
        {
            if (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal)
                && !string.Equals(Path.GetPathRoot(path), root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var file = new FileInfo(path);
            if (file.LinkTarget is null)
            {
                return file;
            }

            path = file.ResolveLinkTarget(returnFinalTarget: false)!.FullName;
        }

        throw new IOException("Too many links.");
    }

    // Every line that goes and every line that comes, which is what is being approved, in the order of the file; the lines that
    // stay are counted, apart from two on each side of a change.
    private static List<Line> Diff(string before, string after)
    {
        var old = Split(before);
        var now = Split(after);
        var steps = Steps(old, now);
        if (steps.TrueForAll(step => step.Kind == LineKind.Plain))
        {
            return [new Line(LineKind.Note, before == after ? "(no change)" : "(only line endings change)")];
        }

        var near = new bool[steps.Count];
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Kind != LineKind.Plain)
            {
                near.AsSpan(Math.Max(0, i - ContextLines), Math.Min(steps.Count, i + ContextLines + 1) - Math.Max(0, i - ContextLines)).Fill(true);
            }
        }

        var lines = new List<Line>();
        for (var i = 0; i < steps.Count; i++)
        {
            if (near[i])
            {
                lines.Add(steps[i]);
                continue;
            }

            var first = i;
            while (i + 1 < steps.Count && !near[i + 1])
            {
                i++;
            }

            lines.Add(new Line(LineKind.Note, $"({(i - first + 1).ToString(CultureInfo.InvariantCulture)} unchanged lines)"));
        }

        return lines;
    }

    // The fewest removed and added lines that turn the one text into the other (Myers' algorithm: the work grows with the lines
    // that change, not with the file). Past the limit, all of the old lines and all of the new ones between the lines both texts
    // start and end with: that may repeat a line that stays, it never leaves out one that changes.
    private static List<Line> Steps(string[] old, string[] now)
    {
        var start = 0;
        while (start < old.Length && start < now.Length && old[start] == now[start])
        {
            start++;
        }

        var end = 0;
        while (end < old.Length - start && end < now.Length - start && old[^(end + 1)] == now[^(end + 1)])
        {
            end++;
        }

        var gone = old[start..^end];
        var come = now[start..^end];
        return
        [
            .. old[..start].Select(line => new Line(LineKind.Plain, line)),
            .. Fewest(gone, come) ?? [.. gone.Select(line => new Line(LineKind.Removed, line)), .. come.Select(line => new Line(LineKind.Added, line))],
            .. old[^end..].Select(line => new Line(LineKind.Plain, line)),
        ];
    }

    private static List<Line>? Fewest(string[] gone, string[] come)
    {
        // reached[k + offset]: how many old lines are behind on diagonal k (old lines - new lines) after the changes so far.
        // rounds[d]: the diagonals -d-1 .. d+1 of it, as they were before change number d.
        var limit = Math.Min(gone.Length + come.Length, MaxChangedLines);
        var offset = limit + 1;
        var reached = new int[(2 * limit) + 3];
        var rounds = new List<int[]>();
        for (var d = 0; d <= limit; d++)
        {
            rounds.Add(reached[(offset - d - 1)..(offset + d + 2)]);
            for (var k = -d; k <= d; k += 2)
            {
                var o = k == -d || (k != d && reached[offset + k - 1] < reached[offset + k + 1])
                    ? reached[offset + k + 1]
                    : reached[offset + k - 1] + 1;
                while (o < gone.Length && o - k < come.Length && gone[o] == come[o - k])
                {
                    o++;
                }

                reached[offset + k] = o;
                if (o >= gone.Length && o - k >= come.Length)
                {
                    return Back(gone, come, rounds);
                }
            }
        }

        return null;
    }

    private static List<Line> Back(string[] gone, string[] come, List<int[]> rounds)
    {
        var steps = new List<Line>();
        int o = gone.Length, n = come.Length;
        for (var d = rounds.Count - 1; d >= 0; d--)
        {
            var before = rounds[d];
            var k = o - n;
            var added = k == -d || (k != d && before[k + d] < before[k + d + 2]);
            var from = d == 0 ? 0 : added ? before[k + d + 2] : before[k + d];
            var stays = d == 0 ? 0 : added ? from : from + 1;
            while (o > stays)
            {
                steps.Add(new Line(LineKind.Plain, gone[--o]));
                n--;
            }

            if (d > 0)
            {
                steps.Add(added ? new Line(LineKind.Added, come[--n]) : new Line(LineKind.Removed, gone[--o]));
            }
        }

        steps.Reverse();
        return steps;
    }

    private static List<Line>? Shorten(List<Line> lines)
    {
        var total = lines.Sum(line => line.Text.Length + 1);
        if (lines.Sum(Cost) <= MaxChars)
        {
            return null;
        }

        var head = Take(lines, HeadChars, fromEnd: false);
        var tail = Take(lines, TailChars, fromEnd: true);
        var hidden = total - head.Concat(tail).Sum(line => line.Text.Length + 1);
        return [.. head, new Line(LineKind.Note, $"... {hidden.ToString("N0", CultureInfo.InvariantCulture)} characters are not shown here ..."), .. tail];
    }

    // A short line takes a row of the screen all the same: thousands of empty ones would push the rest out of sight.
    private static int Cost(Line line) => Math.Max(line.Text.Length + 1, 40);

    private static List<Line> Take(List<Line> lines, int budget, bool fromEnd)
    {
        var taken = new List<Line>();
        for (var i = 0; i < lines.Count && budget > 0; i++)
        {
            var line = fromEnd ? lines[^(i + 1)] : lines[i];
            if (line.Text.Length > budget)
            {
                line = line with { Text = fromEnd ? line.Text[^budget..] : line.Text[..budget] };
            }

            taken.Add(line);
            budget -= Cost(line);
        }

        if (fromEnd)
        {
            taken.Reverse();
        }

        return taken;
    }

    private static string? Text(IDictionary<string, object?> arguments, string key) =>
        arguments.TryGetValue(key, out var value) ? value?.ToString() : null;

    private static string[] Split(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>
    /// The text with every character a terminal acts on or does not show written as <c>\u{XXXX}</c>: control characters
    /// (a lone carriage return overwrites the line before it), and the format characters that reorder or hide text.
    /// </summary>
    internal static string Visible(string text)
    {
        var visible = new StringBuilder(text.Length);
        var previousIsAscii = true;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsHidden(rune, previousIsAscii))
            {
                visible.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X4}}}");
            }
            else
            {
                visible.Append(rune.ToString());
            }

            previousIsAscii = rune.IsAscii;
        }

        return visible.ToString();
    }

    // U+200D joins emoji and the letters of some scripts, so it stays after one of those; the tab stays too. The second line
    // is letters and marks that draw nothing (Hangul fillers, variation selectors other than the two emoji use).
    private static bool IsHidden(Rune rune, bool afterAscii) => rune.Value switch
    {
        '\t' => false,
        0x200D => afterAscii,
        0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x3164 or 0xFFA0
            or (>= 0xFE00 and <= 0xFE0D) or (>= 0xE0100 and <= 0xE01EF) => true,
        _ => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator,
    };
}
