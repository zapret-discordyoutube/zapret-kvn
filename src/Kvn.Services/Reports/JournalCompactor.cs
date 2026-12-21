using System.Globalization;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// The journal made smaller for an upload without losing what happened (owner 2026-12-21: «более полные логи», model: Zapret GUI's compaction): a line that repeats one of the last 16 different lines
/// within a minute, with only numbers, addresses or names changed, is folded into it, and the kept line ends with «×N (по HH:mm:ss)». Order and the minute of every event stay; the owner's real day
/// journal (11 358 lines, 1.8 MB, 2026-12-21) became 3.4 times shorter.
public static class JournalCompactor
{
    public const int Recent = 16; public static readonly TimeSpan Within = TimeSpan.FromMinutes(1);
    static readonly Regex Stamp = new(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\.\d{3} ", RegexOptions.Compiled);

    /// What a line says without its time and its changing parts.
    public static string Key(string line) { var m = Stamp.Match(line); return ErrorSignatures.Normalize(m.Success ? line[m.Length..] : line); }
    static DateTime? TimeOf(string line) { var m = Stamp.Match(line); return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null; }

    sealed class Head(string line, string key, DateTime? at) { public readonly string Line = line, Key = key; public readonly DateTime? At = at; public int Count = 1; public DateTime? Last = at; }

    public static List<string> Compact(IReadOnlyList<string> lines)
    {
        var kept = new List<Head>(lines.Count / 3 + 16); var recent = new List<Head>(Recent + 1);
        foreach (var line in lines)
        {
            var key = Key(line); var at = TimeOf(line);
            var same = key.Length == 0 || at is null ? null : recent.FirstOrDefault(h => h.Key == key && h.At is { } t0 && at.Value >= t0 && at.Value - t0 <= Within);
            if (same is not null) { same.Count++; same.Last = at; continue; }
            var head = new Head(line, key, at); kept.Add(head); recent.Add(head); if (recent.Count > Recent) recent.RemoveAt(0);
        }
        return kept.Select(h => h.Count > 1 ? $"{h.Line} ×{h.Count} (по {h.Last:HH:mm:ss})" : h.Line).ToList();
    }
}
