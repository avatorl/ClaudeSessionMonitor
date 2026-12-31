// Follows one conversation log and works out what Claude is doing right now.
// Logs can be tens of megabytes, so only the end is read at first, and after that only newly added lines.
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

public sealed partial class LogTail(string path, bool isSubagentLog, int firstRead = LogTail.NormalFirstRead)
{
    // How many bytes at the end of a log are read at first, and the most that is read in one go after that.
    public const int NormalFirstRead = 1024 * 1024;
    private const int MaxRead = 4 * 1024 * 1024;

    // Tools that were started and have not returned a result yet, oldest first: tool call id -> (tool name, description).
    private readonly OrderedDictionary<string, (string Tool, string Label)> _pending = [];
    private long _offset = -1;      // everything before this position has been handled
    private long _seenLength = -1;  // size of the file at the last look
    private bool _skipPartialLine;
    private string _messageId = "";  // of Claude's latest message

    // A short description of the current step, such as "Bash: Run tests".
    public string Activity { get; private set; } = "";

    // True when the last thing in the log is the user interrupting the work.
    public bool Interrupted { get; private set; }

    // The error or usage limit that ended the work, if that is the last thing that happened.
    public StopError? Error { get; private set; }

    // True while Claude has an open question or a plan waiting for the user's answer.
    public bool AsksUser => _pending.Values.Any(p => p.Tool is "AskUserQuestion" or "ExitPlanMode");

    // The latest use of Chrome in this log, or nothing if there was none.
    public BrowserUse? Browser
    {
        get
        {
            bool running = _pending.Values.Any(p => IsBrowserTool(p.Tool));
            if (_browser != null && _browser.IsRunning != running) _browser = _browser with { IsRunning = running };
            return _browser;
        }
    }
    private BrowserUse? _browser;

