using System.Text.Json;
namespace Kvn.Services;

/// How a break of the line ended, as the person reads it. `OwnNetwork` only with a proof: the system said there is no network, or nothing past the VPN answered either (owner's rule: nobody is blamed without one).
public enum BreakEnd { Unknown, CameBack, OtherServer, OwnNetwork, Reconnected, SwitchedOff }

/// One break: when it began, how long it was, on which server, how it ended and where the program went.
public sealed record LineBreak(DateTime At, double Seconds, string ServerId, string Server, BreakEnd End, string To = "");

/// One day of the chart «Обрывы по дням».
public sealed record BreakDay(DateTime Day, int Count);

/// `By`: whose the short pauses were, by the stored server; the days before 1.1.2 do not say it.
public sealed record DayPauses(string Day, int Short, double WatchedSec, Dictionary<string, int>? By = null);

/// The person's own history of breaks (owner 2026-12-31, the pictures approved at 21:28): thirty days, on this device only. Breaks of five seconds and more are kept one by one, those of two to five seconds as a number of the day. The program tells only what it saw itself; a break the
/// core has not told and the program noticed (a server left, no network) is put in by the program, and the two are one when they overlap. The same rules as Android `BreakHistory`. Thread-safe.
public sealed class BreakHistory
{
    public const int Days = 30, Most = 2000; public const double ListedFrom = 5, JoinSeconds = 3;
    sealed class Stored { public int V { get; set; } = 1; public List<LineBreak> Breaks { get; set; } = new(); public List<DayPauses> ByDay { get; set; } = new(); }
    readonly object _gate = new(); readonly string _path; Stored _data = new(); public event Action? Changed;
    public BreakHistory(string path) { _path = path; try { if (File.Exists(path)) _data = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) ?? new(); } catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _data = new(); } }

    /// Puts a break in; one that overlaps a known break of the same server makes it longer and keeps the better known end.
    public void Add(LineBreak one)
    {
        if (one.Seconds < ListedFrom) return;
        lock (_gate)
        {
            DateTime End(LineBreak b) => b.At.AddSeconds(b.Seconds); int at = _data.Breaks.FindLastIndex(b => b.ServerId == one.ServerId && one.At <= End(b).AddSeconds(JoinSeconds) && b.At <= End(one).AddSeconds(JoinSeconds));
            if (at >= 0)
            {
                var was = _data.Breaks[at]; var from = was.At < one.At ? was.At : one.At; var to = End(was) > End(one) ? End(was) : End(one); var known = Weight(one.End) >= Weight(was.End) ? one : was;
                _data.Breaks[at] = was with { At = from, Seconds = (to - from).TotalSeconds, End = known.End, To = known.To };
            }
            else { int before = _data.Breaks.FindLastIndex(b => b.At <= one.At); _data.Breaks.Insert(before + 1, one); }
            Trim(one.At); Save();
        }
        Changed?.Invoke();
    }
    /// What says more about the end: leaving for another server or a missing network over «it came back», everything over «unknown».
    static int Weight(BreakEnd e) => e switch { BreakEnd.Unknown => 0, BreakEnd.CameBack => 1, _ => 2 };

    /// The short pauses and the seconds something was sent in, by the day of the person.
    public void AddDay(DateTime now, int shortPauses, double watchedSec, string serverId)
    {
        if (shortPauses <= 0 && watchedSec <= 0) return;
        lock (_gate)
        {
            var day = now.ToString("yyyy-MM-dd"); int at = _data.ByDay.FindIndex(d => d.Day == day); if (at < 0) { at = _data.ByDay.Count; _data.ByDay.Add(new(day, 0, 0)); }
            var was = _data.ByDay[at]; var by = new Dictionary<string, int>(was.By ?? new()); if (shortPauses > 0) by[serverId] = by.GetValueOrDefault(serverId) + shortPauses; _data.ByDay[at] = new(day, was.Short + shortPauses, was.WatchedSec + watchedSec, by);
            Trim(now); Save();
        }
        if (shortPauses > 0) Changed?.Invoke();
    }

    void Trim(DateTime now)
    {
        var first = now.Date.AddDays(1 - Days); _data.Breaks.RemoveAll(b => b.At < first); if (_data.Breaks.Count > Most) _data.Breaks.RemoveRange(0, _data.Breaks.Count - Most); var day = first.ToString("yyyy-MM-dd"); _data.ByDay.RemoveAll(d => string.CompareOrdinal(d.Day, day) < 0);
    }
    void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(_path)!); var next = _path + ".tmp"; File.WriteAllText(next, JsonSerializer.Serialize(_data)); File.Move(next, _path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Newest first.
    public IReadOnlyList<LineBreak> Since(DateTime from, string? serverId = null) { lock (_gate) return _data.Breaks.Where(b => b.At >= from && (serverId is null || b.ServerId == serverId)).Reverse().ToList(); }
    public int ShortSince(DateTime from) { var day = from.ToString("yyyy-MM-dd"); lock (_gate) return _data.ByDay.Where(d => string.CompareOrdinal(d.Day, day) >= 0).Sum(d => d.Short); }
    /// The short pauses of one line; null = some day does not say whose they were.
    public int? ShortOf(DateTime from, string serverId)
    {
        var day = from.ToString("yyyy-MM-dd");
        lock (_gate) { var told = _data.ByDay.Where(d => string.CompareOrdinal(d.Day, day) >= 0).ToList(); return told.Any(d => d.Short != (d.By?.Values.Sum() ?? 0)) ? null : told.Sum(d => d.By?.GetValueOrDefault(serverId) ?? 0); }
    }
}
