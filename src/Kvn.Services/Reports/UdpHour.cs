using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// What the core counted about the UDP packets of the NaiveProxy line since it was asked last (core patch udp-packet-numbers, `packetstats.Report`). `Wait`: packets that waited up to 20, 100, 500 ms and longer until the client took them; it reads too low, a
/// queue inside the client is not seen. The same as Android `UdpNumbers`.
public sealed record UdpNumbers(int Active = 0, int Opened = 0, int Failed = 0, int Reconnects = 0, int EndedClient = 0, int EndedIdle = 0, int EndedRemoved = 0, long BytesUp = 0, long BytesDown = 0, long PacketsUp = 0, long PacketsDown = 0,
    IReadOnlyList<long>? Wait = null, IReadOnlyList<int>? OpenMs = null, IReadOnlyList<int>? RttMs = null, int RttAsked = 0)
{
    const int MaxSamples = 1000; public IReadOnlyList<long> Waits => Wait is { Count: 4 } ? Wait : new long[4]; public IReadOnlyList<int> Opens => OpenMs ?? Array.Empty<int>(); public IReadOnlyList<int> Rtts => RttMs ?? Array.Empty<int>();
    public bool Any => Opened + Failed + PacketsUp > 0;
    public static UdpNumbers operator +(UdpNumbers a, UdpNumbers b) => new(b.Active, a.Opened + b.Opened, a.Failed + b.Failed, a.Reconnects + b.Reconnects, a.EndedClient + b.EndedClient, a.EndedIdle + b.EndedIdle, a.EndedRemoved + b.EndedRemoved, a.BytesUp + b.BytesUp, a.BytesDown + b.BytesDown,
        a.PacketsUp + b.PacketsUp, a.PacketsDown + b.PacketsDown, a.Waits.Zip(b.Waits, (x, y) => x + y).ToList(), a.Opens.Concat(b.Opens).Take(MaxSamples).ToList(), a.Rtts.Concat(b.Rtts).Take(MaxSamples).ToList(), a.RttAsked + b.RttAsked);

    /// null: the line counts no packets, or the text is not that report.
    public static UdpNumbers? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text); var o = doc.RootElement; if (o.ValueKind != JsonValueKind.Object) return null;
            static long N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0; List<long> L(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetInt64()).ToList() : new();
            var ended = o.TryGetProperty("ended", out var e) && e.ValueKind == JsonValueKind.Object ? e : default; long E(string k) => ended.ValueKind == JsonValueKind.Object ? N(ended, k) : 0;
            return new((int)N(o, "active"), (int)N(o, "opened"), (int)N(o, "failed"), (int)N(o, "reconnects"), (int)E("client"), (int)E("idle"), (int)E("removed"), N(o, "bytes_up"), N(o, "bytes_down"), N(o, "packets_up"), N(o, "packets_down"), L("wait"), L("open").Select(x => (int)x).ToList(), L("rtt").Select(x => (int)x).ToList(), (int)N(o, "rtt_asked"));
        }
        catch (Exception x) when (x is JsonException or FormatException or InvalidOperationException) { return null; }
    }
}

public sealed record UdpHourWindow(string ServerId, int WindowSec, UdpNumbers Numbers, int DownloadBesideSec);

