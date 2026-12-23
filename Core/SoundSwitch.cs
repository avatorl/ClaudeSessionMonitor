// Shows and switches the sounds of the "sound-and-toast" plugin for Claude Code. This app makes no sounds itself. The plugin
// looks up the setting before each sound, so a change works at once in all sessions.
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace ClaudeSessionMonitor.Core;

// Which sounds the plugin plays. "Alerts" means only the important ones, for example when Claude needs a permission.
public enum SoundMode { Off, Alerts, On }

public sealed class SoundSwitch(string claudeFolder)
{
    // The Windows user variable that holds the setting. The plugin and its /sound command use the same one.
    private const string Variable = "CLI_SOUND";
    // Where Windows keeps the variables of the current user.
    private const string VariablesKey = "Environment";

    private DateTime _settingsWritten;
    private bool _pluginIsOn;

    // Whether the plugin is switched on in Claude Code's settings. The file is only read again after it has changed.
    public bool PluginIsOn()
    {
        string settings = Path.Combine(claudeFolder, "settings.json");
        try
        {
            if (!File.Exists(settings)) return _pluginIsOn = false;
            var written = File.GetLastWriteTimeUtc(settings);
            if (written == _settingsWritten) return _pluginIsOn;
            using var doc = JsonDocument.Parse(ReadOnlyFile.ReadText(settings), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            // The plugins are listed by name and source, such as "sound-and-toast@avatorl": true.
            _pluginIsOn = doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("enabledPlugins", out var plugins) && plugins.ValueKind == JsonValueKind.Object
                && plugins.EnumerateObject().Any(p => p.Name.StartsWith("sound-and-toast@", StringComparison.Ordinal) && p.Value.ValueKind == JsonValueKind.True);
            _settingsWritten = written;
        }
        // The file is just being written. What was known before is good enough until the next look.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return _pluginIsOn;
    }

    // The setting now. Reading it takes no noticeable time.
    public static SoundMode Current => Parse(Environment.GetEnvironmentVariable(Variable, EnvironmentVariableTarget.User));

    // Translates the variable. The plugin is silent if it is missing or holds anything else.
    public static SoundMode Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "on" => SoundMode.On,
        "alerts" => SoundMode.Alerts,
        _ => SoundMode.Off,
    };

    // The setting that a click leads to, in the same order as the plugin's /sound command.
    public static SoundMode After(SoundMode mode) => mode switch
    {
        SoundMode.On => SoundMode.Alerts,
        SoundMode.Alerts => SoundMode.Off,
        _ => SoundMode.On,
    };

    // WARNING: changes the Windows registry. Only the plugin's own variable, found by its fixed name, is written, and only for
    // the current user. The usual .NET function would also notify every open window and wait for each to answer, which can
    // take seconds. The plugin reads the stored value itself, so that isn't needed.
    // Fails with an exception if Windows doesn't allow the change.
    public static void Set(SoundMode mode)
    {
        using var variables = Registry.CurrentUser.CreateSubKey(VariablesKey);
        variables.SetValue(Variable, mode.ToString().ToLowerInvariant());
    }
}
