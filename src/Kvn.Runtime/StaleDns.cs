using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// A name the core has already asked for within the last day is answered at once with the address it had, and asked again behind (`optimistic` of sing-box). Replayed on the journals of one phone (39 files, 8746 questions over the network, 2026-12-30):
/// 70 % of the questions and 81 % of the waiting were for such names, the TTL of half of the answers is under a minute, and the new address was the old one or of the same network in 95 % of the cases; one question costs 72 ms, one in ten 260 ms
/// and more. Lives in the memory of the running core, so another start begins empty. The Android twin is in `RuntimeConfigBuilder`.
public static class StaleDns
{
    /// False turns it off as a whole.
    public static bool Enabled { get; set; } = true;
    public const string Timeout = "24h";

    /// Put into the config the core is started with; what the person wrote himself stays (the word itself, or a cache that is off or never expires, which the core refuses beside it).
    public static bool Apply(JsonObject config)
    {
        if (!Enabled || config["dns"] is not JsonObject dns || dns.ContainsKey("optimistic") || IsTrue(dns["disable_cache"]) || IsTrue(dns["disable_expire"])) return false;
        dns["optimistic"] = new JsonObject { ["enabled"] = true, ["timeout"] = Timeout }; return true;
    }
    static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var on) && on;
}
