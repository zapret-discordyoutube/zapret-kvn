using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// The short breaks of one line since the core was asked last (core patch line-pauses, `linepause.Report`): data went both ways, then for two seconds or more nothing came although we kept sending. `Steps`: 2-5, 5-10, 10-23 seconds and longer.
/// The same as Android `LinePauses`.
public sealed record LinePauses(int WatchedSec = 0, IReadOnlyList<int>? Steps = null, int UdpOnly = 0, int TcpOnly = 0, int BesideDead = 0, int BesideUnknown = 0, int Broken = 0, long LongestMs = 0, IReadOnlyList<SeenBreak>? Each = null)
{
    /// The breaks of five seconds and more one by one (core patch line-pauses-each); empty with a core that tells only sums.
    public IReadOnlyList<SeenBreak> Breaks => Each ?? Array.Empty<SeenBreak>();
    public IReadOnlyList<int> Step => Steps is { Count: 4 } ? Steps : new int[4]; public int Count => Step.Sum();
    public static LinePauses operator +(LinePauses a, LinePauses b) => new(a.WatchedSec + b.WatchedSec, a.Step.Zip(b.Step, (x, y) => x + y).ToList(), a.UdpOnly + b.UdpOnly, a.TcpOnly + b.TcpOnly, a.BesideDead + b.BesideDead, a.BesideUnknown + b.BesideUnknown, a.Broken + b.Broken, Math.Max(a.LongestMs, b.LongestMs), a.Breaks.Concat(b.Breaks).ToList());

    static SeenBreak One(JsonElement e) { long N(string k) => e.TryGetProperty(k, out var v) && v.TryGetInt64(out var n) ? n : 0; return new(N("from"), N("long"), e.TryGetProperty("broken", out var b) && b.ValueKind == JsonValueKind.True, (int)N("beside")); }

    /// The outbounds the core speaks of; empty: nothing was sent, or the text is not that report.
    public static IReadOnlyDictionary<string, LinePauses> Parse(string? text)
    {
        var found = new Dictionary<string, LinePauses>(); if (string.IsNullOrWhiteSpace(text)) return found;
        try
        {
            using var doc = JsonDocument.Parse(text); if (doc.RootElement.ValueKind != JsonValueKind.Object) return found;
            foreach (var line in doc.RootElement.EnumerateObject())
            {
                var o = line.Value; long N(string k) => o.TryGetProperty(k, out var v) && v.TryGetInt64(out var n) ? n : 0; var steps = o.GetProperty("steps").EnumerateArray().Select(x => x.GetInt32()).ToList(); if (steps.Count != 4) return new Dictionary<string, LinePauses>();
                found[line.Name] = new((int)N("watched"), steps, (int)N("udp_only"), (int)N("tcp_only"), (int)N("beside_dead"), (int)N("beside_unknown"), (int)N("broken"), N("longest"), o.TryGetProperty("each", out var each) && each.ValueKind == JsonValueKind.Array ? each.EnumerateArray().Select(One).ToList() : null);
            }
            return found;
        }
        catch (Exception x) when (x is JsonException or FormatException or InvalidOperationException or KeyNotFoundException) { return new Dictionary<string, LinePauses>(); }
    }
}

/// One silence of a line as the core saw it: when it began (unix ms), how long it was, whether the data never came back, what connections past the VPN said meanwhile (1 answered, -1 silent too, 0 there were none).
public sealed record SeenBreak(long FromMs, long LongMs, bool Broken, int Beside);

public sealed record LinePausesWindow(string ServerId, int WindowSec, LinePauses Pauses);

