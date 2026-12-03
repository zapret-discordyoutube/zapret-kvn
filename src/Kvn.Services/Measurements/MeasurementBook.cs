using System.Text.Json;
namespace Kvn.Services.Measurements;

public static class MeasureKind { public const string Ping = "ping", Speed = "speed", ToServer = "toserver", Session = "session"; }

/// One measurement of one server. `Value`: ms for ping and to-server, Mbit/s for speed, seconds for a session; `Ok` false means the check got no answer (a ping that timed out, a speed test that carried nothing).
/// `Route`: `direct`, `tunnel` (checked from inside the live tunnel) or `self` (the connected server measured through its own connection). `Note`: for a session, why it ended (`user`, `switched`, `lost`, `exit`).
public sealed record Sample(long T, string Kind, double Value, bool Ok, string Route = "", string Note = "");
/// Old samples merged into one record per server, kind and day (nothing is dropped silently: the day keeps how many there were, how many answered, and the smallest, median and largest value).
public sealed record DayAggregate(string Day, string Kind, int N, int OkN, double Min, double Median, double Max);
public sealed class ServerLog { public List<Sample> Raw { get; set; } = new(); public List<DayAggregate> Days { get; set; } = new(); }

/// Everything measured about every server, kept between runs and shown on the server's page (owner 2026-11-30: «all the statistics in the table so that the person does not search again, and all measurements in the server details», history and charts).
/// Raw samples stay for `RawDays`; older ones are merged into daily aggregates and kept for good. It also enforces the hour limit: a server's ping and speed are measured at most once an hour unless the person asks for that one server (`Due`).
public sealed class MeasurementBook(string? path = null, Func<DateTime>? clock = null)
{
    public const int RawDays = 14; public static readonly TimeSpan MinGap = TimeSpan.FromHours(1);
    readonly object _gate = new(); Dictionary<string, ServerLog> _logs = new(); bool _dirty; readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);
    static long Unix(DateTime t) => new DateTimeOffset(t.ToUniversalTime()).ToUnixTimeSeconds();
    public long NowUnix => Unix(_clock());

    public void Load()
    {
        if (path is null || !File.Exists(path)) return;
        try { var loaded = JsonSerializer.Deserialize<Dictionary<string, ServerLog>>(File.ReadAllText(path)); lock (_gate) _logs = loaded ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }
    /// Writes the book when something changed (the app calls it on a timer and at the exit).
    public void Save()
    {
        if (path is null) return; string json;
        lock (_gate) { if (!_dirty) return; _dirty = false; json = JsonSerializer.Serialize(_logs); }
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, json); File.Move(tmp, path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lock (_gate) _dirty = true; }
    }

    public void Add(string id, Sample s) { lock (_gate) { if (!_logs.TryGetValue(id, out var log)) _logs[id] = log = new(); log.Raw.Add(s); _dirty = true; } }
    public void Add(string id, string kind, double value, bool ok, string route = "", string note = "") => Add(id, new Sample(NowUnix, kind, value, ok, route, note));

    /// The newest raw sample of a kind, or null.
    /// The newest answer that was a real one (`Ok`), whatever came after it.
    public Sample? LastGood(string id, string kind) { lock (_gate) return _logs.TryGetValue(id, out var l) ? l.Raw.LastOrDefault(s => s.Kind == kind && s.Ok) : null; }
    public Sample? Last(string id, string kind) { lock (_gate) return _logs.TryGetValue(id, out var l) ? l.Raw.LastOrDefault(s => s.Kind == kind) : null; }
    public IReadOnlyList<Sample> History(string id, string kind, long since = 0) { lock (_gate) return _logs.TryGetValue(id, out var l) ? l.Raw.Where(s => s.Kind == kind && s.T >= since).ToList() : new List<Sample>(); }
    public IReadOnlyList<DayAggregate> Days(string id, string kind) { lock (_gate) return _logs.TryGetValue(id, out var l) ? l.Days.Where(d => d.Kind == kind).OrderBy(d => d.Day).ToList() : new List<DayAggregate>(); }
    public int Count(string id) { lock (_gate) return _logs.TryGetValue(id, out var l) ? l.Raw.Count + l.Days.Sum(d => d.N) : 0; }

    /// May this server's `kind` (ping or speed) be measured now? Not within an hour of the last one, answered or not; the clock survives a restart because the samples do.
    /// Like `Due`, but an answer that FAILED is trusted for `failureGap` only, not for the whole hour (owner 2026-12-03): the usual failure is a bad moment of a mass check, and a search that skips every server for an hour because of it finds nothing.
    public bool DueAfter(string id, string kind, TimeSpan failureGap) { var last = Last(id, kind); return last is null || _clock() - DateTimeOffset.FromUnixTimeSeconds(last.T).UtcDateTime >= (last.Ok ? MinGap : failureGap); }
    public bool Due(string id, string kind) { var last = Last(id, kind); return last is null || _clock() - DateTimeOffset.FromUnixTimeSeconds(last.T).UtcDateTime >= MinGap; }

    /// How steadily the server has held a connection lately: the sessions of the last 7 days. `Median` is in minutes; `Short` counts those that ended within 15 minutes for a bad reason (the line died or the link was lost), the «burps».
    public sealed record StabilityInfo(int Sessions, double MedianMinutes, int Short, string Kind);
    public StabilityInfo Stability(string id)
    {
        long since = NowUnix - 7 * 86400; var s = History(id, MeasureKind.Session, since).Where(x => x.Value > 5).ToList();
        if (s.Count == 0) return new(0, 0, 0, "none");
        var minutes = s.Select(x => x.Value / 60.0).OrderBy(x => x).ToList(); double median = minutes.Count % 2 == 1 ? minutes[minutes.Count / 2] : (minutes[minutes.Count / 2 - 1] + minutes[minutes.Count / 2]) / 2;
        int burps = s.Count(x => x.Value < 15 * 60 && x.Note is "lost" or "dead");
        return new(s.Count, median, burps, burps * 2 > s.Count ? "bad" : median >= 30 && burps == 0 ? "good" : median >= 10 ? "mid" : "bad");
    }

    /// Merges raw samples older than `RawDays` into daily aggregates; returns how many samples were merged.
    public int Compact()
    {
        long cut = NowUnix - RawDays * 86400L; int merged = 0;
        lock (_gate)
            foreach (var log in _logs.Values)
            {
                var old = log.Raw.Where(s => s.T < cut).ToList(); if (old.Count == 0) continue;
                foreach (var g in old.GroupBy(s => (Day: DateTimeOffset.FromUnixTimeSeconds(s.T).UtcDateTime.ToString("yyyy-MM-dd"), s.Kind)))
                {
                    var values = g.Select(s => s.Value).OrderBy(v => v).ToList(); double med = values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
                    var existing = log.Days.FirstOrDefault(d => d.Day == g.Key.Day && d.Kind == g.Key.Kind); var add = new DayAggregate(g.Key.Day, g.Key.Kind, g.Count(), g.Count(s => s.Ok), values[0], med, values[^1]);
                    if (existing is null) log.Days.Add(add); else { log.Days.Remove(existing); log.Days.Add(new DayAggregate(add.Day, add.Kind, existing.N + add.N, existing.OkN + add.OkN, Math.Min(existing.Min, add.Min), (existing.Median * existing.N + add.Median * add.N) / (existing.N + add.N), Math.Max(existing.Max, add.Max))); }
                }
                log.Raw.RemoveAll(s => s.T < cut); merged += old.Count;
            }
        if (merged > 0) lock (_gate) _dirty = true; return merged;
    }
    public void Remove(string id) { lock (_gate) { if (_logs.Remove(id)) _dirty = true; } }
}
