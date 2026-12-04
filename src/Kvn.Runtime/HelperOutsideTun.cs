using System.Net;
using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// The helper core's own connection to its server never enters our TUN (2026-12-04). NaiveProxy and Hysteria dial their servers with their own sockets; under the TUN those packets used to be caught by the
/// adapter and handed back out by a `process_path → direct` rule. That path broke: in sing-box 1.14 on Windows the helper's TCP connection is only pre-matched to `direct` and never dialled (sing-box debug log
/// on win10 with the real NaiveProxy key: the first SYN at 2.75 s is not seen at all, the pre-match at 8.75 s leads nowhere, naive gives up with ERR_PROXY_CONNECTION_FAILED at 21 s), while the same key works in the
/// proxy mode; a field user saw exactly that (NaiveProxy and Hysteria fail in TUN, VLESS through Xray's loopback entrance works). Xray never had the problem because it reaches its server through a loopback inbound.
/// The fix is the TUN's own native field `route_exclude_address` (the same one «Мимо TUN» uses): Windows routes the server's addresses through the network card and the TUN never sees the helper's packets.
/// The process rule stays as the fallback (no address known) and for the WARP entry, whose hop must capture exactly that traffic (its rule points to the hop, not to `direct`: then nothing is excluded).
public static class HelperOutsideTun
{
    /// Adds every address of `serverAddresses` to the TUN inbound's `route_exclude_address` of `singboxConfig`. Returns how many were added; 0 when there is no TUN, no usable address, or the helper's rule leads
    /// somewhere else than `direct` (the WARP entry).
    public static int Apply(JsonObject singboxConfig, string helperExecutable, IEnumerable<string> serverAddresses)
    {
        var tun = (singboxConfig["inbounds"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => i["type"]?.ToString() == "tun"); if (tun is null) return 0;
        if (RuleOutbound(singboxConfig, helperExecutable) is { } outbound && outbound != "direct") return 0;
        var cidrs = serverAddresses.Select(a => IPAddress.TryParse(a, out var ip) ? ip : null).Where(ip => ip is not null && !IPAddress.IsLoopback(ip!))
            .Select(ip => ip!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"{ip}/128" : $"{ip}/32").Distinct().ToList();
        if (cidrs.Count == 0) return 0;
        var list = tun["route_exclude_address"] as JsonArray; if (list is null) { list = new JsonArray(); tun["route_exclude_address"] = list; }
        int added = 0; foreach (var c in cidrs) if (!list.Any(x => x?.ToString() == c)) { list.Add(c); added++; }
        return added;
    }

    /// The outbound of the route rule that names the helper's executable, or null when there is none.
    public static string? RuleOutbound(JsonObject singboxConfig, string helperExecutable) =>
        (singboxConfig["route"]?["rules"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r => r["process_path"] is JsonArray pp && pp.Any(x => string.Equals(x?.ToString(), helperExecutable, StringComparison.OrdinalIgnoreCase)))?["outbound"]?.ToString();
}
