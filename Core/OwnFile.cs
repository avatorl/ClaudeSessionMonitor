// Reads and writes the app's own small files (settings and categories), so that nothing in them gets lost: a file that is
// busy is never taken for an empty one, and a damaged one is copied before it is replaced.
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeSessionMonitor.Core;

public static class OwnFile
{
    // The text of a file, or nothing if there is no such file. Another program, such as a virus scanner, may be using it for
    // a moment, especially right after signing in to Windows, so it is tried several times within half a second. After that
    // this fails with an IOException or UnauthorizedAccessException.
    public static string? Read(string path, int attempts = 5) => Patiently(attempts, () =>
    {
        try { return File.ReadAllText(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    });

    // WARNING: replaces a file. Only for the app's own files, whose paths are fixed. The new text is written next to the old
    // file first and is safely on the disk before it takes its place, so neither a crash nor a power cut can damage it.
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Patiently(5, () =>
        {
            using (var file = new FileStream(path + ".new", FileMode.Create))
            {
                file.Write(System.Text.Encoding.UTF8.GetBytes(text));
                file.Flush(flushToDisk: true);
            }
            File.Move(path + ".new", path, overwrite: true);
            return true;
        });
    }

    // Keeps a copy of a damaged file as "<name>.damaged", in place of an earlier copy. Fails if that is not possible; the
    // damaged file must then not be replaced.
    public static void KeepDamaged(string path)
    {
        if (File.Exists(path)) File.Copy(path, path + ".damaged", overwrite: true);
    }

    // Fills the properties of an object from saved text, each by itself: a value that is unknown or has the wrong form
    // leaves only that property as it was. "skip" names properties to leave alone. Fails with a JsonException if the text as
    // a whole is damaged.
    public static void Fill(object target, string text, JsonSerializerOptions form, Func<string, bool>? skip = null)
    {
        using var saved = JsonDocument.Parse(text);
        if (saved.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("The file holds no settings.");
        foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || property.GetCustomAttribute<JsonIgnoreAttribute>() != null || skip?.Invoke(property.Name) == true) continue;
            string name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;
            if (!saved.RootElement.TryGetProperty(name, out var value)) continue;
            try
            {
                object? read = value.Deserialize(property.PropertyType, form);
                // A choice can also be saved as a number, and that number can be one this version does not have.
                if (property.PropertyType.IsEnum && !Enum.IsDefined(property.PropertyType, read!)) continue;
                property.SetValue(target, read);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or TargetInvocationException) { }
        }
    }

    // Tries something with a file, up to so many times with a short wait in between.
    private static T Patiently<T>(int attempts, Func<T> action)
    {
        for (int attempt = 1; ; attempt++)
            try { return action(); }
            catch (Exception e) when (attempt < attempts && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
    }
}
