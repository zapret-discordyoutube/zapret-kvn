using System.Text.Json;
using Kvn.Outage;
namespace Kvn.Services;

/// The connections of the main server for `SilentLine`, from the reading of the Clash API `/connections` the app takes anyway. The API lists only open connections: one that is gone is handed on once as closed.
public sealed class SilentLineReader
{
    readonly SilentLine _rule = new(); readonly SickExit _sick = new(); Dictionary<string, LineFlow> _open = new(); string _line = "";

    /// What `SickExit` said about the same reading.
    public SilentLineAlarm? Sick { get; private set; }

    /// `ofLine`: does this chain of outbounds end in the main server. `line`: that server; another one starts over. `now`: monotonic milliseconds.
    public SilentLineAlarm? Observe(JsonElement root, string line, Func<IReadOnlyList<string>, bool> ofLine, long now)
    {
        if (line != _line) { _rule.Reset(); _sick.Reset(); _open = new(); _line = line; }
        var open = new Dictionary<string, LineFlow>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var c in list.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("metadata", out var m) || m.ValueKind != JsonValueKind.Object || Str(m, "network") != "tcp") continue;
                var id = Str(c, "id"); if (id.Length == 0 || !c.TryGetProperty("chains", out var chains) || !ProcessTrafficCollector.IsProxiedChain(chains)) continue;
                if (!ofLine(chains.EnumerateArray().Select(x => x.ToString()).ToList())) continue;
                var destination = Str(m, "host") is { Length: > 0 } host ? host : Str(m, "destinationIP");
                open[id] = new(id, destination, _open.TryGetValue(id, out var known) ? known.CreatedAt : now, 0, Num(c, "upload"), Num(c, "download"));
            }
        var flows = open.Values.Concat(_open.Values.Where(f => !open.ContainsKey(f.Id)).Select(f => f with { ClosedAt = now })).ToList(); _open = open;
        Sick = SickExit.Enabled ? _sick.Observe(flows, now) : null; return _rule.Observe(flows, now);
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
