using System.Globalization;
using System.Text.Json.Nodes;
namespace Kvn.Services;

public sealed class ProcessTrafficEntry
{
    public long Upload, Download; public string Route = "direct";
    /// The program's file (its icon and real name), and its busiest sites with their bytes (2026-12-07, the «Программы» page). Older files have neither: they read as empty.
    public string Path = ""; public Dictionary<string, long> Hosts = new(StringComparer.Ordinal);
    public ProcessTrafficEntry Copy() => new() { Upload = Upload, Download = Download, Route = Route, Path = Path, Hosts = new Dictionary<string, long>(Hosts, StringComparer.Ordinal) };
}

/// One program over a period of the history: its traffic, how it went (proxy | direct | mixed), its file, its busiest sites, in how many sessions it appeared and when last.
public sealed record ProgramTotal(string Exe, long Upload, long Download, string Route, string Path, IReadOnlyList<(string Host, long Bytes)> Hosts, int Sessions, string LastSeen);

public sealed class TrafficSession
{
    public string Id = Guid.NewGuid().ToString(), StartedAt = "", NodeName = "", Mode = ""; public string? EndedAt; public long TotalUpload, TotalDownload;
    public Dictionary<string, ProcessTrafficEntry> Processes = new();
    /// A copy that a reader may walk on any thread while the recorder keeps adding to the running session (the history page builds its rows off the window thread since 2026-12-03).
    public TrafficSession Copy() => new() { Id = Id, StartedAt = StartedAt, NodeName = NodeName, Mode = Mode, EndedAt = EndedAt, TotalUpload = TotalUpload, TotalDownload = TotalDownload, Processes = Processes.ToDictionary(kv => kv.Key, kv => kv.Value.Copy()) };
}

