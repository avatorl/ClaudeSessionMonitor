// The user's choices, and the one small file they are kept in. This is the only file the app ever writes.
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClaudeSessionMonitor.Core;

namespace ClaudeSessionMonitor;

public enum ThemeChoice { Automatic, Dark, Light }

// The pairs of keyboard shortcuts offered: one key shows or collapses the window, the other goes to a waiting session.
// Ctrl+Alt+letter is avoided on purpose: on many keyboards it types accented letters.
public enum ShortcutChoice { CtrlAltHome, CtrlShiftF12, Off }

// Where the full window was, in screen pixels. For a maximized window this is the place it goes back to.
public sealed record SavedPlace(int Left, int Top, int Width, int Height, bool Maximized);

// Reads and writes the chosen assistant by name. A name this version does not offer, such as one that has since been
// removed, becomes Claude.ai; without this the whole settings file would count as damaged.
public sealed class AssistantReader : JsonConverter<AssistantChoice>
{
    public override AssistantChoice Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), out AssistantChoice choice) ? choice : AssistantChoice.Claude;

    public override void Write(Utf8JsonWriter writer, AssistantChoice value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public sealed class Settings : INotifyPropertyChanged
{
    // The limits of the sliders in the settings panel; MainWindow.xaml uses them too. The sliders only accept numbers of the
    // type "double", also for whole minutes.
    public const double SmallestFont = 12, LargestFont = 24, NormalFont = 16, LongestKeepEnded = 60;
    public const double SmallestListCpu = 0.5, LargestListCpu = 20, SmallestListMemory = 10, LargestListMemory = 2000;

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeSessionMonitor", "settings.json");

    public static Settings Current { get; private set; } = new();

    // A plain-language message if the settings could not be loaded or saved.
    [JsonIgnore] public string? Problem { get; private set; }

    // True while the settings file could not be read and has not been replaced yet.
    [JsonIgnore] public bool FileIsUnread { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private ThemeChoice _theme;
    private ShortcutChoice _shortcut;
    private double _fontSize = NormalFont, _transparency = 45;
    private int _keepEndedMinutes = 10;
    private bool _keepSpace, _alwaysOnTop, _showAllFinished, _collapseAfterSwitch;
    private AssistantChoice _assistant;
    private string _defaultFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string _myAppsFolder = "";
    private bool _aiAssistance;
    private Dictionary<string, Core.ModelPrice>? _prices;
    private DateTime? _pricesFetched;
    private int? _stripLeft, _stripTop;
    private double? _stripWidth;
    private SavedPlace? _windowPlace;

    public ThemeChoice Theme { get => _theme; set => Set(ref _theme, value); }
    public ShortcutChoice Shortcut { get => _shortcut; set => Set(ref _shortcut, value); }
    public double FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(Math.Round(value), SmallestFont, LargestFont)); }

    // From 0 (solid) to 100 (clearest glass).
    public double Transparency { get => _transparency; set => Set(ref _transparency, Math.Clamp(value, 0, 100)); }

    // Whether other windows open below the strip instead of behind it. See StripBand.cs.
    public bool KeepSpace { get => _keepSpace; set => Set(ref _keepSpace, value); }
    public bool AlwaysOnTop { get => _alwaysOnTop; set => Set(ref _alwaysOnTop, value); }
    public bool ShowAllFinished { get => _showAllFinished; set => Set(ref _showAllFinished, value); }

    // How many minutes an agent stays in the list after it has ended; 0 removes it at once. Not used while all
    // ended agents are shown (ShowAllFinished).
    public int KeepEndedMinutes { get => _keepEndedMinutes; set => Set(ref _keepEndedMinutes, (int)Math.Clamp(value, 0, LongestKeepEnded)); }
    // Below both of these a process counts as small: it is left out of the list of busy programs, shares a line within
    // its program, or is drawn fainter. In percent of the whole processor, and in MB.
    public double ListCpuPercent
    {
        get => ProcessMeter.LeastCpu;
        set => SetLimit(ProcessMeter.LeastCpu, Math.Clamp(value, SmallestListCpu, LargestListCpu), v => ProcessMeter.LeastCpu = v);
    }
    public int ListMemoryMb
    {
        get => (int)(ProcessMeter.LeastMemory >> 20);
        set => SetLimit(ListMemoryMb, (int)Math.Clamp(value, SmallestListMemory, LargestListMemory), v => ProcessMeter.LeastMemory = (long)v << 20);
    }
    // Whether the process list also shows the use of the graphics processor. While it is off, that is not read at all.
    public bool ShowGpu { get => ProcessMeter.ReadGpu; set => SetLimit(ProcessMeter.ReadGpu, value, v => ProcessMeter.ReadGpu = v); }
    public bool CollapseAfterSwitch { get => _collapseAfterSwitch; set => Set(ref _collapseAfterSwitch, value); }

    // Whether the statistics may ask Claude: to sort the sessions into categories, which sends their titles to Anthropic,
    // and to look up what the models cost. While it is off, sessions are listed by their own names and there is no cost.
    // (The name in the file is the one the setting had at first.)
    [JsonPropertyName("AiCategories")]
    public bool AiAssistance { get => _aiAssistance; set => Set(ref _aiAssistance, value); }

    // The model prices as Claude last read them, and when; empty until the user first asks for the cost.
    public Dictionary<string, Core.ModelPrice>? Prices { get => _prices; set => Set(ref _prices, value); }
    public DateTime? PricesFetched { get => _pricesFetched; set => Set(ref _pricesFetched, value); }

    // Whom the "What ...?" items on a right click ask; "None" hides them.
    [JsonConverter(typeof(AssistantReader))]
    public AssistantChoice Assistant { get => _assistant; set => Set(ref _assistant, Enum.IsDefined(value) ? value : AssistantChoice.Claude); }

    // Always offered for new sessions, next to the folders used last.
    public string DefaultFolder { get => _defaultFolder; set => Set(ref _defaultFolder, value ?? _defaultFolder); }

    // The folder with the user's own apps, for the button that lists only those. Empty: there is no such button.
    public string MyAppsFolder { get => _myAppsFolder; set => Set(ref _myAppsFolder, value ?? ""); }

    // Whether Windows starts the app at sign-in. Kept in Windows' own startup list, not in the settings file.
    [JsonIgnore]
    public bool StartWithWindows
    {
        get => Autostart.IsOn;
        set
        {
            Autostart.Set(value);
            CheckStartWithWindows();
        }
    }

    // Makes the settings panel look again, because the user can also change this in Task Manager.
    public void CheckStartWithWindows() => PropertyChanged?.Invoke(this, new(nameof(StartWithWindows)));

    // Where the user left the strip, in screen pixels; empty until it has been shown.
    public int? StripLeft { get => _stripLeft; set => Set(ref _stripLeft, value); }
    public int? StripTop { get => _stripTop; set => Set(ref _stripTop, value); }

    // How wide the user made the strip, in WPF units (pixels at 100% scaling); empty until the user drags one of its edges.
    public double? StripWidth { get => _stripWidth; set => Set(ref _stripWidth, value); }

    // Where the full window was when it was last moved, collapsed or hidden; empty until then.
    public SavedPlace? WindowPlace { get => _windowPlace; set => Set(ref _windowPlace, value); }

    // Loads the saved choices. Without a readable file the normal settings are used.
    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Current = JsonSerializer.Deserialize<Settings>(ReadPatiently(), Format) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new() { FileIsUnread = true, Problem = $"Your saved settings could not be read, so the normal ones are used. Changing any setting saves a new file. ({FilePath})" };
        }
    }

    // Reads the settings file. Another program, such as a virus scanner, may be using it for a moment, especially right
    // after signing in to Windows. So it is tried up to five times within half a second.
    private static string ReadPatiently()
    {
        for (int attempt = 1; ; attempt++)
            try { return File.ReadAllText(FilePath); }
            catch (Exception e) when (attempt < 5 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
    }

    // WARNING: replaces the app's own settings file. The path is fixed and belongs to this app only, so no other
    // file can be hit. The new text is written next to it first, so a crash halfway cannot damage the old one.
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(this, Format));
            File.Move(FilePath + ".new", FilePath, overwrite: true);
            Problem = null;
            FileIsUnread = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"Your settings could not be saved, so they will be lost when you exit. Check that you can write to {Path.GetDirectoryName(FilePath)}.";
        }
    }

    // The same for a value that is kept by the process list itself.
    private void SetLimit<T>(T old, T value, Action<T> store, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(old, value)) return;
        store(value);
        PropertyChanged?.Invoke(this, new(name));
    }

    // Stores a new value and tells the rest of the app, but only if it really changed.
    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}
