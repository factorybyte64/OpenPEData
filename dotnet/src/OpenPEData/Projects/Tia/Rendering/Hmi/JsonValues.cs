using System.Text.Json.Nodes;

using OpenPEData.Projects.Tia.Rendering.Layout;

namespace OpenPEData.Projects.Tia.Rendering;

/// <summary>Values of the JSON result tree of OpenPEData.</summary>
internal static class JsonValues
{
    /// <summary>The non-null elements of an array; empty for anything else.</summary>
    internal static IEnumerable<JsonNode> Arr(JsonNode? n) =>
        n is JsonArray a ? a.Where(x => x != null).Select(x => x!) : [];

    /// <summary>A string value, or the JSON text of any other value; null for null.</summary>
    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString();
}
