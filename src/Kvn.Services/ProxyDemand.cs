using System.Text.Json;
namespace Kvn.Services;

/// Demand on the tunnel (port of `diagnostics/proxy_demand.py`): is anything downloading through the proxy right now? The smart check suspects a server of slowness only when the tunnel is really used: low speed
/// without demand is idle, not degradation. Pure; fed with the list of connections of the Clash API.
public static class ProxyDemand
{
    /// The programs of the app itself and of the cores: their downloads (the control measurement, the subscription refresh, the update check) are not the user's demand.
    public static IReadOnlySet<string> OwnProcessNames(string? ownExe = null)
    {
        var names = new HashSet<string> { "zapretkvn.exe", "xray.exe", "sing-box.exe", "tun2socks.exe", "hysteria.exe" };
        var own = ownExe ?? Environment.ProcessPath ?? ""; var exe = Path.GetFileName(own).Trim().ToLowerInvariant(); if (exe.Length > 0) names.Add(exe);
        return names;
    }

    /// Whether the connection went through the outbound `proxy`, by the whole chain of the Clash API.
    public static bool IsProxiedChain(JsonElement chains) => chains.ValueKind == JsonValueKind.Array && chains.EnumerateArray().Any(i => (i.ValueKind == JsonValueKind.String ? i.GetString()! : i.GetRawText()).ToLowerInvariant().Contains("proxy"));

    static string Basename(string path) { int i = path.LastIndexOfAny(new[] { '\\', '/' }); return i < 0 ? path : path[(i + 1)..]; }

    static bool TryInt(JsonElement e, out long value)
    {
        value = 0;
        switch (e.ValueKind)
        {
            case JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False: return true;
            case JsonValueKind.True: value = 1; return true;
            case JsonValueKind.Number: if (e.TryGetInt64(out value)) return true; if (e.TryGetDouble(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)) { value = (long)Math.Truncate(d); return true; } return false;
            case JsonValueKind.String: var raw = e.GetString()!; if (raw.Length == 0) return true; return long.TryParse(raw.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value);   // Python: `"" or 0` is 0, "  " is an error
            case JsonValueKind.Array: return e.GetArrayLength() == 0;
            case JsonValueKind.Object: return !e.EnumerateObject().Any();
            default: return false;
        }
    }

    /// Demand by the list of connections. `previous` is the state of the last poll `{id: (upload, download)}`, updated in place (closed connections are dropped). A new connection with non-zero counters counts as growing:
    /// it appeared and carried data after the last poll.
    public static (int Active, int Growing, double DownBps) Clash(JsonElement connections, Dictionary<string, (long Up, long Down)> previous, double elapsedSec, IReadOnlySet<string>? excluded = null)
    {
        excluded ??= OwnProcessNames(); int active = 0, growing = 0; long downDelta = 0; var seen = new HashSet<string>();
        if (connections.ValueKind == JsonValueKind.Array)
            foreach (var conn in connections.EnumerateArray())
            {
                if (conn.ValueKind != JsonValueKind.Object) continue;
                if (!conn.TryGetProperty("chains", out var chains) || !IsProxiedChain(chains)) continue;
                var meta = conn.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
                string processPath = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("processPath", out var pp) && pp.ValueKind == JsonValueKind.String ? pp.GetString()! : "";
                var exe = Basename(processPath).ToLowerInvariant(); if (exe.Length > 0 && excluded.Contains(exe)) continue;
                var id = conn.TryGetProperty("id", out var idp) && idp.ValueKind == JsonValueKind.String ? idp.GetString()! : (conn.TryGetProperty("id", out var idn) && idn.ValueKind is JsonValueKind.Number or JsonValueKind.True ? idn.ToString() : "");
                long up = 0, down = 0;
                if (conn.TryGetProperty("upload", out var u) && !TryInt(u, out up)) continue; if (conn.TryGetProperty("download", out var d) && !TryInt(d, out down)) continue;
                active++; if (id.Length == 0) continue; seen.Add(id);
                if (!previous.TryGetValue(id, out var prev)) { if (up + down > 0) { growing++; downDelta += down; } }
                else { if (up > prev.Up || down > prev.Down) growing++; downDelta += Math.Max(0, down - prev.Down); }
                previous[id] = (up, down);
            }
        foreach (var stale in previous.Keys.Where(k => !seen.Contains(k)).ToList()) previous.Remove(stale);
        return (active, growing, downDelta / Math.Max(0.001, elapsedSec));
    }
}
