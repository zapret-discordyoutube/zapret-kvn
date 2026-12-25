using System.Collections.ObjectModel;
using Kvn.Core;
namespace Kvn.Core;

/// How long a notification lives and how many show at once (port of the pure part of `ui/notifications.py`): the time depends on the level and on the length of the text (there is time to read), the count stops while
/// the mouse is over a notification or the window is not active, the same notification is not stacked (the one on screen is prolonged), at most `MaxVisible` are on screen, the oldest go first.
public static class ToastPolicy
{
    public const int LongMinMs = 12_000, MaxMs = 30_000, LeaveGraceMs = 2_500, MaxVisible = 4, TickMs = 200, NoticeMs = 1_000, PerCharMs = 65, FadeMs = 220;
    public static readonly string[] Levels = { "info", "success", "warning", "error" };
    static readonly Dictionary<string, int> MinMs = new() { ["success"] = 3_000, ["info"] = 4_000, ["warning"] = 6_000, ["error"] = 8_000 };
    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string> { ["info"] = "Инфо", ["success"] = "Готово", ["warning"] = "Внимание", ["error"] = "Ошибка" };

    /// `"warning-long"` -> (`warning`, long). An unknown level is `info`.
    public static (string Name, bool Long) Parse(string? raw)
    {
        var text = (raw ?? "").Trim().ToLowerInvariant(); bool isLong = text.EndsWith("-long", StringComparison.Ordinal); if (isLong) text = text[..^5];
        return (Levels.Contains(text) ? text : "info", isLong);
    }

    static int Chars(string? s) => (s ?? "").EnumerateRunes().Count();

    /// How long a notification is visible while it counts (the pauses under the mouse are not in it).
    public static int DisplayDurationMs(string level, string title, string message, int minMs = 0)
    {
        var (name, isLong) = Parse(level); int reading = NoticeMs + (Chars(title) + Chars(message)) * PerCharMs;
        int floor = Math.Max(Math.Max(MinMs[name], isLong ? LongMinMs : 0), minMs);
        return Math.Min(Math.Max(reading, floor), Math.Max(MaxMs, minMs));
    }
}

/// One notification on screen.
public sealed class ToastItem : Obs
{
    int? _remaining; bool _closing, _hovered; internal int ClosingFor;
    public ToastItem(string level, string title, string message, int? durationMs, string actionText = "", Action? action = null, string key = "") { Key = key; Level = level; Title = title; Message = message; _remaining = durationMs; ActionText = actionText; Action = action; ActionCmd = new Cmd(() => { var a = Action; Action = null; a?.Invoke(); Dismiss(); }); CloseCmd = new Cmd(Dismiss); }
    /// Notifications of one story share a key: the newer one takes the place of the older (`ToastQueue.Show`).
    public string Key { get; }
    public string Level { get; } public string Title { get; } public string Message { get; } public string ActionText { get; } public Action? Action { get; private set; }
    public bool HasAction => ActionText.Length > 0;
    /// The icon of the level (Segoe Fluent Icons).
    public string Glyph => Level switch { "success" => "\uE73E", "warning" => "\uE7BA", "error" => "\uEA39", _ => "\uE946" };
    public string FullText => Title.Length > 0 && Level != "info" ? Title + ": " + Message : Message;
    public Cmd ActionCmd { get; }
    /// The cross of the notification: closes it and does nothing else.
    public Cmd CloseCmd { get; }
    /// Level word for the icon and the colour (the UI maps it).
    public string Kind => Level;
    public int? RemainingMs => _remaining;
    /// A sticky notification (progress) lives until its owner closes it.
    public bool Sticky => _remaining is null;
    public bool Closing { get => _closing; private set { if (Set(ref _closing, value)) Raise(nameof(Opacity)); } }
    public double Opacity => _closing ? 0 : 1;
    public bool Hovered => _hovered;
    /// Counting: it has a time, is not going away, the mouse is not over it and the window is active.
    public bool Counting(bool windowActive) => _remaining is not null && !_closing && !_hovered && windowActive;
    public void ExpireIn(int ms) { _remaining = Math.Max(0, ms); Closing = false; }
    /// Prolongs to `ms` when less is left (the same notification again).
    public void Extend(int ms) { if (_remaining is null) return; ExpireIn(Math.Max(_remaining.Value, ms)); }
    public void Dismiss() { if (_closing) return; Closing = true; ClosingFor = 0; }
    public void PointerEntered()
    {
        _hovered = true;
        // The mouse caught a notification that was already fading: bring it back.
        if (_closing && _remaining is not null) { Closing = false; _remaining = Math.Max(_remaining.Value, ToastPolicy.LeaveGraceMs); }
    }
    public void PointerLeft() { _hovered = false; if (_remaining is not null && !_closing) _remaining = Math.Max(_remaining.Value, ToastPolicy.LeaveGraceMs); }
    internal void Tick(int elapsedMs, bool windowActive)
    {
        if (_closing) { ClosingFor += elapsedMs; return; }
        if (!Counting(windowActive)) return;
        _remaining -= elapsedMs; if (_remaining <= 0) { _remaining = 0; Dismiss(); }
    }
}

/// The notifications of one window: duplicates, the limit, the times.
public sealed class ToastQueue
{
    public ObservableCollection<ToastItem> Items { get; } = new();

    public ToastItem Show(string level, string message, string? title = null, int minMs = 0, bool sticky = false, string actionText = "", Action? action = null, string key = "")
    {
        var (name, _) = ToastPolicy.Parse(level); title = title is null ? ToastPolicy.Titles[name] : title; message ??= "";
        int? duration = sticky ? null : ToastPolicy.DisplayDurationMs(level, title, message, minMs);
        if (!sticky) { var existing = Items.FirstOrDefault(t => !t.Closing && t.Level == name && t.Title == title && t.Message == message); if (existing is not null) { existing.Extend(duration!.Value); return existing; } }
        var item = new ToastItem(name, title, message, duration, actionText, action, key);
        // one failure is one notification whose words change: four that contradicted each other stood side by side (owner 2026-12-25)
        if (key.Length > 0 && Items.FirstOrDefault(t => t.Key == key) is { } told) { Items[Items.IndexOf(told)] = item; return item; }
        Trim(ToastPolicy.MaxVisible - 1); Items.Add(item); return item;
    }

    /// The sticky ones (progress) are not pushed out: their owner closes them.
    void Trim(int keep)
    {
        var active = Items.Where(t => !t.Closing).ToList(); var removable = active.Where(t => !t.Sticky).ToList();
        while (active.Count > keep && removable.Count > 0) { var oldest = removable[0]; removable.RemoveAt(0); active.Remove(oldest); oldest.Dismiss(); }
    }

    /// Time passes (every `TickMs`): the counts go down while they count, and the faded ones leave.
    public void Tick(int elapsedMs, bool windowActive)
    {
        foreach (var t in Items.ToList()) { t.Tick(elapsedMs, windowActive); if (t.Closing && t.ClosingFor >= ToastPolicy.FadeMs) Items.Remove(t); }
    }
}
