using System.Text.Json.Nodes;
namespace Kvn.Cores;

public enum AmneziaEventKind { Log, Stats, RelayReady, AddressFamily, Fatal, Warning, HandshakeRetry, HandshakeFailed }

/// One control event of zapret-amnezia.exe. `Json` is the whole event (stats carry the peers' handshake times).
public sealed record AmneziaEvent(AmneziaEventKind Kind, string Stage, string Raw, JsonObject? Json);

/// The helper speaks JSON lines. Every event carries the identity it was started with (session generation, target generation, target ref):
/// an event of an older attempt is dropped by identity, never by timing. Pure: no process, no clock.
public sealed class AmneziaEventReader(long sessionGeneration, long targetGeneration, string targetRef)
{
    static readonly HashSet<string> FatalStages = new() { "core_error", "configure", "netstack", "start", "relay", "process", "bootstrap_dns", "observer" };
    static readonly HashSet<string> ReportedStages = new() { "destination_dns", "relay_connection", "udp" };

    /// Null: the event belongs to another attempt. A line that is not an event (a Go panic text, a stray write) is a plain log line:
    /// the unexpected-exit watch reports a dying helper, so a stray line must not kill a healthy tunnel.
    public AmneziaEvent? Read(string line)
    {
        JsonObject? e;
        try { e = JsonNode.Parse(line) as JsonObject; } catch (System.Text.Json.JsonException) { e = null; }
        if (e is null || e["stage"] is null) return new AmneziaEvent(AmneziaEventKind.Log, "output", line, null);
        var stage = e["stage"]!.ToString(); var raw = e["raw"]?.ToString() ?? "";
        // Decoder/process failures can precede reading the config identity: generation 0, empty ref, stage "process".
        bool preConfig = stage == "process" && Num(e["session_generation"]) == 0 && Num(e["target_generation"]) == 0 && (e["target_ref"]?.ToString() ?? "") == "";
        if (!preConfig && (Num(e["session_generation"]) != sessionGeneration || Num(e["target_generation"]) != targetGeneration || (e["target_ref"]?.ToString() ?? "") != targetRef)) return null;
        if (stage == "stats") return new AmneziaEvent(AmneziaEventKind.Stats, stage, raw, e);
        if (stage == "relay_ready") return new AmneziaEvent(AmneziaEventKind.RelayReady, stage, raw, e);
        if (stage == "address_family") return new AmneziaEvent(AmneziaEventKind.AddressFamily, stage, raw, e);
        if (FatalStages.Contains(stage)) return new AmneziaEvent(AmneziaEventKind.Fatal, stage, raw, e);
        if (ReportedStages.Contains(stage)) return new AmneziaEvent(AmneziaEventKind.Warning, stage, raw, e);
        if (stage == "core" && raw.Contains("Handshake did not complete", StringComparison.Ordinal))
            return new AmneziaEvent(raw.Contains("giving up", StringComparison.Ordinal) ? AmneziaEventKind.HandshakeFailed : AmneziaEventKind.HandshakeRetry, stage, raw, e);
        return new AmneziaEvent(AmneziaEventKind.Log, stage, raw, e);
    }

    static long Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : n is JsonValue d && d.TryGetValue<double>(out var x) ? (long)x : -1;

    /// A stats event proves the Noise handshake once any peer reports a handshake time.
    public static bool HandshakeDone(AmneziaEvent e) =>
        e.Kind == AmneziaEventKind.Stats && e.Json?["peers"] is JsonArray peers && peers.OfType<JsonObject>().Any(p => Num(p["last_handshake_time_sec"]) > 0);
}
