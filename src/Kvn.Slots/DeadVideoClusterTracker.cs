using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Slots;

/// A reported moment of the tracker for the journal: `dead` (judged dead), `recovered` (a healthy connection went again) or `excused` (a silent connection `SpanSec` after a healthy one is not counted: a player pause).
public sealed record ClusterEvent(string Kind, string Cluster, int Flows = 0, double SpanSec = 0.0);

/// A dead YouTube cache cluster (port of `diagnostics/dead_video_cluster.py`, field: Android 0.5.43, archive 2026-11-13): the player opens connection after connection to one googlevideo cluster, sends a request and gets
/// nothing. A change of server helps: YouTube picks the cluster by the address the request comes from. Pure logic, fed with the connection list of the Clash API of sing-box (active connections only: a closed one leaves
/// the list, so a connection counts as «silent» while it is alive).
/// A connection is silent when it is proxied, goes to `*---sn-XXXX[-YYYY].googlevideo.com`, has sent something, received no more than `maxDownBytes` (and, when the core tells the times, has a request without a byte in answer) and has been watched for at least `minAgeSec` (an instant reset is a
/// refusal, not the silence of a node). The age counts from the first sighting, not from the core's clock. A cluster is dead when `minDeadFlows` DIFFERENT silent connections to it came within `windowSec` with no healthy one
/// (received `healthyDownBytes`) between them. A healthy connection or `Reset()` lifts the verdict. A cluster is "active" while the last silent connection is no older than `windowSec`.
/// The pause after a video (field 2026-11-15): a cluster that gave a healthy connection within `healthyGraceSec` is not judged by quiet connections (event `excused`, once per pause); only a connection whose download
/// counter grew by `healthyDownBytes` since the last poll is fresh evidence.
public sealed class DeadVideoClusterTracker
{
    public const double SameSnapshotSec = 1.0;
    static readonly Regex Cluster = new(@"(?:---|\.)(sn-[a-z0-9]+)(?:-[a-z0-9]+)?\.googlevideo\.com$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// Why an excused connection is not a dead cluster, for the log line (field 2026-11-16: all three excuses came 0-2 ms after the healthy connection: closed together by a server switch, not a player pause).
    public static string ExcuseReason(double sinceHealthySec) => sinceHealthySec < SameSnapshotSec ? "закрыто вместе со здоровым соединением того же кластера, кластер отдаёт видео" : "пауза плеера с полным буфером, не мёртвый кластер";

    /// `rr2---sn-8ph2xajvh-3a4l.googlevideo.com` -> `sn-8ph2xajvh`; the dotted form (`rr2.sn-8ph2xajvh-3a4l.googlevideo.com`, a name from a DNS answer through a CNAME) counts too. Names without an `sn-` label belong to no cluster.
    public static string? ClusterOf(string? host)
    {
        if (string.IsNullOrEmpty(host)) return null;
        var m = Cluster.Match(host.Trim().TrimEnd('.').ToLowerInvariant()); return m.Success ? m.Groups[1].Value : null;
    }

    sealed class State { public readonly Queue<double> Times = new(); public readonly HashSet<string> Ids = new(); public bool Dead; public double DeadSince, LastSilentAt; }

    readonly int _minDeadFlows, _maxDownBytes, _maxClusters, _maxSeen; readonly long _healthyDownBytes; readonly double _windowSec, _minAgeSec, _silentMinAgeSec, _healthyGraceSec;
    readonly OrderedDictionary<string, State> _clusters = new(); readonly Dictionary<string, double> _firstSeen = new(); readonly Dictionary<string, long> _lastDown = new();
    readonly OrderedDictionary<string, double> _lastHealthyAt = new(); readonly Dictionary<string, double> _excusedFor = new();

    public DeadVideoClusterTracker(int minDeadFlows = 3, double windowSec = 90.0, int maxDownBytes = 4096, double minAgeSec = 8.0, double silentMinAgeSec = 3.0, long healthyDownBytes = 64 * 1024, int maxClusters = 64, int maxSeen = 4096, double healthyGraceSec = 90.0)
    { _minDeadFlows = minDeadFlows; _windowSec = windowSec; _maxDownBytes = maxDownBytes; _minAgeSec = minAgeSec; _silentMinAgeSec = silentMinAgeSec; _healthyDownBytes = healthyDownBytes; _maxClusters = maxClusters; _maxSeen = maxSeen; _healthyGraceSec = healthyGraceSec; }

    public void Reset() { _clusters.Clear(); _firstSeen.Clear(); _lastDown.Clear(); _lastHealthyAt.Clear(); _excusedFor.Clear(); }

    /// Dead clusters the player still repeats requests to.
    public List<string> ActiveDead(double now) => _clusters.Where(kv => kv.Value.Dead && now - kv.Value.LastSilentAt <= _windowSec).Select(kv => kv.Key).ToList();

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// Python `str(x or "")`-style truthiness for the host fields.
    static string? Host(JsonObject meta) { foreach (var key in new[] { "host", "sniffHost" }) { var v = meta[key]; if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) { if (s.Length > 0) return s; } else if (v is not null && Truthy(v)) return v.ToString(); } return null; }
    static bool Truthy(JsonNode? n) => n switch { null => false, JsonArray a => a.Count > 0, JsonObject o => o.Count > 0, JsonValue v when v.TryGetValue<bool>(out var b) => b, JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0, JsonValue v when v.TryGetValue<double>(out var d) => d != 0, _ => true };

