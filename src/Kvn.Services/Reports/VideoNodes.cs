using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// What the person's own connections to one YouTube cache node (`sn-…`) showed on one of our lines during a window. Raw facts for vpnbot, which judges (owner 2026-11-19); the speed is `Bytes` / `ActiveMs`, the time while
/// data really moved. Only the node's own name leaves the PC: no addresses, sites or videos. Contract `video_nodes` schema 1 (agreed with the vpnbot chats 2026-12-25), the same rules as Android `VideoNodes.kt`.
/// `Requests` counts a greeting without any answer too; `Unanswered`: not a byte came for `VideoNodeTracker.UnansweredMs`. The program resets no connections, so `resets` is always 0 here.
public sealed record VideoNodeFact(string Node, int Flows, int Requests, int Unanswered, long Bytes, long ActiveMs, long? WaitP50 = null, long? WaitMax = null, long? HandshakeP50 = null);

public sealed record VideoNodesWindow(string ServerId, int WindowSec, IReadOnlyList<VideoNodeFact> Nodes);

/// Sums the growth of every connection between two readings of `/connections` the app takes anyway (no request of its own; the `times` of a connection come from the core, flow-times.patch) and gives one window per server every
/// `windowSec`. A window without a request is not reported. A connection belongs to the server it was first seen on: after a hot switch the old ones live on with the old server.
public sealed class VideoNodeTracker(double windowSec = 1800)
{
    public const int UnansweredMs = 3000, MaxNodes = 16, MinWindowSec = 60, MaxWindowSec = 7200; const int MaxSamples = 500;
    static readonly Regex NodeRe = new(@"sn-[a-z0-9]+(?:-[a-z0-9]+)?", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    sealed class Seen { public string Server = ""; public double At; public int Requests, Answers, UnansweredRequest; public long Bytes, Active; public bool Handshake, GreetingUnanswered; }
    sealed class Sum { public int Flows, Requests, Unanswered; public long Bytes, Active; public readonly List<long> Waits = new(), Handshakes = new(); }

    readonly Dictionary<string, Seen> _seen = new(); readonly Dictionary<(string Server, string Node), Sum> _sums = new(); readonly object _gate = new(); double _startedAt = -1;

    /// `rr4---sn-5hne6nsr.googlevideo.com` -> `sn-5hne6nsr`; null for anything that is not a cache node of YouTube.
    public static string? NodeOf(string host)
    {
        var name = host.TrimEnd('.').ToLowerInvariant(); if (!name.EndsWith(".googlevideo.com", StringComparison.Ordinal)) return null;
        var m = NodeRe.Match(name); return m.Success && m.Length <= 32 ? m.Value : null;
    }

    /// One reading at `now` (seconds, monotonic). `serverOf` names the server of a new connection by its chain, null = not one of ours to count.
    public IReadOnlyList<VideoNodesWindow> Observe(JsonElement root, Func<IReadOnlyList<string>, string?> serverOf, double now)
    {
        lock (_gate)
        {
            var present = new HashSet<string>();
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var c in list.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("times", out var t) || t.ValueKind != JsonValueKind.Object || !c.TryGetProperty("metadata", out var m) || m.ValueKind != JsonValueKind.Object) continue;
                    var id = Str(c, "id"); if (id.Length == 0 || NodeOf(Str(m, "host")) is not { } node) continue;
                    if (!c.TryGetProperty("chains", out var chains) || !ProcessTrafficCollector.IsProxiedChain(chains) && !Tags(chains).Any(x => x.StartsWith(Kvn.Slots.SlotConfig.SelectorPrefix, StringComparison.Ordinal))) continue;
                    if (!_seen.TryGetValue(id, out var old))
                    {
                        if (serverOf(Tags(chains)) is not { Length: > 0 } server) continue;
                        _seen[id] = old = new Seen { Server = server, At = now }; SumOf(server, node).Flows++;
                    }
                    present.Add(id); if (_startedAt < 0) _startedAt = now; var sum = SumOf(old.Server, node);
                    long handshake = Num(t, "hs"), bytes = Num(t, "moved"), active = Num(t, "active"); int requests = (int)Num(t, "req"), answers = (int)Num(t, "ans");
                    if (!old.Handshake && handshake >= 0) { old.Handshake = true; Add(sum.Handshakes, handshake); }
                    if (handshake < 0 && !old.GreetingUnanswered && Num(c, "upload") > 0 && (now - old.At) * 1000 >= UnansweredMs) { old.GreetingUnanswered = true; sum.Requests++; sum.Unanswered++; }
                    sum.Requests += Math.Max(0, requests - old.Requests); int fresh = Math.Max(0, answers - old.Answers);
                    if (fresh > 0 && t.TryGetProperty("waits", out var waits) && waits.ValueKind == JsonValueKind.Array) foreach (var w in waits.EnumerateArray().TakeLast(fresh)) if (w.TryGetInt64(out var ms)) Add(sum.Waits, ms);
                    sum.Bytes += Math.Max(0, bytes - old.Bytes); sum.Active += Math.Max(0, active - old.Active);
                    if (Num(t, "got") == 0 && Num(t, "pend") >= UnansweredMs && old.UnansweredRequest != requests) { old.UnansweredRequest = requests; sum.Unanswered++; }
                    old.Requests = requests; old.Answers = answers; old.Bytes = bytes; old.Active = active;
                }
            foreach (var gone in _seen.Keys.Where(k => !present.Contains(k)).ToList()) _seen.Remove(gone);
            return _startedAt >= 0 && now - _startedAt >= windowSec ? TakeLocked(now) : Array.Empty<VideoNodesWindow>();
        }
    }

    /// What was gathered so far (the session ends); a window shorter than `MinWindowSec` is dropped.
    public IReadOnlyList<VideoNodesWindow> Take(double now) { lock (_gate) { var windows = TakeLocked(now); _seen.Clear(); return windows; } }

    IReadOnlyList<VideoNodesWindow> TakeLocked(double now)
    {
        int seconds = _startedAt < 0 ? 0 : (int)Math.Min(MaxWindowSec, now - _startedAt);
        var windows = seconds < MinWindowSec ? new List<VideoNodesWindow>() : _sums.GroupBy(kv => kv.Key.Server).Select(g => new VideoNodesWindow(g.Key, seconds, g.Where(kv => kv.Value.Requests > 0).OrderByDescending(kv => kv.Value.Requests).Take(MaxNodes)
            .Select(kv => new VideoNodeFact(kv.Key.Node, Math.Max(1, kv.Value.Flows), kv.Value.Requests, Math.Min(kv.Value.Unanswered, kv.Value.Requests), kv.Value.Bytes, kv.Value.Active, Median(kv.Value.Waits), kv.Value.Waits.Count > 0 ? kv.Value.Waits.Max() : null, Median(kv.Value.Handshakes))).ToList())).Where(w => w.Nodes.Count > 0).ToList();
        _sums.Clear(); _startedAt = -1; return windows;
    }

    Sum SumOf(string server, string node) { if (!_sums.TryGetValue((server, node), out var s)) _sums[(server, node)] = s = new Sum(); return s; }
    static void Add(List<long> to, long value) { if (to.Count < MaxSamples) to.Add(value); }
    static long? Median(List<long> values) => values.Count == 0 ? null : values.Order().ElementAt(values.Count / 2);
    static List<string> Tags(JsonElement chains) => chains.ValueKind == JsonValueKind.Array ? chains.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new();
    static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Num(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}

