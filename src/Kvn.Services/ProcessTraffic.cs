using System.Text.Json;
namespace Kvn.Services;

/// One program's traffic in the session so far (port of `ProcessTrafficSnapshot`). `Route`: proxy | direct | mixed.
public sealed record ProcessTrafficSnapshot(string Exe, long Upload, long Download, int Connections, int TotalConnections, string Route, long ProxyBytes, long DirectBytes, string TopHost, double DownSpeed, double UpSpeed);

/// Per-program traffic from the sing-box clash API `/connections` (port of `platform/windows/process_traffic_collector.py`): the owner of each connection is its `processPath`, the route is told by the whole chain
/// (a hybrid or a pool puts the node's tag first and `proxy` last, so ANY element with "proxy" means the tunnel). Bytes of a connection that closed are kept per program, so the total never goes down.
/// The state belongs to one session: call `Reset` on disconnect. The clock is passed in, so the speeds are proven on recorded sequences.
public sealed class ProcessTrafficCollector
{
    static readonly HashSet<string> Hidden = new(StringComparer.Ordinal) { "xray.exe", "sing-box.exe", "tun2socks.exe" };   // the app's own cores are not the user's traffic
    readonly Dictionary<string, string> _owner = new(); readonly Dictionary<string, int> _connTotal = new(); readonly Dictionary<string, (long Up, long Down)> _connBytes = new();
    readonly Dictionary<string, (long Up, long Down)> _closed = new(), _prevTotal = new(); double _prevTime;

    public void Reset() { _owner.Clear(); _connTotal.Clear(); _connBytes.Clear(); _closed.Clear(); _prevTotal.Clear(); _prevTime = 0; }

    /// The app's own cores are not the user's traffic (`Hidden`).
    public static bool IsOwnCore(string exe) => Hidden.Contains(exe);

    /// The Windows file name of a path (both separators): the app runs on Windows, whatever separator a core wrote.
    public static string BaseName(string path) { int i = Math.Max(path.LastIndexOf('\\'), Math.Max(path.LastIndexOf('/'), path.LastIndexOf(':'))); return i < 0 ? path : path[(i + 1)..]; }

    /// Did the connection go through the outbound `proxy`, by the whole chain of the clash API.
    public static bool IsProxiedChain(JsonElement chains) => chains.ValueKind == JsonValueKind.Array && chains.EnumerateArray().Any(c => PyStr(c).ToLowerInvariant().Contains("proxy"));
    static string PyStr(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.GetRawText();
    static long Num(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    static string Text(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    sealed class Entry { public long Up, Down; public int Conns; public HashSet<string> Routes = new(); public long ProxyBytes, DirectBytes; public Dictionary<string, long> Hosts = new(); public string Display = ""; }

    /// `payload` is the whole answer of `/connections`; `nowSeconds` a monotonic clock. Sorted by total traffic, the largest first.
    public List<ProcessTrafficSnapshot> Collect(JsonElement payload, double nowSeconds)
    {
        var active = new HashSet<string>(); var byProc = new Dictionary<string, Entry>(StringComparer.Ordinal); var order = new List<string>();
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var conn in list.EnumerateArray())
            {
                conn.TryGetProperty("metadata", out var meta); var processPath = Text(meta, "processPath");
                var exe = processPath.Length > 0 ? BaseName(processPath).ToLowerInvariant() : "unknown";
                if (Hidden.Contains(exe)) continue;
                if (!byProc.TryGetValue(exe, out var entry)) { entry = new Entry { Display = exe }; byProc[exe] = entry; order.Add(exe); }
                long up = Num(conn, "upload"), down = Num(conn, "download"), total = up + down; var id = Text(conn, "id");
                if (id.Length > 0)
                {
                    active.Add(id); if (!_owner.ContainsKey(id)) _connTotal[exe] = _connTotal.GetValueOrDefault(exe) + 1;
                    _owner[id] = exe; _connBytes[id] = (up, down);
                }
                entry.Up += up; entry.Down += down; entry.Conns++;
                // Route and the bytes per route. The chain runs from the leaf to the root.
                if (conn.TryGetProperty("chains", out var chains) && chains.ValueKind == JsonValueKind.Array && chains.GetArrayLength() > 0)
                {
                    if (IsProxiedChain(chains)) { entry.Routes.Add("proxy"); entry.ProxyBytes += total; } else { entry.Routes.Add("direct"); entry.DirectBytes += total; }
                }
                var host = Text(meta, "host"); if (host.Length == 0) host = Text(meta, "destinationIP");
                if (host.Length > 0) entry.Hosts[host] = entry.Hosts.GetValueOrDefault(host) + total;
                if (entry.Display == exe && processPath.Length > 0) entry.Display = BaseName(processPath);   // the original case for display
            }
        // A connection that vanished: its last bytes go to the closed total of its program.
        foreach (var id in _connBytes.Keys.Where(k => !active.Contains(k)).ToList())
        {
            var (up, down) = _connBytes[id]; _connBytes.Remove(id);
            if (_owner.Remove(id, out var owner)) { var prev = _closed.GetValueOrDefault(owner); _closed[owner] = (prev.Up + up, prev.Down + down); }
        }
        double dt = _prevTime > 0 ? Math.Max(0.5, nowSeconds - _prevTime) : 2.0; _prevTime = nowSeconds;
        var result = new List<ProcessTrafficSnapshot>();
        foreach (var exe in order)
        {
            var s = byProc[exe]; string route = s.Routes.Count > 1 ? "mixed" : s.Routes.Count == 1 ? s.Routes.First() : "direct";
            string top = ""; long best = long.MinValue; foreach (var (h, b) in s.Hosts) if (b > best) { best = b; top = h; }   // the first largest wins a tie, in the order of first appearance
            var closed = _closed.GetValueOrDefault(exe); long totalUp = s.Up + closed.Up, totalDown = s.Down + closed.Down;
            var prev = _prevTotal.GetValueOrDefault(exe); double upSpeed = Math.Max(0.0, (totalUp - prev.Up) / dt), downSpeed = Math.Max(0.0, (totalDown - prev.Down) / dt); _prevTotal[exe] = (totalUp, totalDown);
            result.Add(new ProcessTrafficSnapshot(s.Display, totalUp, totalDown, s.Conns, _connTotal.GetValueOrDefault(exe), route, s.ProxyBytes, s.DirectBytes, top, downSpeed, upSpeed));
        }
        return result.OrderByDescending(r => r.Upload + r.Download).ToList();   // OrderBy is stable, like Python's sort
    }
}
