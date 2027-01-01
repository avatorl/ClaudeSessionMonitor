// The user's choices, and the small file they are kept in.
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

// The colours of the app. "Automatic" follows Windows.
public enum ThemeChoice { Automatic, Dark, Light }

// The pairs of keyboard shortcuts offered: one key shows or collapses the window, the other goes to a waiting session.
// Ctrl+Alt+letter is avoided on purpose: on many keyboards it types accented letters.
public enum ShortcutChoice { CtrlAltHome, CtrlShiftF12, Off }

// Where the full window was, in screen pixels. For a maximized window this is the place it goes back to.
public sealed record SavedPlace(int Left, int Top, int Width, int Height, bool Maximized);

// All settings. The settings page changes them directly, and "PropertyChanged" tells the rest of the app about it.
public sealed class Settings : INotifyPropertyChanged
{
    // The limits of the sliders in the settings panel; MainWindow.xaml uses them too. The sliders only accept numbers of the
    // type "double", also for whole minutes.
    // 20 is the largest text with which nothing is cut off or overlaps, also in the smallest window (measured in every view).
    public const double SmallestFont = 12, LargestFont = 20, NormalFont = 16, LongestKeepEnded = 60;
    public const double SmallestListCpu = 0.5, LargestListCpu = 20, SmallestListMemory = 10, LargestListMemory = 2000;

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly string FilePath = Path.Combine(Product.Folder, "settings.json");

    public static Settings Current { get; private set; } = new();

    // A plain-language message if the settings could not be loaded or saved.
    [JsonIgnore] public string? Problem { get; private set; }

    // True while the settings file can't be opened. It is then never replaced.
    [JsonIgnore] public bool FileIsBusy { get; private set; }
    // True while the user's own choices may still be in the file but are not known here: it is busy, or damaged and not
    // replaced yet.
    [JsonIgnore] public bool FileIsUnread => FileIsBusy || _damaged;
    // True while the last try to save did not work.
    [JsonIgnore] public bool IsUnsaved { get; private set; }
    private bool _damaged;
    // The settings that changed since the file was read.
    private readonly HashSet<string> _changed = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    private ThemeChoice _theme;
    private ShortcutChoice _shortcut;
    private double _fontSize = NormalFont, _transparency = 45;
    private int _keepEndedMinutes = 10;
    private bool _keepSpace, _alwaysOnTop, _showAllFinished, _collapseAfterSwitch;
    private AssistantChoice _assistant;
    private string _defaultFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string _myAppsFolder = "";
    private bool _aiAssistance, _switchSkills;
    private string _categoryHints = "";
    private string _authorName = "";
    private Dictionary<string, ModelPrice>? _prices;
    private DateTime? _pricesFetched;
    private int? _stripLeft, _stripTop;
    private double? _stripWidth;
    private SavedPlace? _windowPlace;
    private double? _narrowWidth;

    public ThemeChoice Theme { get => _theme; set => Set(ref _theme, value); }
    public ShortcutChoice Shortcut { get => _shortcut; set => Set(ref _shortcut, value); }
    public double FontSize { get => _fontSize; set => Set(ref _fontSize, Math.Clamp(Math.Round(value), SmallestFont, LargestFont)); }

    // From 0 (solid) to 100 (clearest glass).
    public double Transparency { get => _transparency; set => Set(ref _transparency, Math.Clamp(value, 0, 100)); }

    // Whether other windows open below the strip instead of behind it. See StripBand.cs.
    public bool KeepSpace { get => _keepSpace; set => Set(ref _keepSpace, value); }

    // Whether the strip and its band stay away until the user wants them back. Switched in the menu of the icon next to the clock.
    public bool HideStrip { get => _hideStrip; set => Set(ref _hideStrip, value); }
    private bool _hideStrip;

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

    // Whether the skills view has switches. They change Claude Code's own settings file, so they are off until the user wants them.
    public bool SwitchSkills { get => _switchSkills; set => Set(ref _switchSkills, value); }