    /// Python `int(value or 0)` with a failure meaning 0.
    static long AsLong(JsonNode? n)
    {
        if (n is not JsonValue v) return 0;
        if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d)) return double.IsNaN(d) || double.IsInfinity(d) ? 0 : (long)Math.Truncate(d);
        if (v.TryGetValue<string>(out var s) && long.TryParse(s.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return 0;
    }

    /// Whether the connection went through the outbound `proxy`, by the whole chain of the Clash API.
    public static bool IsProxiedChain(JsonNode? chains) => chains is JsonArray a && a.Any(item => (item?.ToString() ?? "").ToLowerInvariant().Contains("proxy"));

    /// One poll of the Clash API; returns the events for the journal.
    public List<ClusterEvent> Observe(double now, IEnumerable<JsonNode?> connections)
    {
        var events = new List<ClusterEvent>(); var alive = new HashSet<string>();
        foreach (var node in connections ?? Enumerable.Empty<JsonNode?>())
        {
            if (node is not JsonObject conn) continue;
            var id = Truthy(conn["id"]) ? conn["id"]!.ToString() : ""; var meta = conn["metadata"] as JsonObject;
            if (id.Length == 0 || meta is null) continue;
            var cluster = ClusterOf(Host(meta)); if (cluster is null) continue;
            var network = (Truthy(meta["network"]) ? meta["network"]!.ToString() : "tcp").ToLowerInvariant();
            if (network != "tcp" || !IsProxiedChain(conn["chains"])) continue;
            alive.Add(id);
            if (!_firstSeen.TryGetValue(id, out var first)) { first = now; _firstSeen[id] = now; }
            long down = AsLong(conn["download"]), up = AsLong(conn["upload"]); long grew = down - (_lastDown.TryGetValue(id, out var last) ? last : 0); _lastDown[id] = down;
            if (down >= _healthyDownBytes)
            {
                // Proof of health only from a growing connection: an old hung one does not lift the verdict.
                if (grew >= _healthyDownBytes)
                {
                    var ev = Recover(now, cluster); if (ev is not null) events.Add(ev);
                    if (_healthyGraceSec > 0) _lastHealthyAt[cluster] = now;
                }
                continue;
            }
            var requiredAge = down == 0 ? _silentMinAgeSec : _minAgeSec;
            if (up <= 0 || down > _maxDownBytes || now - first < requiredAge) continue;
            // The handshake is over and no request waits: a spare connection of the player, not a silent node (the times of the core, flow-times.patch; 19 of 19 such verdicts in a phone's journal were spare ones).
            if (down > 0 && conn["times"] is JsonObject times && (AsLong(times["got"]) > 0 || AsLong(times["pend"]) < 1000 * _silentMinAgeSec)) continue;
            if (_lastHealthyAt.TryGetValue(cluster, out var healthyAt) && now - healthyAt <= _healthyGraceSec)
            {
                if (!(_excusedFor.TryGetValue(cluster, out var already) && already == healthyAt)) { _excusedFor[cluster] = healthyAt; events.Add(new ClusterEvent("excused", cluster, SpanSec: Math.Max(0.0, now - healthyAt))); }
                continue;
            }
            if (!_clusters.TryGetValue(cluster, out var state)) { state = new State(); _clusters[cluster] = state; }
            if (!state.Ids.Add(id)) continue;
            state.Times.Enqueue(now); state.LastSilentAt = now;
            while (state.Times.Count > 0 && now - state.Times.Peek() > _windowSec) state.Times.Dequeue();
            if (!state.Dead && state.Times.Count >= _minDeadFlows) { state.Dead = true; state.DeadSince = now; events.Add(new ClusterEvent("dead", cluster, state.Times.Count, now - state.Times.Peek())); }
        }
        // Closed connections left the list: no memory of them is needed.
        foreach (var key in _firstSeen.Keys.Where(k => !alive.Contains(k)).ToList()) _firstSeen.Remove(key);
        foreach (var key in _lastDown.Keys.Where(k => !alive.Contains(k)).ToList()) _lastDown.Remove(key);
        if (_firstSeen.Count > _maxSeen) _firstSeen.Clear();
        foreach (var s in _clusters.Values) if (s.Ids.Count > 512) s.Ids.Clear();
        while (_clusters.Count > _maxClusters) _clusters.RemoveAt(0);
        while (_lastHealthyAt.Count > _maxClusters) { var oldest = _lastHealthyAt.GetAt(0).Key; _lastHealthyAt.RemoveAt(0); _excusedFor.Remove(oldest); }
        return events;
    }

    ClusterEvent? Recover(double now, string cluster)
    {
        if (_clusters.Remove(cluster, out var state) && state.Dead) return new ClusterEvent("recovered", cluster, SpanSec: Math.Max(0.0, now - state.DeadSince));
        return null;
    }
}
