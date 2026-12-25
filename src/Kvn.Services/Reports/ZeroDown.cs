using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// One destination NETWORK the line cannot reach while it reaches others (owner 2026-12-17 «да давай», after the exit tidiligent could not reach whole networks: TCP to them never connected, the browser saw
/// 0 bytes for 10-13 s per flow while other sites worked). Raw facts for vpnbot, which judges the exit (owner 2026-11-19: the apps judge nothing). Contract `zero_down` schema 1 (intake m0ioo, 2026-12-17):
/// only the network leaves the device, IPv4 cut to /24 and IPv6 to /48: a name or a whole address next to the key would be the person's browsing history. `SilentSec` is the longest silent flow.
/// `SeenFlows` (optional `seen_flows`, m0ioo 2026-12-18): every flow to the network seen in the same window, answered or not, so the judge weighs the SHARE of silent flows: Telegram's
/// 149.154.167.0/24 showed 3+ silent flows on 28 installs while ~0.1% of its flows go unanswered (the exits got res_pq 24/24), background noise rather than an unreachable network.
public sealed record ZeroDownFact(string Net, int Port, int Flows, int SilentSec, int SeenFlows = 0);

/// Finds the destinations of `ZeroDownFact` in the connection list the app already reads every two seconds (no request of its own). A flow is SILENT when it goes through the tunnel over TCP, has sent
/// something, has received nothing and has been watched for at least `MinSilentSec`; a destination is UNREACHABLE when `MinFlows` different silent flows to it came within `WindowSec` while at least one
/// OTHER destination of the same line received `AliveBytes` in that window (a line where nothing answers is the line's own failure, the connection reports cover it). A destination is reported once per
/// line per `RepeatSec`; `ResetLine` starts over (a server switch).
public sealed class ZeroDownTracker(int minFlows = 3, double minSilentSec = 10, double windowSec = 60, long aliveBytes = 64 * 1024, double repeatSec = 3600)
{
    public const int MaxFacts = 5;
    sealed class Flow { public string Dest = ""; public int Port; public double FirstSeen; public long Up, Down; public bool Counted; }
    readonly Dictionary<string, Flow> _flows = new();
    readonly Dictionary<string, List<(double At, string Id, double Silent)>> _silent = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<(double At, long Bytes)>> _alive = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, double> _reported = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, double>> _seen = new(StringComparer.OrdinalIgnoreCase);   // destination -> flow id -> when it was last in a reading

    readonly object _gate = new();   // the readings come from the traffic loop, a line change from the connection's thread

    public void ResetLine() { lock (_gate) { _flows.Clear(); _silent.Clear(); _alive.Clear(); _reported.Clear(); _seen.Clear(); } }

    /// One reading of `/connections` at `now` (seconds, monotonic). Returns the destinations to report now.
    public IReadOnlyList<ZeroDownFact> Observe(JsonElement root, double now) { lock (_gate) return ObserveLocked(root, now); }