/// Gathers the numbers of a server for an hour. A window without a break is told too: it is the other half of the share. Seconds are monotonic.
public sealed class LinePausesTracker(double windowSec = 3600)
{
    public const int MinWindowSec = 60, MaxWindowSec = 7200; public const double ReadEverySec = 60;
    readonly Dictionary<string, LinePauses> _sums = new(); readonly object _gate = new(); double _startedAt = -1;
    public IReadOnlyList<LinePausesWindow> Observe(string serverId, LinePauses? pauses, double now)
    {
        lock (_gate) { if (_startedAt < 0) _startedAt = now; if (pauses is not null) _sums[serverId] = _sums.TryGetValue(serverId, out var sum) ? sum + pauses : pauses; return now - _startedAt >= windowSec ? TakeLocked(now) : Array.Empty<LinePausesWindow>(); }
    }
    public IReadOnlyList<LinePausesWindow> Take(double now) { lock (_gate) return TakeLocked(now); }
    IReadOnlyList<LinePausesWindow> TakeLocked(double now)
    {
        int seconds = _startedAt < 0 ? 0 : (int)Math.Min(MaxWindowSec, now - _startedAt); var windows = seconds < MinWindowSec ? new List<LinePausesWindow>() : _sums.Where(kv => kv.Value.WatchedSec > 0).Select(kv => new LinePausesWindow(kv.Key, seconds, kv.Value with { WatchedSec = Math.Min(kv.Value.WatchedSec, seconds) })).ToList();
        _sums.Clear(); _startedAt = -1; return windows;
    }
}

/// One `line_pauses` record of the intake contract (schema 1, c_m0ioo1n8ee 2026-12-31; owner: «системы должны даже короткие обрывы находить»). Numbers only: neither an address nor a site. `Transport`: grpc | ws | tcp | quic.
public sealed record LinePausesRecord(string ReportId, ServerRef Line, string KeyFp, long ObservedAtMs, LinePausesWindow Window, string Transport, string NetworkType, string AppVersion, string NetworkToken = "") : ILineFactRecord
{
    public const string KindName = "line_pauses"; public const int Schema = 1; public static readonly HashSet<string> Transports = new() { "grpc", "ws", "tcp", "quic" }; public string Kind => KindName; static readonly string[] Names = { "s2", "s5", "s10", "s23" };
    public bool IsValid => ReportId.Length == 32 && Window.WindowSec is >= LinePausesTracker.MinWindowSec and <= LinePausesTracker.MaxWindowSec && Transports.Contains(Transport) && UdpHourRecord.Networks.Contains(NetworkType) && Window.Pauses is var p && p.WatchedSec >= 0 && p.WatchedSec <= Window.WindowSec
        && p.UdpOnly + p.TcpOnly <= p.Count && p.BesideDead + p.BesideUnknown <= p.Count && p.Broken <= p.Count && (p.Count > 0 ? p.LongestMs >= 2000 : p.LongestMs == 0);   // one refused record refuses the whole batch

    /// The name of the contract for the transport of a line; AmneziaWG and WireGuard are plain UDP and are told as quic, the other datagram way.
    public static string TransportOf(string? transport) => transport?.ToLowerInvariant() switch { "grpc" or "gun" => "grpc", "ws" or "websocket" or "httpupgrade" => "ws", "quic" or "udp" or "kcp" or "mkcp" => "quic", _ => "tcp" };

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0)
    {
        var p = Window.Pauses; var pauses = new JsonObject(); for (int i = 0; i < 4; i++) pauses[Names[i]] = p.Step[i];
        var item = new JsonObject
        {
            ["kind"] = KindName, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform }, ["sent_via"] = sentVia, ["server_id"] = Line.ServerId, ["product"] = Line.Product,
            ["observed_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["window_s"] = Window.WindowSec, ["network_type"] = NetworkType, ["transport"] = Transport, ["watched_s"] = p.WatchedSec, ["pauses"] = pauses, ["udp_only"] = p.UdpOnly, ["tcp_only"] = p.TcpOnly,
            ["beside_dead"] = p.BesideDead, ["beside_unknown"] = p.BesideUnknown, ["broken"] = p.Broken, ["longest_s"] = p.LongestMs / 1000,
        };
        if (Line.Via.Length > 0) item["via"] = Line.Via; if (NetworkToken.Length > 0) item["network_token"] = NetworkToken; if (KeyFp.Length > 0) item["key_fp"] = KeyFp; return item;
    }
}
