using System.Globalization;
using System.Text.Json.Nodes;
namespace Kvn.Services;

public sealed class ProcessTrafficEntry { public long Upload, Download; public string Route = "direct"; public ProcessTrafficEntry Copy() => new() { Upload = Upload, Download = Download, Route = Route }; }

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
        if (o["processes"] is JsonObject ps) foreach (var (k, v) in ps) s.Processes[k] = v is JsonObject po ? new ProcessTrafficEntry { Upload = NumOr0(po["upload"]), Download = NumOr0(po["download"]), Route = Str(po["route"], "direct") } : new ProcessTrafficEntry();
        return s;
    }

    static string Json(TrafficSession s)
    {
        var processes = new JsonObject(); foreach (var (k, e) in s.Processes) processes[k] = new JsonObject { ["upload"] = e.Upload, ["download"] = e.Download, ["route"] = e.Route };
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
        var payload = Serialize(); Written?.Invoke(payload);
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
                if (e.Route != p.Route) e.Route = e.Route != "mixed" ? "mixed" : e.Route;
                up += p.Upload; down += p.Download;
            }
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

    /// Called every 30 seconds while a session runs.
    public void SavePeriodic() { lock (_lock) if (_current is not null) Save(); }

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

