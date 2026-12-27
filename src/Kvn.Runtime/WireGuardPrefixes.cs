using System.Net;
using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// An address without a mask in a WireGuard/AmneziaWG config («Address = 172.16.0.2») is that one address, as in wg-quick and AmneziaWG: `/32`, for IPv6 `/128`. The Amnezia helper takes only the full form and refused such a server with
/// «invalid tunnel address» (issue 12 on the Forgejo of the project, 2026-11-18). Completed in the runtime copy, not at the import, so that the servers people already have start too. Android completes it at the import.
public static class WireGuardPrefixes
{
    /// Changes `endpoint` in place; true when something was completed.
    public static bool Complete(JsonObject endpoint)
    {
        bool changed = Complete(endpoint["address"] as JsonArray);
        if (endpoint["peers"] is JsonArray peers) foreach (var peer in peers) changed |= Complete((peer as JsonObject)?["allowed_ips"] as JsonArray);
        return changed;
    }

    static bool Complete(JsonArray? list)
    {
        bool changed = false; if (list is null) return false;
        for (int i = 0; i < list.Count; i++)
        {
            var text = list[i]?.ToString().Trim() ?? ""; if (text.Contains('/') || !IPAddress.TryParse(text, out var address)) continue;   // anything else is left for the engine to judge
            list[i] = text + (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "/128" : "/32"); changed = true;
        }
        return changed;
    }
}
