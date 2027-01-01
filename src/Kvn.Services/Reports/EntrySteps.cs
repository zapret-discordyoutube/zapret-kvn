using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// The steps of an attempt between «TCP is open» and «the line carries» (client-reports schema 9, agreed with the intake 2027-01-01). The clock is the one of `entry_answer_ms`, everything is about ONE connection, the first that opened; no address and no name
/// is in here. Only for VLESS, VMess and Trojan: the clock of NaiveProxy is another one on Windows, and a number with another meaning is worse than none. Same rules and cases as Android `EntrySteps`.
public sealed record EntrySteps(int? Dials = null, bool? Reused = null, long? TcpOpenMs = null, long? HelloBytes = null, long? TlsFirstMs = null, long? TlsDoneMs = null, string HelloKind = "")
{
    public const int MaxDials = 20; public const long MaxHello = 65_535;
    public static readonly HashSet<string> Kinds = new() { "chrome", "firefox", "safari", "edge", "random", "other" };
    public static readonly EntrySteps None = new(), OldConnection = new(Reused: true);
    public bool IsEmpty => this == None;
    public bool IsValid => new[] { TcpOpenMs, TlsFirstMs, TlsDoneMs }.All(ms => ms is null or (>= 0 and <= ReportContract.MaxElapsedMs)) && Dials is null or (>= 1 and <= MaxDials) && HelloBytes is null or (>= 1 and <= MaxHello)
        && (HelloKind.Length == 0 || Kinds.Contains(HelloKind)) && (Reused != true || this == OldConnection);

    /// The word for the fingerprint a config names; empty = the config says none.
    public static string KindOf(string named)
    {
        var word = named.Trim().ToLowerInvariant(); if (word.Length == 0) return ""; if (word is "randomized" or "randomizedalpn" or "randomizednoalpn") return "random"; if (Kinds.Contains(word)) return word;
        return Kinds.FirstOrDefault(k => k is not ("other" or "random") && word.StartsWith("hello" + k, StringComparison.Ordinal)) ?? "other";
    }

    /// The answer of the core (`GET /entry`, `steps`): sockets, 1 = an old connection, ms to TCP, bytes of the hello, ms to the first answer, ms to the end of the hello; -1 = did not come.
    public static EntrySteps OfCore(string text, string kind)
    {
        var parts = text.Trim().Split(' '); var n = new long[6]; if (parts.Length != 6) return None; for (int i = 0; i < 6; i++) if (!long.TryParse(parts[i], out n[i])) return None;
        if (n[1] == 1) return OldConnection; if (n[0] <= 0 && n[2] < 0) return None;   // nobody dialled: nothing is known
        static long? Ms(long v) => v < 0 ? null : Math.Min(v, ReportContract.MaxElapsedMs);
        return new(n[0] > 0 ? (int)Math.Min(n[0], MaxDials) : null, false, Ms(n[2]), n[3] > 0 ? Math.Min(n[3], MaxHello) : null, Ms(n[4]), Ms(n[5]), n[3] > 0 ? kind : "");
    }

    public void PutInto(JsonObject o)
    {
        if (Dials is { } d) o["dials"] = d; if (Reused is { } r) o["reused"] = r; if (TcpOpenMs is { } t) o["tcp_open_ms"] = t; if (HelloBytes is { } h) o["hello_bytes"] = h; if (TlsFirstMs is { } f) o["tls_first_ms"] = f; if (TlsDoneMs is { } e) o["tls_done_ms"] = e;
        if (HelloKind.Length > 0) o["hello_kind"] = HelloKind;
    }

    public static EntrySteps Parse(JsonObject o)
    {
        static long? N(JsonNode? node) => node is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;
        return new((int?)N(o["dials"]), o["reused"] is JsonValue r && r.TryGetValue<bool>(out var was) ? was : null, N(o["tcp_open_ms"]), N(o["hello_bytes"]), N(o["tls_first_ms"]), N(o["tls_done_ms"]), o["hello_kind"]?.ToString() ?? "");
    }
}
