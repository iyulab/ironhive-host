using System.Text.Json;
using System.Text.Json.Nodes;

namespace IronHive.Cli.Hooks;

/// <summary>Reads JSON that somebody else wrote - a hooks file, a hook's answer - whole, so nothing in it fails later on.</summary>
internal static class HookJson
{
    /// <exception cref="FormatException">It is not JSON, names a field twice, or holds text that is not text (half a character).</exception>
    public static JsonNode? Parse(ReadOnlySpan<byte> content, bool lenient = false)
    {
        try
        {
            var node = JsonNode.Parse(content, documentOptions: new JsonDocumentOptions
            {
                // Which of two fields with one name was meant is not for the reader to guess.
                AllowDuplicateProperties = false,
                CommentHandling = lenient ? JsonCommentHandling.Skip : JsonCommentHandling.Disallow,
                AllowTrailingCommas = lenient,
            });
            Touch(node);
            return node;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    // A node reads its names and texts when they are asked for, and throws then.
    private static void Touch(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject fields:
                foreach (var (_, value) in fields)
                {
                    Touch(value);
                }

                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    Touch(item);
                }

                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                _ = value.GetValue<string>();
                break;
        }
    }
}
