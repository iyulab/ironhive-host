using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IronHive.Cli.Hooks;

namespace IronHive.Cli.Plugins;

/// <summary>Something about a plugin a person has to know: it cannot be fetched, read or installed. The message is for them.</summary>
internal sealed class PluginException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One value a plugin asks its user for (<c>userConfig</c>).</summary>
internal sealed record PluginOption
{
    public required string Key { get; init; }

    public string Type { get; init; } = "string";

    public string? Title { get; init; }

    public string? Description { get; init; }

    public bool Required { get; init; }

    public string? Default { get; init; }

    public bool Sensitive { get; init; }

    public bool Multiple { get; init; }

    public IReadOnlyList<string> Choices { get; init; } = [];

    public double? Min { get; init; }

    public double? Max { get; init; }

    /// <summary>The value as it is kept, or why it is not one.</summary>
    /// <exception cref="PluginException">The option does not take it.</exception>
    public string Checked(string value)
    {
        switch (Type)
        {
            case "boolean":
                return bool.TryParse(value, out var flag)
                    ? (flag ? "true" : "false")
                    : throw new PluginException($"{Key} is true or false, not \"{value}\"");
            case "number":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                {
                    throw new PluginException($"{Key} is a number, not \"{value}\"");
                }

                return number < Min || number > Max
                    ? throw new PluginException(string.Create(CultureInfo.InvariantCulture, $"{Key} is a number{Bounds()}, not {value}"))
                    : value.Trim();
            case "directory" or "file":
                return Path.GetFullPath(PluginSource.ExpandHome(value));
            default:
                return Choices.Count > 0 && !Choices.Contains(value, StringComparer.Ordinal)
                    ? throw new PluginException($"{Key} is one of {string.Join(", ", Choices)}, not \"{value}\"")
                    : value;
        }
    }

    private string Bounds() => string.Create(CultureInfo.InvariantCulture, $"{(Min is { } min ? $" from {min}" : "")}{(Max is { } max ? $" up to {max}" : "")}");
}

/// <summary>
/// What a plugin says about itself in <c>.claude-plugin/plugin.json</c>, the file Claude Code reads: the same bundle installs in both.
/// </summary>
internal sealed partial record PluginManifest(string Name, string? Version, string? Description, IReadOnlyList<PluginOption> Options, JsonObject Document)
{
    /// <summary>The file, relative to the plugin's folder.</summary>
    public const string FilePath = ".claude-plugin/plugin.json";

    /// <summary>Reads the manifest of the plugin in <paramref name="root"/>.</summary>
    /// <exception cref="PluginException">There is none, or it cannot be used.</exception>
    public static PluginManifest Read(string root)
    {
        var path = Path.Combine(root, FilePath);
        if (!File.Exists(path))
        {
            throw new PluginException($"there is no {FilePath} in {root}");
        }

        try
        {
            return Parse(JsonFile(path));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new PluginException($"{FilePath} cannot be used: {ex.Message}", ex);
        }
    }

    /// <summary>Reads a JSON object from a file somebody else wrote.</summary>
    /// <exception cref="FormatException">It is not one.</exception>
    public static JsonObject JsonFile(string path)
    {
        ReadOnlySpan<byte> content = File.ReadAllBytes(path);
        return HookJson.Parse(content.StartsWith("\uFEFF"u8) ? content[3..] : content, lenient: true) as JsonObject
            ?? throw new FormatException("it is not a JSON object");
    }

    /// <summary>Whether <paramref name="name"/> can name a plugin: it is a folder's name and a part of every name the plugin brings.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <exception cref="FormatException">It does not name a plugin, or an option is not one.</exception>
    public static PluginManifest Parse(JsonObject document)
    {
        var name = TextOf(document, "name");
        if (!IsName(name))
        {
            throw new FormatException("\"name\" must be 1 to 64 letters, digits, '-', '_' or '.', and start with a letter or a digit");
        }

        var options = document["userConfig"] switch
        {
            null => [],
            JsonObject fields => fields.Select(field => ReadOption(field.Key, field.Value)).ToList(),
            _ => throw new FormatException("\"userConfig\" must be an object"),
        };
        return new PluginManifest(name!, TextOf(document, "version"), TextOf(document, "description"), options, document);
    }

    private static PluginOption ReadOption(string key, JsonNode? node)
    {
        if (!KeyPattern().IsMatch(key) || node is not JsonObject option)
        {
            throw new FormatException($"userConfig.{key} must be an object, named with letters, digits and '_'");
        }

        var type = TextOf(option, "type") ?? "string";
        if (type is not ("string" or "number" or "boolean" or "directory" or "file"))
        {
            throw new FormatException($"userConfig.{key}: there is no type \"{type}\"");
        }

        return new PluginOption
        {
            Key = key,
            Type = type,
            Title = TextOf(option, "title"),
            Description = TextOf(option, "description"),
            Required = Is(option, "required"),
            Sensitive = Is(option, "sensitive"),
            Multiple = Is(option, "multiple"),
            Default = option["default"] switch
            {
                null => null,
                JsonArray items => string.Join(',', items.Select(item => item?.ToString())),
                var value => value.ToString(),
            },
            Choices = option["options"] is JsonArray choices ? [.. choices.Select(choice => choice?.ToString()).OfType<string>()] : [],
            Min = NumberOf(option, "min"),
            Max = NumberOf(option, "max"),
        };
    }

    private static string? TextOf(JsonObject from, string field) => from[field] switch
    {
        null => null,
        var value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        _ => throw new FormatException($"\"{field}\" must be a string"),
    };

    private static double? NumberOf(JsonObject from, string field) =>
        from[field] is { } value && value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>() : null;

    private static bool Is(JsonObject from, string field) => from[field]?.GetValueKind() == JsonValueKind.True;

    // Never "." or "..", and nothing a path or a "plugin:name:server" could be taken apart at.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,62}[A-Za-z0-9_-]\z|\A[A-Za-z0-9]\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex KeyPattern();
}