/// The history of traffic: sessions with the traffic of each program, and totals per day (port of `diagnostics/traffic_history.py`). Numbers that cannot be true are zeroed on load and on every update: a program's
/// counter above what 2 GiB/s could carry in the session's time (and never less than 2 TiB of room) is a glitch of the source, not traffic. Sessions older than a year are dropped when a new one starts.
public sealed class TrafficHistory(string file, Func<DateTimeOffset>? clock = null, Func<string>? newId = null)
{
    public const long MaxReasonableBytesPerSecond = 2L * 1024 * 1024 * 1024, MinReasonableSessionBytes = 2L * 1024 * 1024 * 1024 * 1024, HardReasonableSessionBytes = 1024L * 1024 * 1024 * 1024 * 1024;
    readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow); readonly Func<string> _newId = newId ?? (() => Guid.NewGuid().ToString());
    readonly object _lock = new(); List<TrafficSession> _sessions = new(); Dictionary<string, (long Upload, long Download)> _daily = new(StringComparer.Ordinal); TrafficSession? _current;
    readonly Dictionary<string, string> _frozen = new();
    public TrafficSession? CurrentSession { get { lock (_lock) return _current; } }

    /// Python's `datetime.isoformat()` of a UTC time: microseconds only when they are not zero, `+00:00` for the offset.
    public static string Iso(DateTimeOffset t) { var u = t.ToUniversalTime(); long micro = u.Ticks % TimeSpan.TicksPerSecond / 10; return u.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + (micro > 0 ? "." + micro.ToString("D6") : "") + "+00:00"; }

    static DateTimeOffset? ParseIso(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null;
    }
    static long Counter(long v) => v > 0 ? v : 0;

    int DurationSeconds(string startedAt, string? endedAt)
    {
        if (ParseIso(startedAt) is not { } start) return 0;
        DateTimeOffset end = (endedAt is { Length: > 0 } ? ParseIso(endedAt) : null) ?? _clock().ToUniversalTime();
        return end <= start ? 0 : (int)(end - start).TotalSeconds;
    }
    long LimitBytes(string startedAt, string? endedAt)
    {
        int duration = DurationSeconds(startedAt, endedAt); if (duration <= 0) return MinReasonableSessionBytes;
        var dynamic = duration * (decimal)MaxReasonableBytesPerSecond; var bounded = Math.Min((decimal)HardReasonableSessionBytes, dynamic);
        return (long)Math.Max((decimal)MinReasonableSessionBytes, bounded);
    }

    /// Zeroes counters that cannot be true; true when anything changed.
    bool Sanitize(TrafficSession s)
    {
        bool changed = false; long limit = LimitBytes(s.StartedAt, s.EndedAt); long totalUp = Counter(s.TotalUpload), totalDown = Counter(s.TotalDownload);
        if (s.Processes.Count > 0)
        {
            long sumUp = 0, sumDown = 0;
            foreach (var e in s.Processes.Values)
            {
                long up = Counter(e.Upload), down = Counter(e.Download); if (up > limit) up = 0; if (down > limit) down = 0;
                if (up != e.Upload) { e.Upload = up; changed = true; } if (down != e.Download) { e.Download = down; changed = true; }
                sumUp += up; sumDown += down;
            }
            totalUp = sumUp; totalDown = sumDown;
        }
        if (totalUp > limit) totalUp = 0; if (totalDown > limit) totalDown = 0;
        if (totalUp != s.TotalUpload) { s.TotalUpload = totalUp; changed = true; } if (totalDown != s.TotalDownload) { s.TotalDownload = totalDown; changed = true; }
        return changed;
    }

    static string DayKey(string startedAt)
    {
        var t = ParseIso(startedAt); if (t is not null) return t.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return startedAt.Length >= 10 && startedAt[4] == '-' && startedAt[7] == '-' ? startedAt[..10] : "";
    }

    static Dictionary<string, (long, long)> DailyFrom(IEnumerable<TrafficSession> sessions)
    {
        var totals = new Dictionary<string, (long Up, long Down)>(StringComparer.Ordinal);
        foreach (var s in sessions) { var key = DayKey(s.StartedAt); if (key.Length == 0) continue; var d = totals.GetValueOrDefault(key); totals[key] = (d.Up + s.TotalUpload, d.Down + s.TotalDownload); }
        return totals.ToDictionary(kv => kv.Key, kv => (kv.Value.Up, kv.Value.Down), StringComparer.Ordinal);
    }

    // ---- storage ----
    public void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(file)) return;
            JsonNode? root; try { root = JsonNode.Parse(File.ReadAllText(file)); } catch (Exception e) when (e is System.Text.Json.JsonException or IOException) { return; }
            bool changed = false; var sessions = new List<TrafficSession>(); var rootObject = root as JsonObject;   // a root that is no object reads as an empty history and is left alone
            JsonArray raw = new(); if (rootObject is not null) { if (rootObject["sessions"] is JsonArray list) raw = list; else changed = true; }
            foreach (var item in raw)
            {
                if (item is not JsonObject o) { changed = true; continue; }
                TrafficSession s; try { s = FromJson(o); } catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { changed = true; continue; }
                if (Sanitize(s)) changed = true; sessions.Add(s);
            }
            _sessions = sessions; var rebuilt = DailyFrom(_sessions);
            JsonObject rawDaily = new(); if (rootObject is not null) { if (rootObject["daily_totals"] is JsonObject daily) rawDaily = daily; else changed = true; }
            if (!SameDaily(rawDaily, rebuilt)) changed = true;
            _daily = rebuilt; if (changed) Save();
        }
    }

    static bool SameDaily(JsonObject raw, Dictionary<string, (long Upload, long Download)> rebuilt)
    {
        if (raw.Count != rebuilt.Count) return false;
        foreach (var (key, value) in raw) { if (!rebuilt.TryGetValue(key, out var d) || value is not JsonObject o || Num(o["upload"]) != d.Upload || Num(o["download"]) != d.Download || o.Count != 2) return false; }
        return true;
    }
    static long Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : n is JsonValue d && d.TryGetValue<double>(out var x) ? (long)x : long.MinValue;
    static long NumOr0(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : n is JsonValue d && d.TryGetValue<double>(out var x) ? (long)x : 0;
    static string Str(JsonNode? n, string fallback = "") => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n is null ? fallback : n.ToJsonString();

    TrafficSession FromJson(JsonObject o)
    {
        var s = new TrafficSession { Id = o["id"] is { } id && Str(id).Length > 0 ? Str(id) : _newId(), StartedAt = Str(o["started_at"]), EndedAt = o["ended_at"] is JsonValue e && e.TryGetValue<string>(out var es) ? es : null, NodeName = Str(o["node_name"]), Mode = Str(o["mode"]), TotalUpload = NumOr0(o["total_upload"]), TotalDownload = NumOr0(o["total_download"]) };
        if (o["processes"] is JsonObject ps) foreach (var (k, v) in ps)
        {
            var entry = v is JsonObject po ? new ProcessTrafficEntry { Upload = NumOr0(po["upload"]), Download = NumOr0(po["download"]), Route = Str(po["route"], "direct"), Path = po["path"] is JsonValue pv && pv.TryGetValue<string>(out var path) ? path : "" } : new ProcessTrafficEntry();
            if (v is JsonObject pho && pho["hosts"] is JsonObject hs) foreach (var (h, b) in hs) { long n = NumOr0(b); if (n > 0) entry.Hosts[h] = n; }
            s.Processes[k] = entry;
        }
        return s;
    }

    static string Json(TrafficSession s)
    {
        var processes = new JsonObject();
        foreach (var (k, e) in s.Processes)
        {
            var po = new JsonObject { ["upload"] = e.Upload, ["download"] = e.Download, ["route"] = e.Route };
            if (e.Path.Length > 0) po["path"] = e.Path;
            if (e.Hosts.Count > 0) { var hs = new JsonObject(); foreach (var (h, b) in e.Hosts.OrderByDescending(kv => kv.Value)) hs[h] = b; po["hosts"] = hs; }
            processes[k] = po;
        }
        var o = new JsonObject { ["id"] = s.Id, ["started_at"] = s.StartedAt, ["ended_at"] = s.EndedAt, ["node_name"] = s.NodeName, ["mode"] = s.Mode, ["total_upload"] = s.TotalUpload, ["total_download"] = s.TotalDownload, ["processes"] = processes };
        return o.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// The text of the file. Only the open session is encoded again; a closed one does not change, its text is kept.
    public string Serialize()
    {
        lock (_lock)
        {
            var frozen = new Dictionary<string, string>(); var parts = new List<string>();
            foreach (var s in _sessions)
            {
                if (s.EndedAt is null) { parts.Add(Json(s)); continue; }
                var text = _frozen.GetValueOrDefault(s.Id) ?? Json(s); frozen[s.Id] = text; parts.Add(text);
            }
            _frozen.Clear(); foreach (var (k, v) in frozen) _frozen[k] = v;
            var daily = new JsonObject(); foreach (var (k, d) in _daily) daily[k] = new JsonObject { ["upload"] = d.Upload, ["download"] = d.Download };
            return "{\"sessions\":[" + string.Join(",", parts) + "],\"daily_totals\":" + daily.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "}";
        }
    }

    /// Raised with the text of every write, before it goes to the disk.
    public event Action<string>? Written;
    void Save()
    {
        _dirty = false; var payload = Serialize(); Written?.Invoke(payload);
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); var tmp = Path.ChangeExtension(file, ".tmp"); File.WriteAllText(tmp, payload); File.Move(tmp, file, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- a session ----
    public string StartSession(string nodeName, string mode)
    {
        lock (_lock)
        {
            if (_current is not null) EndLocked();
            var s = new TrafficSession { Id = _newId(), StartedAt = Iso(_clock()), NodeName = nodeName, Mode = mode }; _current = s; _sessions.Add(s); CleanupOld(); Save(); return s.Id;
        }
    }

    /// `stats`: program -> (upload, download, route), cumulative for the session.
    public void UpdateSession(IEnumerable<ProcessTrafficSnapshot> stats)
    {
        lock (_lock)
        {
            var s = _current; if (s is null) return; long up = 0, down = 0;
            foreach (var p in stats)
            {
                if (!s.Processes.TryGetValue(p.Exe, out var e)) { e = new ProcessTrafficEntry { Route = p.Route }; s.Processes[p.Exe] = e; }
                e.Upload = p.Upload; e.Download = p.Download;
                if (p.Path.Length > 0) e.Path = p.Path;
                if (p.Hosts.Count > 0) { e.Hosts.Clear(); foreach (var (h, b) in p.Hosts) e.Hosts[h] = b; }
                if (e.Route != p.Route) e.Route = e.Route != "mixed" ? "mixed" : e.Route;
                up += p.Upload; down += p.Download;
            }
            if (up != s.TotalUpload || down != s.TotalDownload) _dirty = true;   // only a change of the bytes makes the next periodic save write
            s.TotalUpload = up; s.TotalDownload = down; Sanitize(s);
        }
    }

    public void EndSession() { lock (_lock) EndLocked(); }
    void EndLocked()
    {
        if (_current is null) return;
        var key = DayKey(_current.StartedAt); if (key.Length == 0) key = _clock().ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var d = _daily.GetValueOrDefault(key); _daily[key] = (d.Upload + _current.TotalUpload, d.Download + _current.TotalDownload);
        _current.EndedAt = Iso(_clock()); _current = null; Save();
    }

    /// Called every 30 seconds while a session runs; writes only when the session's bytes changed since the last write (an idle link rewrote the whole file twice a minute, audit 2026-12-07).
    public void SavePeriodic() { lock (_lock) if (_current is not null && _dirty) Save(); }
    bool _dirty;

    // ---- queries ----
    public List<TrafficSession> Sessions(int days = 30) { lock (_lock) { var cutoff = Iso(_clock().AddDays(-days)); return _sessions.Where(s => string.CompareOrdinal(s.StartedAt, cutoff) >= 0).Select(s => s.Copy()).ToList(); } }
    public Dictionary<string, (long Upload, long Download)> DailyTotals(int days = 30) { lock (_lock) { var cutoff = _clock().AddDays(-days).ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); return _daily.Where(kv => string.CompareOrdinal(kv.Key, cutoff) >= 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal); } }
    /// Program -> (upload, download, route of its first appearance) over the period.
    public Dictionary<string, (long Upload, long Download, string Route)> ProcessTotals(int days = 30)
    {
        var totals = new Dictionary<string, (long Upload, long Download, string Route)>(StringComparer.Ordinal);
        foreach (var s in Sessions(days)) foreach (var (exe, e) in s.Processes) { var t = totals.TryGetValue(exe, out var x) ? x : (0L, 0L, e.Route); totals[exe] = (t.Item1 + e.Upload, t.Item2 + e.Download, t.Item3); }
        return totals;
    }

    /// Every program of the period with its file and busiest sites merged over the sessions, the largest traffic first (the «Программы» page).
    public List<ProgramTotal> ProgramTotals(int days = 30)
    {
        var acc = new Dictionary<string, ProgramAcc>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Sessions(days))
            foreach (var (exe, e) in s.Processes)
            {
                if (!acc.TryGetValue(exe, out var a)) acc[exe] = a = new ProgramAcc { Route = e.Route };
                a.Up += e.Upload; a.Down += e.Download; a.Sessions++;
                if (a.Route != e.Route) a.Route = "mixed";
                if (e.Path.Length > 0) a.Path = e.Path;
                foreach (var (h, b) in e.Hosts) a.Hosts[h] = a.Hosts.GetValueOrDefault(h) + b;
                if (string.CompareOrdinal(s.StartedAt, a.Last) > 0) a.Last = s.StartedAt;
            }
        return acc.Select(kv => new ProgramTotal(kv.Key, kv.Value.Up, kv.Value.Down, kv.Value.Route, kv.Value.Path, kv.Value.Hosts.OrderByDescending(h => h.Value).Take(ProcessTrafficCollector.HostsKept).Select(h => (h.Key, h.Value)).ToList(), kv.Value.Sessions, kv.Value.Last))
            .OrderByDescending(p => p.Upload + p.Download).ToList();
    }

    sealed class ProgramAcc { public long Up, Down; public string Route = "direct", Path = "", Last = ""; public int Sessions; public Dictionary<string, long> Hosts = new(StringComparer.Ordinal); }

    void CleanupOld()
    {
        var cutoff = Iso(_clock().AddDays(-365)); _sessions = _sessions.Where(s => string.CompareOrdinal(s.StartedAt, cutoff) >= 0).ToList();
        var day = _clock().AddDays(-365).ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); _daily = _daily.Where(kv => string.CompareOrdinal(kv.Key, day) >= 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }
}

/// Python's `_fmt_bytes` of the history page: no decimals for bytes, one for KB and MB, two above (ties round to even, like Python).
public static class ByteFormat
{
    public static string Format(long bytes)
    {
        double value = Math.Max(0, bytes); string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" }; int i = 0;
        while (value >= 1024.0 && i < units.Length - 1) { value /= 1024.0; i++; }
        return i == 0 ? $"{(long)value} {units[i]}" : i <= 2 ? $"{Kvn.Domain.PyNumber.Fixed(value, 1)} {units[i]}" : $"{Kvn.Domain.PyNumber.Fixed(value, 2)} {units[i]}";
    }
}

