// Small helpers that read a JSON field and return a harmless default if it is missing or of another type.
// Claude Code's files are not a documented format, so no field can be taken for granted.
using System.Text.Json;

namespace ClaudeSessionMonitor.Core;

public static class JsonHelpers
{
    // Returns a field that holds text, or an empty text.
    public static string Text(this JsonElement e, string name) => e.Has(name, out var v) ? v.TextValue() : "";

    // Returns the text that a value itself consists of, or an empty text if it is something else.
    public static string TextValue(this JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return "";
        try { return value.GetString() ?? ""; }
        // Claude Code sometimes shortens a text in the middle of an emoji, and half an emoji is not valid text.
        catch (InvalidOperationException) { return ""; }
    }

    // Returns whether a field is there and says "true".
    public static bool Flag(this JsonElement e, string name) =>
        e.Has(name, out var v) && v.ValueKind == JsonValueKind.True;

    // Returns a field that holds a whole number, or 0.
    public static long Number(this JsonElement e, string name) =>
        e.Has(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    // Looks up a field. Anything that is not a group of named fields, such as a list, simply doesn't have it.
    private static bool Has(this JsonElement e, string name, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value);
    }
}
