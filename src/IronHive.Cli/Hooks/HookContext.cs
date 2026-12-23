using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using IronHive.Agent.Context;
using IronHive.Agent.Mode;
using Microsoft.Extensions.AI;

namespace IronHive.Cli.Hooks;

/// <summary>What hooks say to the model, marked as theirs: it reads which text is a person's or a tool's and which a hook added.</summary>
internal static class HookContext
{
    private const string Tag = "hook-context";

    // What the model reads keeps its characters: no \u escapes for text that is not ASCII.
    private static readonly JsonSerializerOptions Format = new(AIJsonUtilities.DefaultOptions) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The texts as one block; null when there is none.</summary>
    public static string? Block(HookEvent at, IEnumerable<string> texts)
    {
        // A text that carries the closing tag must not end the block early.
        var said = string.Join("\n\n", texts.Select(text => text.Replace($"</{Tag}", $"<\\/{Tag}", StringComparison.OrdinalIgnoreCase)));
        return said.Length == 0 ? null : $"<{Tag} event=\"{at}\">\n{said}\n</{Tag}>";
    }

    /// <summary>
    /// A tool's result with the block after it. What marks the result stays: an image is still an image, and what an MCP server
    /// reported as an error is still one.
    /// </summary>
    public static object? After(object? result, string? block)
    {
        if (block is null)
        {
            return result;
        }

        switch (result)
        {
            case null:
                return block;
            case string text:
                return Joined(text, block);
            case ToolCallRefusal refusal:
                return refusal with { Reason = Joined(refusal.Reason, block) };
            case TextContent content:
                return new TextContent(Joined(content.Text, block)) { Annotations = content.Annotations, AdditionalProperties = content.AdditionalProperties };
            case AIContent content:
                return new List<AIContent> { content, new TextContent(block) };
            case IEnumerable<AIContent> contents:
                return new List<AIContent>([.. contents, new TextContent(block)]);
        }

        var json = ToJson(result);
        if (json is JsonObject { } answer && answer["content"] is JsonArray blocks)
        {
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = block });
            return JsonSerializer.SerializeToElement(answer, Format);
        }

        return Joined(json is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : json?.ToJsonString(Format) ?? "null", block);
    }

    /// <summary>A result, or a call's arguments, as the hooks read it. Content that is not text is described, not copied.</summary>
    public static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        AIContent or IEnumerable<AIContent> => ToolResultText.Of(value),
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), Format),
    };

    private static string Joined(string text, string block) => text.Length == 0 ? block : $"{text}\n\n{block}";
}