    IReadOnlyList<ZeroDownFact> ObserveLocked(JsonElement root, double now)
    {
        var present = new HashSet<string>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var c in list.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("metadata", out var m) || m.ValueKind != JsonValueKind.Object) continue;
                var id = Str(c, "id"); if (id.Length == 0 || Str(m, "network") != "tcp") continue;
                if (!c.TryGetProperty("chains", out var chains) || !ProcessTrafficCollector.IsProxiedChain(chains)) continue;
                // A silent flow is reported by its network; a flow the core knows only by name (the exit resolves it) has none and is never reported, but it still proves that the line answers.
                var net = NetOf(Str(m, "destinationIP")); var host = Str(m, "host"); var dest = net.Length > 0 ? net : host; if (dest.Length == 0) continue;
                present.Add(id);
                if (!_flows.TryGetValue(id, out var f)) _flows[id] = f = new Flow { Dest = dest, Port = int.TryParse(Str(m, "destinationPort"), out var p) ? p : 0, FirstSeen = now };
                if (!_seen.TryGetValue(f.Dest, out var seen)) _seen[f.Dest] = seen = new(); seen[id] = now;
                long up = Num(c, "upload"), down = Num(c, "download");
                if (down > f.Down) Add(_alive, f.Dest, now, down - f.Down);
                f.Up = up; f.Down = down;
                double age = now - f.FirstSeen;
                if (!f.Counted && net.Length > 0 && f.Up > 0 && f.Down == 0 && age >= minSilentSec) { f.Counted = true; Add(_silent, f.Dest, now, id, age); }
                else if (f.Counted && f.Down == 0) Touch(_silent, f.Dest, id, age);
            }
        foreach (var gone in _flows.Keys.Where(k => !present.Contains(k)).ToList()) _flows.Remove(gone);
        Prune(now);
        var facts = new List<ZeroDownFact>();
        foreach (var (dest, silent) in _silent)
        {
            if (silent.Select(s => s.Id).Distinct().Count() < minFlows) continue;
            if (_reported.TryGetValue(dest, out var at) && now - at < repeatSec) continue;
            bool othersAnswer = _alive.Any(kv => !string.Equals(kv.Key, dest, StringComparison.OrdinalIgnoreCase) && kv.Value.Sum(x => x.Bytes) >= aliveBytes);
            if (!othersAnswer) continue;
            var sample = _flows.Values.FirstOrDefault(f => string.Equals(f.Dest, dest, StringComparison.OrdinalIgnoreCase));
            int flows = silent.Select(s => s.Id).Distinct().Count();
            int seenFlows = Math.Max(flows, _seen.TryGetValue(dest, out var seenNow) ? seenNow.Count : 0);
            facts.Add(new ZeroDownFact(dest, sample?.Port ?? 0, flows, Math.Max(1, (int)Math.Round(silent.Max(s => s.Silent))), seenFlows));
            _reported[dest] = now;
            if (facts.Count == MaxFacts) break;
        }
        return facts;
    }

    /// How many other destinations of the line got data in the window (`alive_dests`).
    public int AliveDestinations(string except) { lock (_gate) return _alive.Count(kv => !string.Equals(kv.Key, except, StringComparison.OrdinalIgnoreCase) && kv.Value.Sum(x => x.Bytes) >= aliveBytes); }

    void Prune(double now)
    {
        foreach (var key in _silent.Keys.ToList()) { _silent[key].RemoveAll(s => now - s.At > windowSec); if (_silent[key].Count == 0) _silent.Remove(key); }
        foreach (var key in _alive.Keys.ToList()) { _alive[key].RemoveAll(s => now - s.At > windowSec); if (_alive[key].Count == 0) _alive.Remove(key); }
        foreach (var key in _seen.Keys.ToList()) { var map = _seen[key]; foreach (var id in map.Where(kv => now - kv.Value > windowSec).Select(kv => kv.Key).ToList()) map.Remove(id); if (map.Count == 0) _seen.Remove(key); }
    }

    static void Add(Dictionary<string, List<(double, long)>> map, string key, double at, long bytes) { if (!map.TryGetValue(key, out var l)) map[key] = l = new(); l.Add((at, bytes)); }
    static void Add(Dictionary<string, List<(double, string, double)>> map, string key, double at, string id, double silent) { if (!map.TryGetValue(key, out var l)) map[key] = l = new(); l.Add((at, id, silent)); }
    static void Touch(Dictionary<string, List<(double At, string Id, double Silent)>> map, string key, string id, double silent)
    {
        if (!map.TryGetValue(key, out var l)) return;
        for (int i = 0; i < l.Count; i++) if (l[i].Id == id && silent > l[i].Silent) l[i] = (l[i].At, id, silent);
    }

    /// `203.0.113.7` -> `203.0.113.0/24`, `2001:db8:1:2::5` -> `2001:db8:1::/48`; "" for anything else.
    public static string NetOf(string address)
    {
        if (!System.Net.IPAddress.TryParse(address, out var ip)) return "";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        if (!IsGlobal(bytes)) return "";   // the intake refuses the WHOLE batch for a private or special network (m0ioo 18.12)
        if (bytes.Length == 4) { bytes[3] = 0; return new System.Net.IPAddress(bytes) + "/24"; }
        for (int i = 6; i < 16; i++) bytes[i] = 0;
        return new System.Net.IPAddress(bytes) + "/48";
    }

    /// A globally routed address: not private, loopback, link-local, CGNAT, documentation, benchmark, multicast or reserved (IPv4); inside 2000::/3 and not documentation (IPv6).
    public static bool IsGlobal(byte[] b)
    {
        if (b.Length == 4)
        {
            int a = b[0], c = b[1];
            return !(a == 0 || a == 10 || a == 127 || a >= 224 || (a == 100 && c is >= 64 and <= 127) || (a == 169 && c == 254) || (a == 172 && c is >= 16 and <= 31) || (a == 192 && c == 168)
                || (a == 192 && c == 0 && b[2] is 0 or 2) || (a == 198 && c is 18 or 19) || (a == 198 && c == 51 && b[2] == 100) || (a == 203 && c == 0 && b[2] == 113) || (a == 192 && c == 88 && b[2] == 99));
        }
        if (b.Length == 16) return (b[0] & 0xE0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) && !(b[0] == 0x20 && b[1] == 0x02);
        return false;
    }

    static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Num(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}