    // The user's name as an author. The extensions with this author in their metadata are shown as "Created by me". Empty unless written.
    public string AuthorName { get => _authorName; set => Set(ref _authorName, value ?? ""); }

    // The user's own wishes for the session categories, sent to Claude along with the titles. Empty unless written.
    public string CategoryHints { get => _categoryHints; set => Set(ref _categoryHints, value ?? ""); }

    // The model prices as Claude last read them, and when; empty until the user first asks for the cost.
    public Dictionary<string, ModelPrice>? Prices { get => _prices; set => Set(ref _prices, value); }
    public DateTime? PricesFetched { get => _pricesFetched; set => Set(ref _pricesFetched, value); }

    // Whom the "What ...?" items on a right click ask; "None" hides them.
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

    // How wide the full window was when the plus above the process list widened it, in WPF units. The minus goes back to it.
    public double? NarrowWidth { get => _narrowWidth; set => Set(ref _narrowWidth, value); }

    // Loads the saved choices. Without a readable file the normal settings are used.
    public static void Load() => Current.Read(attempts: 5);

    // Reads the file into these settings, each by itself: one that this version does not know, for example a theme of a later
    // version, only becomes the normal one and takes no other along. Returns whether the file could be opened. If not, call
    // this again later: what the user changed meanwhile stays, and the rest is taken over from the file.
    public bool Read(int attempts = 1)
    {
        string? text;
        try { text = OwnFile.Read(FilePath, attempts); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            FileIsBusy = true;
            // Once a change waits to be saved, that is what the user should know.
            if (!IsUnsaved) Problem = $"Your saved settings can't be read right now, because another program is using the file or Windows does not allow it. The normal settings are used until then. The app keeps trying. ({FilePath})";
            return false;
        }
        FileIsBusy = false;
        Problem = null;
        try
        {
            // The places that the app itself noted meanwhile don't count as the user's choice.
            if (text != null) OwnFile.Fill(this, text, Format, skip: name => _changed.Contains(name) && !IsPlace(name));
        }
        catch (JsonException)
        {
            _damaged = true;
            Problem = $"The file with your settings is damaged, so the normal ones are used. When you change a setting, the damaged file is first copied to {Path.GetFileName(FilePath)}.damaged. ({FilePath})";
        }
        _changed.Clear();
        return true;
    }

    // Whether a setting only says where a window is, which the app also notes by itself.
    public static bool IsPlace(string? name) => name is nameof(StripLeft) or nameof(StripTop) or nameof(StripWidth) or nameof(WindowPlace) or nameof(NarrowWidth);

    // WARNING: replaces the app's own settings file. The path is fixed and belongs to this app only, so no other file can be
    // hit. It is only done once the old file has been read, or has been copied because it is damaged.
    public void Save()
    {
        IsUnsaved = true;
        if (FileIsBusy && !Read(attempts: 5))
        {
            Problem = $"Your change is not saved yet, because another program is using the settings file or Windows does not allow opening it. The app keeps trying. ({FilePath})";
            return;
        }
        try
        {
            if (_damaged) OwnFile.KeepDamaged(FilePath);
            OwnFile.Write(FilePath, JsonSerializer.Serialize(this, Format));
            Problem = null;
            _damaged = IsUnsaved = false;
            _changed.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"Your settings could not be saved, so they will be lost when you exit. Check that you can write to {Path.GetDirectoryName(FilePath)}. (Details: {e.Message})";
        }
    }

    // The same for a value that is kept by the process list itself.
    private void SetLimit<T>(T old, T value, Action<T> store, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(old, value)) return;
        store(value);
        _changed.Add(name);
        PropertyChanged?.Invoke(this, new(name));
    }

    // Stores a new value and tells the rest of the app, but only if it really changed.
    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        _changed.Add(name);
        PropertyChanged?.Invoke(this, new(name));
    }
}
