using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// The ordinary Tailscale beside our TUN (2026-12-24). Two computers talk straight over UDP. Under the TUN those packets went through the VPN server, the straight way was lost and the computers fell back to a relay: measured on
/// win10 with the real Tailscale, 1 ms without the VPN and 323 ms through a relay in America with it, inside one home network. So the UDP of Tailscale goes past the VPN. Its login and its relays are TCP and keep the way through the
/// VPN: where they are blocked, Tailscale works because of it. Names stay with the DNS of the tunnel: the rule stands after the DNS hijack.
public static class TailscaleBeside
{
    const string Program = "tailscaled.exe";

    /// Puts the rule into the running config; nothing without a TUN, without an outbound of type `direct`, or when the person has a rule for the program.
    public static bool Apply(JsonObject config)
    {
        if ((config["inbounds"] as JsonArray)?.OfType<JsonObject>().Any(i => i["type"]?.ToString() == "tun") != true) return false;
        if ((config["outbounds"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => o["type"]?.ToString() == "direct")?["tag"]?.ToString() is not { Length: > 0 } direct) return false;
        if (config["route"]?["rules"] is not JsonArray rules || rules.OfType<JsonObject>().Any(Names)) return false;
        int at = 0; for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r && r["action"]?.ToString() is "sniff" or "hijack-dns") at = i + 1;
        rules.Insert(at, new JsonObject { ["process_name"] = new JsonArray((JsonNode?)Program), ["network"] = "udp", ["action"] = "route", ["outbound"] = direct });
        return true;
    }

    static bool Names(JsonObject rule) => rule["process_name"] switch
    {
        JsonArray many => many.Any(n => string.Equals(n?.ToString(), Program, StringComparison.OrdinalIgnoreCase)),
        JsonValue one => string.Equals(one.ToString(), Program, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}