/// A record about one of our lines with a kind of its own; kinds never share a batch (an unknown one refuses the whole batch).
public interface ILineFactRecord { string Kind { get; } long ObservedAtMs { get; } JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0); }

/// One `zero_down` record of the intake contract (schema 1, m0ioo 2026-12-17): a line, the window and the destination networks it could not reach. The line is ours only (a person's own server is not sent).
public sealed record ZeroDownRecord(string ReportId, ServerRef Line, string KeyFp, string IpFamily, long ObservedAtMs, int WindowSec, int AliveDests, IReadOnlyList<ZeroDownFact> Dests, string AppVersion, string NetworkToken = "") : ILineFactRecord
{
    public const string KindName = "zero_down"; public const int Schema = 1;
    public string Kind => KindName;

    public bool IsValid => Dests.Count is >= 1 and <= ZeroDownTracker.MaxFacts && AliveDests is >= 1 and <= 1000 && WindowSec is >= 10 and <= 600 && ReportId.Length == 32
        && Dests.All(d => d.Net.Length > 0 && d.Port is >= 1 and <= 65535 && d.Flows is >= 1 and <= 1000 && d.SilentSec is >= 1 and <= 86400 && (d.SeenFlows == 0 || d.SeenFlows >= d.Flows && d.SeenFlows <= 100_000));

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0)
    {
        var item = new JsonObject
        {
            ["kind"] = KindName, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform },
            ["sent_via"] = sentVia, ["server_id"] = Line.ServerId, ["product"] = Line.Product, ["observed_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["window_s"] = WindowSec, ["alive_dests"] = AliveDests,
            ["dests"] = new JsonArray(Dests.Select(d => { var o = new JsonObject { ["net"] = d.Net, ["port"] = d.Port, ["flows"] = d.Flows, ["silent_s"] = d.SilentSec }; if (d.SeenFlows > 0) o["seen_flows"] = d.SeenFlows; return (JsonNode)o; }).ToArray()),
        };
        if (Line.Via.Length > 0) item["via"] = Line.Via;
        if (NetworkToken.Length > 0) item["network_token"] = NetworkToken;
        if (KeyFp.Length > 0) item["key_fp"] = KeyFp;
        if (IpFamily.Length > 0) item["ip_family"] = IpFamily;
        return item;
    }
}
