using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// How long a UDP talk may be silent (owner 2026-12-31: a live connection is never cut by us). sing-box closes a socket by the kind of its traffic: STUN after 10 s, QUIC and DTLS after 30 s, the rest after 5 minutes. The beginning of a call IS STUN and DTLS, so a call where
/// both sides were quiet for a moment lost its socket, and with it the address the other side sends to. Every UDP socket gets the 5 minutes now; DNS and time questions keep 10 s, they are one question and one answer. A setting, no core patch; the same as Android `UdpPatience`.
public static class UdpPatience
{
    public const string Silence = "5m"; static readonly string[] Ports = { "1:52", "54:122", "124:65535" };
    static bool IsOwn(JsonNode? rule) => rule is JsonObject o && o["action"]?.ToString() == "route-options" && o["udp_timeout"] is not null && o["port_range"] is JsonArray;
    public static JsonObject Apply(JsonObject config)
    {
        if (config["route"] is not JsonObject route || route["rules"] is not JsonArray rules || rules.Any(IsOwn)) return config;
        rules.Insert(0, new JsonObject { ["network"] = "udp", ["port_range"] = new JsonArray(Ports.Select(p => (JsonNode?)p).ToArray()), ["action"] = "route-options", ["udp_timeout"] = Silence }); return config;
    }
}
