using System.Text.Json;
using System.Text.RegularExpressions;
using IronHive.Host.Protocol;
using Microsoft.Extensions.AI;

namespace IronHive.Host.Server;

/// <summary>The bounds on the tools a client may declare for one turn (<see cref="TurnOptions.HostTools"/>).</summary>
/// <remarks>
/// The declarations are text the model reads, supplied by the client - the same trust as the user's message - so they are
/// bounded rather than passed through. A declaration past a bound is refused with <see cref="InvalidHostToolsException"/>,
/// never trimmed: a client that believes the model saw its whole schema must not be wrong.
/// </remarks>
public static class HostToolLimits
{
    /// <summary>How many tools one turn may declare.</summary>
    public const int MaxTools = 32;

    /// <summary>The longest tool name, in characters.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The longest tool description, in characters.</summary>
    public const int MaxDescriptionLength = 1024;

    /// <summary>The longest input schema, as the JSON text of its object, in characters.</summary>
    public const int MaxSchemaLength = 8192;
}

/// <summary>
/// <see cref="TurnOptions.HostTools"/> asked for something the server cannot honour: a name that is already one of the
/// agent's tools, a repeated name, a name the providers cannot carry, a schema that is not an object, or a bound passed
/// (<see cref="HostToolLimits"/>). It reaches the client as an <see cref="ErrorEvent"/> coded
/// <see cref="ErrorCodes.InvalidHostTools"/>, and the turn does not start.
/// </summary>
public sealed class InvalidHostToolsException : ArgumentException
{
    /// <summary>Creates the exception with the reason, which names the declaration at fault.</summary>
    public InvalidHostToolsException(string message)
        : base(message, "options")
    {
    }
}

internal static partial class HostToolDeclarations
{
    // What every provider carries as a tool name: a dot or a space (an MCP server's `message.send`) is refused by some of them.
    [GeneratedRegex("^[A-Za-z0-9_-]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>The declarations as the model should see them (declaration-only: nothing on the server can run them).</summary>
    /// <exception cref="InvalidHostToolsException">A declaration is refused.</exception>
    public static IReadOnlyList<AITool> Build(IReadOnlyList<HostToolDeclaration?>? declarations, IReadOnlyCollection<AITool> registeredTools)
    {
        if (declarations is null or { Count: 0 })
        {
            return [];
        }

        if (declarations.Count > HostToolLimits.MaxTools)
        {
            throw new InvalidHostToolsException(
                $"Turn options declare {declarations.Count} host tools; a turn may declare at most {HostToolLimits.MaxTools}.");
        }

        var registered = new HashSet<string>(registeredTools.Select(t => t.Name), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var built = new List<AITool>(declarations.Count);
        foreach (var declaration in declarations)
        {
            if (declaration is null)
            {
                throw new InvalidHostToolsException("A host tool declaration is null.");
            }

            var name = declaration.Name;
            if (string.IsNullOrEmpty(name) || name.Length > HostToolLimits.MaxNameLength || !NamePattern().IsMatch(name))
            {
                throw new InvalidHostToolsException(
                    $"The host tool name '{name}' is not allowed: a name is 1 to {HostToolLimits.MaxNameLength} letters, digits, '_' or '-'.");
            }

            if (registered.Contains(name))
            {
                throw new InvalidHostToolsException(
                    $"The host tool '{name}' is already a tool of this agent; declare the client's tool under another name.");
            }

            if (!seen.Add(name))
            {
                throw new InvalidHostToolsException($"The host tool '{name}' is declared twice in one turn.");
            }

            var description = declaration.Description ?? string.Empty;
            if (description.Length > HostToolLimits.MaxDescriptionLength)
            {
                throw new InvalidHostToolsException(
                    $"The description of host tool '{name}' is {description.Length} characters; at most {HostToolLimits.MaxDescriptionLength} are accepted.");
            }

            if (declaration.InputSchema.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidHostToolsException(
                    $"The input schema of host tool '{name}' must be a JSON object (found {declaration.InputSchema.ValueKind}).");
            }

            if (declaration.InputSchema.GetRawText().Length > HostToolLimits.MaxSchemaLength)
            {
                throw new InvalidHostToolsException(
                    $"The input schema of host tool '{name}' is larger than {HostToolLimits.MaxSchemaLength} characters.");
            }

            built.Add(AIFunctionFactory.CreateDeclaration(name, description, declaration.InputSchema));
        }

        return built;
    }
}
