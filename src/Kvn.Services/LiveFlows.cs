using System.Text.Json;
namespace Kvn.Services;

/// One live connection as the dashboard shows it: who opened it, where to, whether it goes through the tunnel and how fast it moves right now.
/// `Id` is the id the core gave the connection, so the same connection is the same bead from one reading to the next.
public sealed record LiveFlow(string Id, string Exe, string Host, bool Tunnel, long Up, long Down, double BytesPerSecond, double AgeSeconds);

/// Turns each reading of the Clash API `/connections` (the one reading the app already takes every two seconds; this class adds no request) into the list of live flows:
/// the speed of a connection is the change of its byte counters since the previous reading divided by the time between them; its age counts from the reading that first saw it.
/// The app's own cores are left out like in the per-program table, and only the busiest `max` connections are kept: the picture is a summary, not a table.
public sealed class LiveFlowTracker
{
    readonly Dictionary<string, (long Total, double At, double First)> _seen = new();

    public void Reset() => _seen.Clear();

    public IReadOnlyList<LiveFlow> Observe(JsonElement payload, double nowSeconds, int max = 14)
    {
        var result = new List<LiveFlow>(); var active = new HashSet<string>();
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var conn in list.EnumerateArray())
            {
                if (!conn.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) continue; var id = idEl.GetString()!;
                string exe = "", host = ""; JsonElement meta = default;
                if (conn.TryGetProperty("metadata", out meta) && meta.ValueKind == JsonValueKind.Object)
                {
                    var path = Str(meta, "processPath"); exe = path.Length > 0 ? ProcessTrafficCollector.BaseName(path) : ProcessTrafficCollector.NetworkDevice(meta);
                    host = Str(meta, "host"); if (host.Length == 0) host = Str(meta, "destinationIP");
                }
                if (ProcessTrafficCollector.IsOwnCore(exe.ToLowerInvariant())) continue;
                long up = Num(conn, "upload"), down = Num(conn, "download"), total = up + down; active.Add(id);
                double speed = 0, first = nowSeconds;
                if (_seen.TryGetValue(id, out var before)) { first = before.First; double dt = nowSeconds - before.At; if (dt > 0.05) speed = Math.Max(0, (total - before.Total) / dt); else speed = 0; }
                _seen[id] = (total, nowSeconds, first);
                bool tunnel = conn.TryGetProperty("chains", out var chains) && ProcessTrafficCollector.IsProxiedChain(chains);
                result.Add(new LiveFlow(id, exe.Length > 0 ? exe : "unknown", host, tunnel, up, down, speed, nowSeconds - first));
            }
        foreach (var gone in _seen.Keys.Where(k => !active.Contains(k)).ToList()) _seen.Remove(gone);
        return result.OrderByDescending(f => f.BytesPerSecond).ThenByDescending(f => f.Up + f.Down).Take(max).ToList();
    }

    static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Num(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