/// One `video_nodes` record of the intake contract (schema 1): a line of our service, the window and the cache nodes.
public sealed record VideoNodesRecord(string ReportId, ServerRef Line, string KeyFp, long ObservedAtMs, int WindowSec, IReadOnlyList<VideoNodeFact> Nodes, string AppVersion, string NetworkToken = "") : ILineFactRecord
{
    public const string KindName = "video_nodes"; public const int Schema = 1;
    public string Kind => KindName;

    public bool IsValid => ReportId.Length == 32 && WindowSec is >= VideoNodeTracker.MinWindowSec and <= VideoNodeTracker.MaxWindowSec && Nodes.Count is >= 1 and <= VideoNodeTracker.MaxNodes
        && Nodes.All(n => n.Requests >= 1 && n.Unanswered >= 0 && n.Unanswered <= n.Requests && n.Flows >= 1);

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0)
    {
        var item = new JsonObject
        {
            ["kind"] = KindName, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform },
            ["sent_via"] = sentVia, ["server_id"] = Line.ServerId, ["product"] = Line.Product, ["observed_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["window_s"] = WindowSec,
            ["nodes"] = new JsonArray(Nodes.Select(n =>
            {
                var o = new JsonObject { ["node"] = n.Node, ["flows"] = n.Flows, ["requests"] = n.Requests, ["unanswered"] = n.Unanswered, ["bytes"] = n.Bytes, ["active_ms"] = n.ActiveMs, ["resets"] = 0 };
                if (n.WaitP50 is { } p) o["wait_ms_p50"] = p; if (n.WaitMax is { } x) o["wait_ms_max"] = x; if (n.HandshakeP50 is { } h) o["handshake_ms_p50"] = h; return (JsonNode)o;
            }).ToArray()),
        };
        if (Line.Via.Length > 0) item["via"] = Line.Via;
        if (NetworkToken.Length > 0) item["network_token"] = NetworkToken;
        if (KeyFp.Length > 0) item["key_fp"] = KeyFp;
        return item;
    }
}
