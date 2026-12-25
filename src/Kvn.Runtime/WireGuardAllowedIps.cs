using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// AllowedIPs in the runtime copy of a WireGuard/AmneziaWG endpoint with ONE peer: every address of a family the list names. What goes into the VPN is decided by the route rules of the core, so the engine must not filter a second time: it has no peer for an address outside
/// the list and drops the packet, even before the first handshake. Found on 2026-12-25 with the real core: a page outside the list never opened, and nothing said why.
/// With several peers the list picks the peer and stays as it is. Android needs none of this: an imported config there sends into the tunnel only what the list names.
public static class WireGuardAllowedIps
{
    /// Changes `endpoint` in place; true when the list was changed.
    public static bool Widen(JsonObject endpoint)
    {
        if (endpoint["peers"] is not JsonArray { Count: 1 } peers || peers[0] is not JsonObject peer || peer["allowed_ips"] is not JsonArray list) return false;
        var listed = list.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToHashSet(); var wide = new List<string>();
        if (listed.Any(x => !x.Contains(':'))) wide.Add("0.0.0.0/0"); if (listed.Any(x => x.Contains(':'))) wide.Add("::/0");
        if (wide.Count == 0 || listed.SetEquals(wide)) return false;
        peer["allowed_ips"] = new JsonArray(wide.Select(x => (JsonNode?)x).ToArray()); return true;
    }
}