/// Gathers the numbers of a server for an hour; a window without a socket is not told. Seconds are monotonic.
public sealed class UdpHourTracker(double windowSec = 3600)
{
    /// From `DownloadBytesPerSecond` on it is a download: a call waits behind it (2 Mbit/s). The round trip is asked for every `ProbeEverySec`, and only while a socket is open.
    public const int MinWindowSec = 60, MaxWindowSec = 7200; public const double DownloadBytesPerSecond = 250_000, ProbeEverySec = 180, ReadEverySec = 30;
    readonly Dictionary<string, UdpNumbers> _sums = new(); readonly object _gate = new(); double _beside, _startedAt = -1;
    public IReadOnlyList<UdpHourWindow> Observe(string serverId, UdpNumbers numbers, double besideSec, double now)
    {
        lock (_gate) { if (_startedAt < 0) _startedAt = now; _sums[serverId] = _sums.TryGetValue(serverId, out var sum) ? sum + numbers : numbers; _beside += besideSec; return now - _startedAt >= windowSec ? TakeLocked(now) : Array.Empty<UdpHourWindow>(); }
    }
    public IReadOnlyList<UdpHourWindow> Take(double now) { lock (_gate) return TakeLocked(now); }
    IReadOnlyList<UdpHourWindow> TakeLocked(double now)
    {
        int seconds = _startedAt < 0 ? 0 : (int)Math.Min(MaxWindowSec, now - _startedAt); var windows = seconds < MinWindowSec ? new List<UdpHourWindow>() : _sums.Where(kv => kv.Value.Any).Select(kv => new UdpHourWindow(kv.Key, seconds, kv.Value, Math.Clamp((int)_beside, 0, seconds))).ToList();
        _sums.Clear(); _beside = 0; _startedAt = -1; return windows;
    }
}

/// One `udp_hour` record of the intake contract (schema 1, agreed with the server side 2026-12-29; owner: «дальше после выпуска соберём логи и подумаем, как и что ускорить дальше»). Numbers only: neither an address nor a site nor the other end of a call.
public sealed record UdpHourRecord(string ReportId, ServerRef Line, string KeyFp, long ObservedAtMs, UdpHourWindow Window, string NetworkType, string AppVersion, string NetworkToken = "") : ILineFactRecord
{
    public const string KindName = "udp_hour"; public const int Schema = 1; public static readonly HashSet<string> Networks = new() { "wifi", "cellular", "ethernet", "other" }; public string Kind => KindName;
    public bool IsValid => ReportId.Length == 32 && Window.WindowSec is >= UdpHourTracker.MinWindowSec and <= UdpHourTracker.MaxWindowSec && Networks.Contains(NetworkType) && Window.Numbers.Any && Window.Numbers.Rtts.Count <= Window.Numbers.RttAsked;

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0)
    {
        var n = Window.Numbers; var item = new JsonObject
        {
            ["kind"] = KindName, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform }, ["sent_via"] = sentVia, ["server_id"] = Line.ServerId, ["product"] = Line.Product,
            ["observed_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["window_s"] = Window.WindowSec, ["network_type"] = NetworkType, ["opened"] = n.Opened, ["failed"] = n.Failed, ["reconnects"] = n.Reconnects,
            ["ended"] = new JsonObject { ["client"] = n.EndedClient, ["idle"] = n.EndedIdle, ["removed"] = n.EndedRemoved }, ["bytes_up"] = n.BytesUp, ["bytes_down"] = n.BytesDown, ["packets_up"] = n.PacketsUp, ["packets_down"] = n.PacketsDown,
            ["wait_ms"] = new JsonObject { ["le20"] = n.Waits[0], ["le100"] = n.Waits[1], ["le500"] = n.Waits[2], ["more"] = n.Waits[3] }, ["download_beside_s"] = Window.DownloadBesideSec,
        };
        if (Part(n.Opens, 50) is { } o50) { item["open_ms_p50"] = o50; item["open_ms_p95"] = Part(n.Opens, 95); }
        if (n.RttAsked > 0) { item["rtt_asked"] = n.RttAsked; item["rtt_answered"] = n.Rtts.Count; if (Part(n.Rtts, 50) is { } r50) { item["rtt_ms_p50"] = r50; item["rtt_ms_p95"] = Part(n.Rtts, 95); } }
        if (Line.Via.Length > 0) item["via"] = Line.Via; if (NetworkToken.Length > 0) item["network_token"] = NetworkToken; if (KeyFp.Length > 0) item["key_fp"] = KeyFp; return item;
    }
    static int? Part(IReadOnlyList<int> values, int percent) => values.Count == 0 ? null : values.Order().ElementAt(((values.Count - 1) * percent + 50) / 100);
}
