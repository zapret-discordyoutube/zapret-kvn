using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// UDP of a NaiveProxy line (owner 2026-12-28: «С юдп плохо работает и стримы лагают»). The stock client carries TCP only, so a packet has one way through it: inside a TCP stream that the exit takes apart (UDP over TCP version 2 of
/// sing). The service says which lines have such an exit (`LineNote.Packets`); every other line refuses packets, and the core tells the program so at the first one (tools/cores/core-patches/packet-refused.patch) instead of asking the
/// client on the loopback port each time. QUIC (443) and DNS (53) never go that way: both have TCP, which is faster than QUIC inside TCP. The same rules as Android `NaiveRuntimeOutbound` and the core's naive outbound there.
public static class NaivePackets
{
    /// Changes the `proxy` outbound of a NaiveProxy plan, before `NaiveTwin` copies it; false = the front is not the one the planner makes, nothing is changed.
    public static bool Apply(JsonObject plan, bool takesPackets)
    {
        if (plan["naive_sidecar"] is not JsonObject || plan["singbox_config"]?["outbounds"] is not JsonArray outbounds) return false;
        if (outbounds.OfType<JsonObject>().LastOrDefault(o => o["tag"]?.ToString() == "proxy" && o["type"]?.ToString() == "socks") is not { } proxy) return false;
        if (takesPackets) { proxy.Remove("network"); proxy["udp_over_tcp"] = new JsonObject { ["enabled"] = true, ["version"] = 2 }; proxy["udp_refused_ports"] = new JsonArray(53, 443); }
        else { proxy["network"] = "tcp"; proxy.Remove("udp_over_tcp"); proxy.Remove("udp_refused_ports"); }
        return true;
    }
}