    // Reads whatever was added since the last call and updates the properties above. Returns false if there is no log.
    public bool Update()
    {
        // Asking for the size is much cheaper than opening the file, and most logs have not changed since the last look.
        var info = new FileInfo(path);
        if (!info.Exists) return false;
        if (info.Length == _seenLength) return true;

        using var file = ReadOnlyFile.Open(path);
        long length = file.Length;

        // Start near the end the first time, after the file was replaced by a shorter one, or if we fell far behind.
        if (_offset < 0 || length < _offset || length - _offset > MaxRead)
        {
            Reset();
            _offset = Math.Max(0, length - firstRead);
            _skipPartialLine = _offset > 0;
        }

        // Borrow the memory instead of allocating it: this happens every second while Claude works.
        int size = (int)(length - _offset);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            file.Position = _offset;
            int count = file.ReadAtLeast(buffer.AsSpan(0, size), size, throwOnEndOfStream: false);

            // Handle complete lines only. A half-written last line is read again once the file has grown.
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                if (end < 0) break;
                if (_skipPartialLine) _skipPartialLine = false;
                else ReadLine(buffer.AsMemory(start, end - start));
                start = end + 1;
            }
            _offset += start;
            _seenLength = length;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return true;
    }

    // Forgets everything learned so far.
    private void Reset()
    {
        _pending.Clear();
        Activity = "";
        Interrupted = false;
        Error = null;
        _browser = null;
    }

    // Interprets one log line. Lines that are not conversation messages, or cannot be understood, are ignored.
    private void ReadLine(ReadOnlyMemory<byte> line)
    {
        // Request records are large and say nothing about the current step, so they are skipped without parsing.
        if (line.Span.StartsWith("{\"type\":\"api-request\""u8)) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            string type = root.Text("type");
            if (type is not ("assistant" or "user")) return;
            if (!isSubagentLog && root.Flag("isSidechain")) return;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
            if (!message.TryGetProperty("content", out var content)) return;

            if (type == "assistant") ReadAssistant(root, message, content);
            else ReadUser(root, content);
        }
        // Not a line this app understands, or one with an impossible value; the next one may be fine.
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { }
    }

    // Claude's own message: remember any tools it starts, or note that it is writing or done.
    private void ReadAssistant(JsonElement root, JsonElement message, JsonElement content)
    {
        Interrupted = false;
        // Claude Code writes errors as if they were Claude's message, but marks them. Any later message clears the error.
        Error = root.Flag("isApiErrorMessage") ? ReadError(root, content) : null;
        if (Error != null)
        {
            _pending.Clear();
            Activity = "";
            return;
        }
        if (content.ValueKind != JsonValueKind.Array) return;
        // Claude only starts a new message once all tools of the previous one have returned. Tools still open then were cut
        // off, for example because the terminal was closed during a question, and will never return. One message can be
        // spread over several lines, which all carry its id.
        string messageId = message.Text("id");
        if (messageId != "" && messageId != _messageId) _pending.Clear();
        _messageId = messageId;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            switch (block.Text("type"))
            {
                case "tool_use":
                    string id = block.Text("id"), tool = block.Text("name");
                    _pending.TryAdd(id, (tool, Describe(tool, block)));
                    if (IsBrowserTool(tool)) NoteBrowserStep(root, block);
                    break;
                case "text":
                    Activity = "Writing a reply";
                    break;
                case "thinking":
                    Activity = "Thinking";
                    break;
            }
        }
        // "end_turn" is Claude's marker for "I have finished answering".
        if (message.Text("stop_reason") == "end_turn")
        {
            _pending.Clear();
            Activity = "";
        }
        ShowPending();
    }

    // Input to Claude: either results of tools it started, or a new message or interruption from the user.
    private void ReadUser(JsonElement root, JsonElement content)
    {
        Interrupted = false;
        Error = null;
        if (content.ValueKind == JsonValueKind.String) NoteText(content.TextValue());
        else if (content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object) continue;
                if (block.Text("type") == "tool_result")
                {
                    if (_pending.Remove(block.Text("tool_use_id"), out var call) && IsBrowserTool(call.Tool)) NoteBrowserResult(root, block);
                }
                else if (block.Text("type") == "text") NoteText(block.Text("text"));
            }
        if (!Interrupted) Activity = "Thinking";
        ShowPending();
    }

    // The tools of the browser extension Claude in Chrome all have names that begin like this.
    private static bool IsBrowserTool(string tool) => tool.StartsWith("mcp__claude-in-chrome__", StringComparison.Ordinal);

    // Claude starts a step in Chrome. Most steps name the tab; a series of steps ("actions") names it in each of them.
    private void NoteBrowserStep(JsonElement root, JsonElement block)
    {
        long tab = 0;
        if (block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object)
        {
            tab = input.Number("tabId");
            if (tab == 0 && input.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
                foreach (var action in actions.EnumerateArray())
                    if (action.ValueKind == JsonValueKind.Object && action.TryGetProperty("input", out var step) && step.Number("tabId") is > 0 and var named) tab = named;
        }
        var known = _browser ?? BrowserUse.None;
        _browser = known with { AtUtc = TimeOf(root), TabId = tab != 0 ? tab : known.TabId };
    }

    // Chrome answered. With most answers comes a list of the tabs that Claude has there, with their numbers and titles:
    //   Tab Context:
    //   - Executed on tabId: 12
    //   - Available tabs:
    //     • tabId 12: "Title of the page" (https://...)
    // Only a text that begins like this counts, because other answers hold the text of web pages, which can say anything.
    private void NoteBrowserResult(JsonElement root, JsonElement block)
    {
        var use = (_browser ?? BrowserUse.None) with { AtUtc = TimeOf(root) };
        if (block.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var part in content.EnumerateArray())
            {
                string text = part.Text("text").TrimStart();
                if (text.StartsWith("{\"availableTabs\"", StringComparison.Ordinal) && GroupNumber().Match(text) is { Success: true } group
                    && long.TryParse(group.Groups[1].Value, out long number)) use = use with { GroupNumber = number };
                if (!text.StartsWith("Tab Context:", StringComparison.Ordinal)) continue;
                var tabs = new Dictionary<long, string>();
                foreach (Match tab in TabLine().Matches(text))
                    if (long.TryParse(tab.Groups[1].Value, out long id)) tabs[id] = tab.Groups[2].Value.Trim();
                use = use with { Tabs = tabs };
                if (TabUsed().Match(text) is { Success: true } used && long.TryParse(used.Groups[1].Value, out long at)) use = use with { TabId = at };
            }
        _browser = use;
    }

    // The patterns for the lines described above.
    [GeneratedRegex(@"^\s*• tabId (\d+): ""(.*)"" \(", RegexOptions.Multiline)] private static partial Regex TabLine();
    [GeneratedRegex(@"^- Executed on tabId: (\d+)", RegexOptions.Multiline)] private static partial Regex TabUsed();
    [GeneratedRegex(@"""tabGroupId"":\s*(\d+)", RegexOptions.RightToLeft)] private static partial Regex GroupNumber();

    // When a line was written. One without a time counts as written now.
    private static DateTime TimeOf(JsonElement root) =>
        DateTimeOffset.TryParse(root.Text("timestamp"), out var time) ? time.UtcDateTime : DateTime.UtcNow;

    // Turns a recorded error into a short title and plain advice.
    private static StopError ReadError(JsonElement root, JsonElement content)
    {
        var at = TimeOf(root);
        string kind = root.Text("error");

        // A usage limit of the Claude plan. The record says which one, and when it ends (in seconds since 1970).
        if (kind == "rate_limit" && root.TryGetProperty("quotaLimits", out var quota) && quota.ValueKind == JsonValueKind.Object)
        {
            string limit = quota.Text("rateLimitType") switch
            {
                "five_hour" => "5-hour limit",
                "seven_day" => "Weekly limit",
                var other when other.StartsWith("seven_day", StringComparison.Ordinal) => "Weekly model limit",
                _ => "Usage limit",
            };
            long resets = quota.Number("resetsAt");
            // A time beyond the year 9999 can't be real, and the calendar functions refuse it.
            return new(limit, "", at, resets is > 0 and < 253_402_300_800 ? DateTimeOffset.FromUnixTimeSeconds(resets).UtcDateTime : null);
        }

        if (kind == "authentication_failed") return new("Login expired", "Run /login in this session", at, null);
        if (kind == "rate_limit") return new("Too many requests", "Wait a moment, then tell Claude to continue", at, null);
        // Numbers from 500 up mean the problem is on the server's side.
        if (root.Number("apiErrorStatus") >= 500) return new("Claude's server had a problem", "Tell Claude to continue, or try again later", at, null);

        // Anything else: Claude Code's own explanation is the best one available.
        string text = content.ValueKind == JsonValueKind.String ? content.TextValue()
            : content.ValueKind == JsonValueKind.Array
                ? string.Join(" ", content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object).Select(b => b.Text("text"))) : "";
        return new("Stopped by an error", text != "" ? Shorten(text) : "Look in the session for details", at, null);
    }

    // Claude Code writes this fixed phrase into the log when the user presses Esc.
    private void NoteText(string text)
    {
        if (!text.StartsWith("[Request interrupted", StringComparison.Ordinal)) return;
        Interrupted = true;
        _pending.Clear();
        Activity = "";
    }

    // A tool that is still running is the best description of the current step; the newest one wins.
    private void ShowPending()
    {
        if (_pending.Count == 0) return;
        string label = _pending.GetAt(_pending.Count - 1).Value.Label;
        Activity = _pending.Count == 1 ? label : $"{label} (+{_pending.Count - 1} more)";
    }

    // Turns a tool call into a short label, using the most readable detail the call contains.
    private static string Describe(string tool, JsonElement block)
    {
        if (tool == "AskUserQuestion") return "Asking you a question";
        if (tool == "ExitPlanMode") return "Waiting for you to approve a plan";
        // The names of these tools are long and technical, and most steps take only a moment.
        if (IsBrowserTool(tool)) return "Working in Chrome";
        string detail = "";
        if (block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object)
            foreach (string key in (string[])["description", "file_path", "command", "pattern", "query", "url", "skill"])
            {
                detail = input.Text(key);
                if (detail == "") continue;
                if (key == "file_path") detail = Path.GetFileName(detail);
                break;
            }
        return detail == "" ? tool : $"{tool}: {Shorten(detail)}";
    }

    // Puts text on one line and limits its length.
    private static string Shorten(string text)
    {
        const int longest = 120;
        string line = (text.Length > 200 ? text[..200] : text).ReplaceLineEndings(" ").Trim();
        if (line.Length <= longest) return line;
        // Some symbols, such as emoji, take two places; don't cut one in half.
        int cut = char.IsHighSurrogate(line[longest - 2]) ? longest - 2 : longest - 1;
        return line[..cut] + "…";
    }
}
