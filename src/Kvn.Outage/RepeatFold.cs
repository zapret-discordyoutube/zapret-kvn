using System.Text.RegularExpressions;
namespace Kvn.Outage;

/// The same complaint of a core, again and again, is ONE event for a person (owner 2026-12-22: «не сыпать бесконечно»). The outage of that night wrote up to 2700 lines a minute and pushed everything else out of the journal and of its files. The first
/// lines of a kind pass, the rest of the minute is counted and told in one line. Two lines are of one kind when they differ only in connection numbers, times, names and addresses. Only complaints: any other line passes untouched.
public sealed partial class RepeatFold
{
    public const int PassPerWindow = 3; public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    public sealed record Summary(string Level, string Source, string Text);
    sealed class Seen { public DateTime Since; public int Passed, Held; public string Level = "", Source = "", Last = ""; }
    readonly Dictionary<string, Seen> _kinds = new(StringComparer.Ordinal); readonly object _gate = new(); DateTime _nextSweep = DateTime.MaxValue;

    [GeneratedRegex(@"[\p{L}\p{N}_-]*[.:\p{N}][\p{L}\p{N}_.:-]*")] private static partial Regex Varying();
    /// naive is Chromium and writes its errors at the level of its own prefix («:ERROR:net…»), which the journal shows as an ordinary line.
    public static bool Complaint(string level, string text) => level is "ERROR" or "WARN" || text.Contains(":ERROR:", StringComparison.Ordinal) || text.Contains(":WARNING:", StringComparison.Ordinal);
    public static string Kind(string source, string text) => source + "|" + Varying().Replace(text.Length > 400 ? text[..400] : text, "#");

    /// Whether the line is written; `over` = the counts of the kinds whose minute has ended.
    public bool Pass(string level, string source, string text, DateTime now, out IReadOnlyList<Summary> over)
    {
        lock (_gate)
        {
            over = Sweep(now); if (!Complaint(level, text)) return true; var key = Kind(source, text);
            if (!_kinds.TryGetValue(key, out var seen)) { _kinds[key] = seen = new Seen { Since = now, Level = level, Source = source }; if (now + Window < _nextSweep) _nextSweep = now + Window; }
            if (seen.Passed < PassPerWindow) { seen.Passed++; return true; }
            seen.Held++; seen.Last = text; return false;
        }
    }

    IReadOnlyList<Summary> Sweep(DateTime now)
    {
        if (now < _nextSweep) return Array.Empty<Summary>(); var told = new List<Summary>(); _nextSweep = DateTime.MaxValue;
        foreach (var (key, s) in _kinds.ToList())
        {
            if (now - s.Since >= Window)
            {
                if (s.Held == 0) { _kinds.Remove(key); continue; }
                told.Add(new(s.Level, s.Source, $"ещё {s.Held} таких же за минуту: {s.Last}")); s.Since = now; s.Held = 0;   // still going on: the next minute is only counted
            }
            if (s.Since + Window < _nextSweep) _nextSweep = s.Since + Window;
        }
        return told;
    }
}
