using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// The first bytes of a program travel in the request that opens a WebSocket line ("?ed=" of Xray), so a new connection needs one round trip less (owner 2026-12-29: «ws нужен людям в плохих регионах… его надо ускорить»). Measured through the
/// whole program on 14 live entries, 2026-12-30: 570-948 ms -> 434-677 ms. Only for the lines of our own service, whose servers are Xray and take it; a foreign server may answer 404. With it Xray cannot repeat a dial that failed (the bytes are
/// taken already), so the dials to a server go on for longer (`ServerGate`, core patch dial-race-longer). The Android twin is `WsEarlyData`.
public static class WsEarlyData
{
    /// False turns it off as a whole.
    public static bool Enabled { get; set; } = true;
    public const int Bytes = 2560;
    /// How long a connection to a server may take instead of 5 s; the limit of Xray for the whole start of a WebSocket line is 8 s.
    public const string ConnectTimeout = "7500ms";

    public static PlanNode Apply(PlanNode node)
    {
        if (!Enabled || node.Outbound["streamSettings"] is not JsonObject stream || stream["network"]?.ToString() != "ws") return node;
        var path = (stream["wsSettings"] as JsonObject)?["path"]?.ToString() ?? "/"; int mark = path.IndexOf('?'); if (mark >= 0 && path[(mark + 1)..].Split('&').Any(p => p.StartsWith("ed=", StringComparison.Ordinal))) return node;
        var outbound = (JsonObject)node.Outbound.DeepClone(); var copy = (JsonObject)outbound["streamSettings"]!; if (copy["wsSettings"] is not JsonObject) copy["wsSettings"] = new JsonObject();
        copy["wsSettings"]!["path"] = path + (mark < 0 ? "?" : "&") + "ed=" + Bytes;
        return node with { Outbound = outbound };
    }
}
