using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Services.Sharing;
namespace Kvn.Services.Reports;

public enum Outcome { Connected, Failed, Cancelled }
public sealed record AppIdentity(string Name, string Version, string Platform);
/// `Via`: «... через Россию» lines (vpnbot «via live» 2026-11-19): a neutral 10-hex key of the relay node the line dials; the report carries it so vpnbot keeps such attempts out of the target's own verdict.
public sealed record ServerRef(string ServerId, string Product, string Via = "");
public sealed record ForeignServer(string Host, string Protocol, string Name = "");
/// `ServerBypass` (Windows, intake since 2026-12-18 22:46 MSK): the Zapret rule on the VPN server — a strategy id, "off", or "dropped" (the app took it away because the tunnel answered only without it).
public sealed record ReportSettings(string? Mode = null, string? Dns = null, string? Masking = null, bool? QuicBlocked = null, bool? Ipv6 = null, bool? WarpEntry = null, string? ServerBypass = null);
public sealed record AttemptDetails(string? ServerIp = null, int? Port = null, string? Transport = null, string? Security = null, string? NetworkType = null, ReportSettings? Settings = null, IReadOnlyList<(string, string)>? Versions = null, int? WarpRetries = null);

/// One attempt in the device queue; install id and `sent_via` are added when sent. `Complete` (vpnbot «completion live» 2026-11-19): false = the first copy, sent at once while the path check runs; true = the same report_id whole,
/// after the check; null = a report that is final at once.
public sealed record AttemptRecord(string ServerId, string Product, Outcome Outcome, string FailedStep, string Detail, long ElapsedMs, long AttemptedAtMs, string NetworkToken, ForeignServer? Foreign = null, AttemptDetails? Details = null,
    string ReportId = "", string Via = "", string Carrier = "", string CoreCode = "", IReadOnlyList<(string Probe, Check Check)>? Checks = null, bool? Complete = null, LineFacts? Line = null)
{
    public LineFacts LineOrEmpty => Line ?? new LineFacts();
    public AttemptDetails DetailsOrEmpty => Details ?? new AttemptDetails();
    public IReadOnlyList<(string Probe, Check Check)> ChecksOrEmpty => Checks ?? Array.Empty<(string, Check)>();
    /// Schema 4 (vpnbot 2026-12-03) carries the reports v4 fields; a live schema never changes, so every report goes as 4 once they are live.
    public int Schema => Carrier.Length > 0 ? (ReportChecks.V4Live ? (LineOrEmpty.Attempt is { Steps.IsEmpty: false } ? ReportContract.SchemaV9 : LineOrEmpty.Attempt is { IsEmpty: false } ? ReportContract.SchemaV7 : LineOrEmpty.Phase.Length > 0 ? ReportContract.SchemaV6 : LineOrEmpty.SharedDevices is not null ? ReportContract.SchemaV5 : ReportContract.SchemaV4) : ReportContract.Schema) : ReportContract.LegacySchema;
}

public sealed record ServerVerdict(string Detail, string Level, string Confidence, string Text);
public enum SendAction { Remove, Drop, KeepAndStop, TryOtherPath }

/// The report contract, the server-id header, the attempt outcome, queue and token (port of `client_reports/contract.py`). Everything here is pure; the same rules as the Android module `client-reports` (both apps must send what vpnbot
/// `client_reports/contract.py` admits, because one field outside it refuses the whole batch).
public static class ReportContract
{
    public const int MaxSharedDevices = 64;
    public const int Schema = 3, SchemaV4 = 4, SchemaV5 = 5, SchemaV6 = 6, SchemaV7 = 7, SchemaV9 = 9, LegacySchema = 2, MaxBatch = 50, MaxHeaderChars = 16 * 1024, MaxInflatedBytes = 512 * 1024, MaxForeignName = 64, MaxWarpRetries = 100, MaxVerdictText = 300;
    public const long MaxElapsedMs = 600_000, MaxAgeMs = 7L * 24 * 3600 * 1000;
    const long FreshnessMarginMs = 3600 * 1000, ClockAheadMs = 5 * 60 * 1000;
    /// A catalogue product word as the zapret-server-ids header names it. The app keeps no product list (vpnbot coordinator 2026-12-03, owner rules «one protocol list» and «a new protocol added quickly»): the header's word goes
    /// into the report as given and vpnbot checks it against its catalogue at ingest. A fixed list here dropped every NaiveProxy entry, so no report of ours ever named a Naive server.
    public static bool IsProduct(string? value) => value is not null && Full(ProductRe, value);
    static readonly Regex ProductRe = new("^[a-z0-9]{1,16}$", RegexOptions.Compiled);
    /// The products <see cref="ProductsForScheme"/> can name; an entry of any other product is passed through unchecked.
    public static readonly HashSet<string> MappedProducts = new() { "vless", "hysteria2", "naive", "wireguard", "awg" };
    public static readonly string[] Steps = { "resolve", "connect", "handshake", "auth", "tunnel", "request" };
    public const string SentDirect = "direct", SentTunnel = "tunnel", ServerIdsHeader = "zapret-server-ids", RowCapsHeader = "zapret-row-caps";
    static readonly Regex InstallId = new("^[0-9a-f]{32}$", RegexOptions.Compiled), ReportIdRe = new("^[0-9a-f]{32}$", RegexOptions.Compiled), RelayKey = new("^[0-9a-f]{10}$", RegexOptions.Compiled), ServerIdRe = new("^[a-z0-9_-]{1,64}$", RegexOptions.Compiled),
        CodeRe = new("^[a-z][a-z0-9_]{0,47}$", RegexOptions.Compiled), VersionRe = new("^[0-9A-Za-z.+-]{1,32}$", RegexOptions.Compiled), NameRe = new("^[a-z][a-z0-9_-]{0,31}$", RegexOptions.Compiled), NetworkTokenRe = new("^[A-Za-z0-9_.-]{1,256}$", RegexOptions.Compiled),
        ShortRe = new("^[a-z0-9]{1,16}$", RegexOptions.Compiled), SettingRe = new("^[a-z0-9_]{1,24}$", RegexOptions.Compiled), VersionValueRe = new("^[0-9A-Za-z.+_-]{1,32}$", RegexOptions.Compiled), HostNameRe = new("^[A-Za-z0-9.-]{1,253}$", RegexOptions.Compiled),
        PseudoRe = new(@"^(\d+\.\d+\.\d+)-0\.\d{14}-([0-9a-f]{12})$", RegexOptions.Compiled);
    // .NET `$` matches before a trailing \n: the patterns above are anchored with \z semantics through this helper
    static bool Full(Regex r, string text) { var m = r.Match(text); return m.Success && m.Length == text.Length; }
    public static readonly HashSet<string> NetworkTypes = new() { "wifi", "cellular", "ethernet", "other" }, Modes = new() { "tun", "proxy" }, VersionKeys = new() { "os", "xray", "hysteria", "singbox", "amnezia" };
    public static readonly string[] SettingKeys = { "mode", "dns", "masking", "quic_blocked", "ipv6", "warp_entry" };

    public static bool IsIpLiteral(string? value) => !string.IsNullOrEmpty(value) && !value.Contains('%') && ShareProtocol.ParseStrict(value) is not null;

    static bool IsControlOrFormat(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;
    static string StripControl(string text) { var sb = new StringBuilder(); foreach (var r in text.EnumerateRunes()) if (!IsControlOrFormat(r)) sb.Append(r.ToString()); return sb.ToString(); }
    static string PyStrip(string s) => s.Trim();
    static string CutCodePoints(string s, int n) { var runes = s.EnumerateRunes().Take(n); var sb = new StringBuilder(); foreach (var r in runes) sb.Append(r.ToString()); return sb.ToString(); }

    /// A foreign server (outside the service's subscriptions): sent by itself, address included (owner 2026-11-19). Null when it does not fit the contract.
    public static ForeignServer? ForeignOf(string? host, string? protocol, string? name)
    {
        var clean = CutCodePoints(PyStrip(StripControl(name ?? "")), MaxForeignName); var h = PyStrip(host ?? "").Trim('[', ']').ToLowerInvariant();
        var candidate = new ForeignServer(h, (protocol ?? "").ToLowerInvariant(), clean); return IsValidForeign(candidate) ? candidate : null;
    }

    public static bool IsValidForeign(ForeignServer f)
    {
        bool hostOk = IsIpLiteral(f.Host) || (Full(HostNameRe, f.Host) && f.Host.Any(char.IsLetter));
        return hostOk && Full(ShortRe, f.Protocol) && f.Name.EnumerateRunes().Count() <= MaxForeignName && !f.Name.EnumerateRunes().Any(IsControlOrFormat);
    }

    static readonly System.Text.RegularExpressions.Regex BypassRe = new("^[a-z0-9_-]{1,16}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    public static ReportSettings? CleanedSettings(ReportSettings s)
    {
        var r = new ReportSettings(s.Mode is not null && Modes.Contains(s.Mode) ? s.Mode : null, !string.IsNullOrEmpty(s.Dns) && Full(SettingRe, s.Dns) ? s.Dns : null, !string.IsNullOrEmpty(s.Masking) && Full(SettingRe, s.Masking) ? s.Masking : null, s.QuicBlocked, s.Ipv6, ReportChecks.WarpLive ? s.WarpEntry : null,
            s.ServerBypass is { } b && (b is "off" or "dropped" || Full(BypassRe, b)) ? b : null);
        return r == new ReportSettings() ? null : r;
    }

    /// Schema 2 details, all optional: a bad value drops out instead of losing the report.
    public static AttemptDetails Cleaned(AttemptDetails d)
    {
        var ip = (d.ServerIp ?? "").Trim().Trim('[', ']'); var transport = (d.Transport ?? "").ToLowerInvariant(); var security = (d.Security ?? "").ToLowerInvariant();
        return new AttemptDetails(IsIpLiteral(ip) ? ip : null, d.Port is > 0 and < 65536 ? d.Port : null, Full(ShortRe, transport) ? transport : null, Full(ShortRe, security) ? security : null, d.NetworkType is not null && NetworkTypes.Contains(d.NetworkType) ? d.NetworkType : null,
            d.Settings is null ? null : CleanedSettings(d.Settings), (d.Versions ?? Array.Empty<(string, string)>()).Where(v => VersionKeys.Contains(v.Item1) && Full(VersionValueRe, v.Item2)).OrderBy(v => v.Item1, StringComparer.Ordinal).ThenBy(v => v.Item2, StringComparer.Ordinal).ToList(),
            ReportChecks.WarpLive && d.WarpRetries is >= 0 and <= MaxWarpRetries ? d.WarpRetries : null);
    }

    /// `app/v2.14.0` -> `2.14.0`, `module@v3.1.x` -> `3.1.x`, a Go pseudo-version -> `base-commit`.
    public static string? ShortVersion(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null; var text = PyStrip(value); text = text[(text.LastIndexOf('@') + 1)..]; text = text[(text.LastIndexOf('/') + 1)..]; if (text.StartsWith('v')) text = text[1..];
        var pseudo = PseudoRe.Match(text); if (pseudo.Success && pseudo.Length == text.Length) text = $"{pseudo.Groups[1].Value}-{pseudo.Groups[2].Value}";
        if (text.Length > 32) text = text[..32]; return text.Length > 0 && Full(VersionValueRe, text) ? text : null;
    }

    public static string NewReportId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public static bool IsServerId(string? v) => Full(ServerIdRe, v ?? ""); public static bool IsRelayKey(string? v) => Full(RelayKey, v ?? "");
    public static bool IsInstallId(string? v) => Full(InstallId, v ?? ""); public static bool IsNetworkToken(string? v) => Full(NetworkTokenRe, v ?? "");
    public static bool IsAppIdentity(AppIdentity a) => Full(NameRe, a.Name) && Full(VersionRe, a.Version) && Full(NameRe, a.Platform);

    static bool DetailsEqual(AttemptDetails a, AttemptDetails b) => DetailsJson(a).ToJsonString() == DetailsJson(b).ToJsonString();

    public static bool IsValid(AttemptRecord r)
    {
        bool ours = Full(ServerIdRe, r.ServerId) && IsProduct(r.Product);
        if (r.Foreign is null && !ours) return false;
        if (r.Foreign is not null && (r.ServerId.Length > 0 || r.Product.Length > 0 || !IsValidForeign(r.Foreign))) return false;
        if (!DetailsEqual(r.DetailsOrEmpty, Cleaned(r.DetailsOrEmpty))) return false;
        if (r.ElapsedMs < 0 || r.ElapsedMs > MaxElapsedMs) return false; if (r.AttemptedAtMs <= 0) return false;
        if (r.Detail.Length > 0 && !Full(CodeRe, r.Detail)) return false; if (r.NetworkToken.Length > 0 && !IsNetworkToken(r.NetworkToken)) return false; if (r.ReportId.Length > 0 && !Full(ReportIdRe, r.ReportId)) return false;
        if (r.Via.Length > 0 && (r.Foreign is not null || !Full(RelayKey, r.Via))) return false;
        // reports v4: schema 3 only, and only once vpnbot admits the fields; a link to itself is no link
        if (!r.LineOrEmpty.IsEmpty && (!ReportChecks.V4Live || r.Carrier.Length == 0 || !r.LineOrEmpty.IsValid || (r.LineOrEmpty.PrevReportId.Length > 0 && r.LineOrEmpty.PrevReportId == r.ReportId))) return false;
        if (r.LineOrEmpty.Phase == LineFacts.Running && r.Outcome != Outcome.Failed) return false;
        if (r.Carrier.Length > 0)
            // schema 3: no app verdict, only facts
            return ReportChecks.Carriers.Contains(r.Carrier) && r.FailedStep.Length == 0 && r.Detail.Length == 0 && r.CoreCode == ReportChecks.CoreCodeOf(r.CoreCode) && r.ChecksOrEmpty.Count <= ReportChecks.Probes.Length && ReportChecks.AreValidChecks(r.ChecksOrEmpty)
                && (r.Complete is null || r.ReportId.Length > 0);
        if (r.CoreCode.Length > 0 || r.ChecksOrEmpty.Count > 0 || r.Complete is not null) return false;
        return r.Outcome == Outcome.Failed ? Steps.Contains(r.FailedStep) : r.FailedStep.Length == 0;
    }

    public static bool IsFresh(AttemptRecord r, long nowMs) => nowMs - r.AttemptedAtMs < MaxAgeMs - FreshnessMarginMs && r.AttemptedAtMs - nowMs < ClockAheadMs;

    /// `2026-11-19T12:34:56Z`: ISO-8601 with a zone, whole seconds.
    public static string IsoUtc(long epochMs) => DateTimeOffset.FromUnixTimeSeconds(Math.DivRem(epochMs, 1000, out var rem) - (rem < 0 ? 1 : 0)).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    static string OutcomeText(Outcome o) => o switch { Outcome.Connected => "connected", Outcome.Failed => "failed", _ => "cancelled" };
    static Outcome OutcomeOf(string s) => s switch { "connected" => Outcome.Connected, "failed" => Outcome.Failed, "cancelled" => Outcome.Cancelled, _ => throw new FormatException() };

    public static JsonObject CheckJson(Check c) { var o = new JsonObject { ["r"] = c.R, ["ms"] = c.Ms }; if (c.B is not null) o["b"] = c.B; if (c.Same is not null) o["same"] = c.Same; return o; }


    /// The body of `POST /v1/reports`: exactly the contract's fields. `clockOffsetMs` is the ingest's clock minus ours: `attempted_at` goes in the ingest's time, so a PC clock running ahead is not refused as «in the future» (vpnbot 2026-11-20).
    /// `sentOffsets`: the offset a report_id was already accepted with, so its completion copy carries the very same `attempted_at`.
    public static string BatchJson(string installId, AppIdentity app, IReadOnlyList<AttemptRecord> records, string sentVia, long clockOffsetMs = 0, IReadOnlyDictionary<string, long>? sentOffsets = null)
    {
        if (!IsInstallId(installId) || !IsAppIdentity(app)) throw new ArgumentException("install_id or app");
        if (sentVia is not (SentDirect or SentTunnel) || records.Count is < 1 or > MaxBatch) throw new ArgumentException("sent_via or batch size");
        var reports = new JsonArray();
        foreach (var r in records)
        {
            if (!IsValid(r)) throw new ArgumentException("record");
            var item = new JsonObject { ["schema"] = r.Schema, ["install_id"] = installId, ["app"] = new JsonObject { ["name"] = app.Name, ["version"] = app.Version, ["platform"] = app.Platform } };
            if (r.Foreign is null) { item["server_id"] = r.ServerId; item["product"] = r.Product; if (r.Via.Length > 0) item["via"] = r.Via; }
            else { var f = new JsonObject { ["host"] = r.Foreign.Host, ["protocol"] = r.Foreign.Protocol }; if (r.Foreign.Name.Length > 0) f["name"] = r.Foreign.Name; item["foreign"] = f; }
            item["outcome"] = OutcomeText(r.Outcome);
            if (r.Carrier.Length > 0)
            {
                item["carrier"] = r.Carrier; if (r.CoreCode.Length > 0) item["core_code"] = r.CoreCode;
                if (r.ChecksOrEmpty.Count > 0) { var c = new JsonObject(); foreach (var (probe, check) in r.ChecksOrEmpty) c[probe] = CheckJson(check); item["checks"] = c; }
                if (r.Complete is not null) item["complete"] = r.Complete;
                foreach (var kv in LineJson(r.LineOrEmpty)) item[kv.Key] = kv.Value?.DeepClone();
            }
            else { if (r.Outcome == Outcome.Failed) item["failed_step"] = r.FailedStep; if (r.Detail.Length > 0) item["detail"] = r.Detail; }
            item["elapsed_ms"] = r.ElapsedMs;
            long offset = r.ReportId.Length > 0 && sentOffsets is not null && sentOffsets.TryGetValue(r.ReportId, out var o) ? o : clockOffsetMs;
            item["attempted_at"] = IsoUtc(r.AttemptedAtMs + offset); item["sent_via"] = sentVia;
            if (r.NetworkToken.Length > 0) item["network_token"] = r.NetworkToken; if (r.ReportId.Length > 0) item["report_id"] = r.ReportId;
            foreach (var kv in DetailsJson(r.DetailsOrEmpty)) item[kv.Key] = kv.Value?.DeepClone();
            reports.Add(item);
        }
        return PyJson.Dumps(new JsonObject { ["reports"] = reports }, ensureAscii: false);
    }

    /// The reports v4 fields of a record, by their contract names; only known values.
    public static JsonObject LineJson(LineFacts l)
    {
        var o = new JsonObject(); if (l.KeyFp.Length > 0) o["key_fp"] = l.KeyFp; if (l.IpFamily.Length > 0) o["ip_family"] = l.IpFamily; if (l.PrevReportId.Length > 0) o["prev_report_id"] = l.PrevReportId; if (l.CoreErr.Length > 0) o["core_err"] = l.CoreErr;
        if (l.Notice.Length > 0) o["notice"] = l.Notice; if (l.NoticeStage.Length > 0) o["notice_stage"] = l.NoticeStage;
        if (l.SharedDevices is { } shared) o["shared_devices"] = shared; if (l.Phase.Length > 0) o["phase"] = l.Phase; if (l.Attempt is { IsEmpty: false } around) o["attempt"] = around.Json();
        return o;
    }

    /// The optional schema 2 fields: only known values (absent = unknown).
    public static JsonObject DetailsJson(AttemptDetails d)
    {
        var o = new JsonObject();
        if (d.ServerIp is not null) o["server_ip"] = d.ServerIp; if (d.Port is not null) o["port"] = d.Port; if (d.Transport is not null) o["transport"] = d.Transport; if (d.Security is not null) o["security"] = d.Security;
        if (d.NetworkType is not null) o["network_type"] = d.NetworkType; if (d.WarpRetries is not null) o["warp_retries"] = d.WarpRetries;
        if (d.Settings is not null)
        {
            var s = new JsonObject(); void Put(string k, object? v) { if (v is not null) s[k] = JsonValue.Create(v); }
            Put("mode", d.Settings.Mode); Put("dns", d.Settings.Dns); Put("masking", d.Settings.Masking); Put("quic_blocked", d.Settings.QuicBlocked); Put("ipv6", d.Settings.Ipv6); Put("warp_entry", d.Settings.WarpEntry); Put("server_bypass", d.Settings.ServerBypass); o["settings"] = s;
        }
        if (d.Versions is { Count: > 0 }) { var v = new JsonObject(); foreach (var (k, val) in d.Versions) v[k] = val; o["versions"] = v; }
        return o;
    }

    static object? Plain(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? d : null) : null;

    /// The details of a queue line or an app-error file, cleaned (`_details_from`).
    public static AttemptDetails DetailsFromQueue(JsonObject data) => DetailsFrom(data);

    static AttemptDetails DetailsFrom(JsonObject data)
    {
        int? Int(string key) => Plain(data[key]) is long l && data[key]!.GetValueKind() == JsonValueKind.Number ? (l is >= int.MinValue and <= int.MaxValue ? (int)l : -1) : null;   // a wrong type drops out in `Cleaned`
        string? Str(JsonNode? n) => Plain(n) as string;
        ReportSettings? settings = null;
        if (data["settings"] is JsonObject so && so.Count > 0)
        {
            bool? B(string key) => Plain(so[key]) is bool b ? b : null;
            settings = new ReportSettings(Str(so["mode"]), Str(so["dns"]), Str(so["masking"]), B("quic_blocked"), B("ipv6"), B("warp_entry"), Str(so["server_bypass"]));
        }
        var versions = new List<(string, string)>();
        if (data["versions"] is JsonObject vo) foreach (var kv in vo) if (Plain(kv.Value) is string s) versions.Add((kv.Key, s));
        return Cleaned(new AttemptDetails(Str(data["server_ip"]), Int("port"), Str(data["transport"]), Str(data["security"]), Str(data["network_type"]), settings, versions, Int("warp_retries")));
    }

    // ---- the row capability header ----

    /// `zapret-row-caps: <server_id>=v4,v6; <server_id>=v4` (vpnbot, live since 2026-12-03 18:29Z): the address families each row of the subscription carries, IPv4 first. The family set is closed
    /// (`v4`/`v6`, also spelled `ipv4`/`ipv6`); an unknown word is ignored, a malformed entry is skipped. The header is absent when no row carries IPv6 (= every row IPv4 only). Returns the server ids whose
    /// row carries IPv6.
    public static HashSet<string> ParseRowCaps(string? value)
    {
        var v6 = new HashSet<string>(StringComparer.Ordinal); var raw = value ?? ""; if (raw.Length == 0 || raw.Length > MaxHeaderChars) return v6;
        foreach (var entry in raw.Split(';'))
        {
            var eq = entry.IndexOf('='); if (eq <= 0) continue;
            var id = entry[..eq].Trim(); if (id.Length == 0) continue;
            var families = entry[(eq + 1)..].Split(',').Select(f => f.Trim().ToLowerInvariant()).ToList();
            if (families.Any(f => f is "v6" or "ipv6")) v6.Add(id);
        }
        return v6;
    }

    // ---- the server-id header ----

    /// `zapret-server-ids`: unpadded base64url of zlib (RFC 1950) JSON `{"<link name>": {"server_id", "product"}}`. A large VLESS map is ~111 KB uncompressed, the server keeps the value at or below 14 336 chars. Entries outside the contract
    /// are skipped; a malformed value gives no map. The id is never guessed from the name: a server without an entry is not reported.
    public static Dictionary<string, ServerRef> ParseServerIds(string? value)
    {
        var none = new Dictionary<string, ServerRef>();
        if (ServerIdRoot(value) is not { } map) return none;
        var result = new Dictionary<string, ServerRef>();
        foreach (var kv in map) { if (kv.Key.Trim().Length == 0 || kv.Value is not JsonObject entry) continue; var reference = ServerIdEntry(entry); if (reference is not null) result[kv.Key] = reference; }
        return result;
    }

    static JsonObject? ServerIdRoot(string? value)
    {
        var raw = PyStrip(value ?? ""); if (raw.Length == 0 || raw.Length > MaxHeaderChars) return null;
        JsonNode? root;
        try
        {
            var text = raw.TrimEnd('='); var compressed = PyUrlsafeB64Decode(text + new string('=', (4 - text.Length % 4) % 4));   // the padding is counted on the text as it is, bad characters included, like Python does
            using var input = new MemoryStream(compressed); using var z = new ZLibStream(input, CompressionMode.Decompress); using var output = new MemoryStream(); var buffer = new byte[16 * 1024]; int n;
            while ((n = z.Read(buffer, 0, buffer.Length)) > 0) { output.Write(buffer, 0, n); if (output.Length > MaxInflatedBytes) return null; }
            root = JsonNode.Parse(new UTF8Encoding(false, true).GetString(output.ToArray()));
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or JsonException or DecoderFallbackException or IOException) { return null; }
        return root as JsonObject;
    }

    /// The optional `weight` of a line in the same header, 0..100 (vpnbot 2026-12-25): how much of the load the service wants there, see `LineWeights`. Kept apart from the ids: it changes with the load, the server does not.
    public static Dictionary<string, int> ParseLineWeights(string? value)
    {
        var result = new Dictionary<string, int>(); if (ServerIdRoot(value) is not { } map) return result;
        foreach (var kv in map) if (kv.Key.Trim().Length > 0 && kv.Value is JsonObject entry && ServerIdEntry(entry) is not null && entry["weight"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var weight) && weight is >= 0 and <= 100) result[kv.Key] = weight;
        return result;
    }

    /// `state` {"word":"reboot","at":unix seconds}: the moment, 0 = another word, or a moment no calendar has.
    static long RestartAt(JsonNode? state) => StateAt(state, PlannedRestart.Word);
    static long StateAt(JsonNode? state, string word) => state is JsonObject s && Plain(s["word"]) is string said && said == word && s["at"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var at) && at is > 0 and < 32503680000 ? at : 0;

    /// What the service says about where a line leads, in the same header (vpnbot 2026-12-27): `egress_scope` = "ru_only" is a line with a Russian exit, and `note` {code, short, full} are the words for the person. The app has no words of its own for it.
    public static Dictionary<string, LineNote> ParseLineNotes(string? value)
    {
        var result = new Dictionary<string, LineNote>(); if (ServerIdRoot(value) is not { } map) return result;
        static string Words(JsonNode? n, int limit) { var t = string.Join(' ', (Plain(n) as string ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); return t.Length > limit ? t[..(limit - 1)].TrimEnd() + "…" : t; }
        foreach (var kv in map)
        {
            if (kv.Key.Trim().Length == 0 || kv.Value is not JsonObject entry || ServerIdEntry(entry) is null) continue;
            bool byHand = Plain(entry["egress_scope"]) is string scope && scope == LineNote.RussiaOnly; var note = entry["note"] as JsonObject; var said = new LineNote(byHand, Words(note?["short"], 120), Words(note?["full"], 600), Plain(entry["udp"]) is LineNote.UdpOverTcp, RestartAt(entry["state"]), Plain((entry["state"] as JsonObject)?["word"]) is PlannedRestart.DropsWord);
            if (StateAt(entry["state"], PlannedRestart.FullWord) is > 0 and var since && entry["state"]!["to"] is JsonArray to && string.Join(' ', to.Select(x => Plain(x) as string).OfType<string>().Where(IsServerId).Distinct().Take(PlannedRestart.FullToMost)) is { Length: > 0 } room) said = said with { FullAt = since, FullTo = room };
            if (byHand || said.Short.Length > 0 || said.Packets || said.RestartAt > 0 || said.Drops || said.FullAt > 0) result[kv.Key] = said;
        }
        return result;
    }

    /// `base64.urlsafe_b64decode` of Python (`binascii.a2b_base64`, non-strict): `-` and `_` are `+` and `/`; characters outside the alphabet are skipped; a pad ends the input once it completes a quad; a rest that does not make whole bytes is an error.
    static byte[] PyUrlsafeB64Decode(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"; var sextets = new List<int>(); int quad = 0, pads = 0;
        foreach (var raw in text)
        {
            var c = raw == '-' ? '+' : raw == '_' ? '/' : raw; if (c > 0x7f || c is '\r' or '\n' or ' ') continue;
            if (c == '=') { if (quad >= 2 && quad + ++pads >= 4) goto done; continue; }
            var at = alphabet.IndexOf(c); if (at < 0) continue; pads = 0; sextets.Add(at); quad = (quad + 1) % 4;
        }
        if (quad != 0) throw new FormatException("incorrect padding");
        done:
        var bytes = new List<byte>(); int i = 0;
        for (; i + 4 <= sextets.Count; i += 4) { bytes.Add((byte)((sextets[i] << 2) | (sextets[i + 1] >> 4))); bytes.Add((byte)(((sextets[i + 1] & 15) << 4) | (sextets[i + 2] >> 2))); bytes.Add((byte)(((sextets[i + 2] & 3) << 6) | sextets[i + 3])); }
        int rest = sextets.Count - i;
        if (rest == 2) bytes.Add((byte)((sextets[i] << 2) | (sextets[i + 1] >> 4)));
        else if (rest == 3) { bytes.Add((byte)((sextets[i] << 2) | (sextets[i + 1] >> 4))); bytes.Add((byte)(((sextets[i + 1] & 15) << 4) | (sextets[i + 2] >> 2))); }
        else if (rest == 1) throw new FormatException("a data character too many");
        return bytes.ToArray();
    }

    /// One header entry. A server's own line is `{"server_id", "product"}`; a line through a Russian entry point is `{"relay_of", "product", "via"}` with no `server_id` (vpnbot, owner decision 19.11.2026), so a parser that does not know `via`
    /// skips it instead of counting the relay attempt against the target. Every other shape is skipped.
    static ServerRef? ServerIdEntry(JsonObject entry)
    {
        if (Plain(entry["product"]) is not string product || !IsProduct(product)) return null;   // any product word: vpnbot checks it at ingest
        if (entry.ContainsKey("server_id"))
        {
            if (entry.ContainsKey("relay_of") || entry.ContainsKey("via")) return null;
            return Plain(entry["server_id"]) is string id && Full(ServerIdRe, id) ? new ServerRef(id, product) : null;
        }
        return Plain(entry["relay_of"]) is string target && Full(ServerIdRe, target) && Plain(entry["via"]) is string via && Full(RelayKey, via) ? new ServerRef(target, product, via) : null;
    }

    /// Catalogue products a node of this link scheme can be (one name may exist in two products).
    public static HashSet<string> ProductsForScheme(string? scheme)
    {
        var v = (scheme ?? "").Trim().ToLowerInvariant();
        if (v is "vless" or "trojan" or "ss" or "shadowsocks" or "vmess") return new() { "vless" };   // the VLESS product's subscription also carries Trojan/Shadowsocks/VMess lines
        if (v is "hysteria2" or "hy2") return new() { "hysteria2" };
        if (v is "naive" or "naive+https" or "naive+quic") return new() { "naive" };
        if (v is "wireguard" or "awg" or "amneziawg" or "wg") return new() { "wireguard", "awg" };
        return new();
    }

    // ---- the attempt as facts (schema 3) ----
    public sealed record AttemptFacts(bool Cancelled = false, bool Succeeded = false, string? CoreCode = null, bool NetworkLost = false, bool TrafficFailed = false, bool TcpPreflightFailed = false, bool UdpTransport = false, bool HandshakeSilent = false, AttemptBlock? Attempt = null);
    /// The attempt as a fact, not a verdict: the server judges from `core_code` and the checks.
    public static Outcome OutcomeOf(AttemptFacts f) => f.Cancelled ? Outcome.Cancelled : f.Succeeded ? Outcome.Connected : Outcome.Failed;
    /// The core code a report carries: a lost network is `NETWORK_LOST`; other codes only in the contract's shape.
    public static string AttemptCoreCode(AttemptFacts f) => f.NetworkLost ? ReportChecks.NetworkLost : ReportChecks.CoreCodeOf(f.CoreCode);

    // ---- the ingest's answer: vpnbot's verdict per report ----
    /// `{"verdicts": [...]}` of a 202, in batch order; anything malformed is null (the notice falls back to its neutral line), never an error.
    public static List<ServerVerdict?> ParseReply(byte[]? body, int count)
    {
        var empty = Enumerable.Repeat<ServerVerdict?>(null, count).ToList();
        JsonNode? data; try { data = JsonNode.Parse(new UTF8Encoding(false, true).GetString(body ?? Array.Empty<byte>())); } catch (Exception e) when (e is JsonException or DecoderFallbackException) { return empty; }
        if (data is not JsonObject o || o["verdicts"] is not JsonArray items || items.Count != count) return empty;
        var outList = new List<ServerVerdict?>();
        foreach (var item in items)
        {
            ServerVerdict? verdict = null;
            if (item is JsonObject i && new[] { "detail", "level", "confidence", "text" }.All(k => Plain(i[k]) is string))
            {
                var text = CutCodePoints(PyStrip(StripControl((string)Plain(i["text"])!)), MaxVerdictText); var detail = (string)Plain(i["detail"])!;
                if (text.Length > 0 && Full(CodeRe, detail)) verdict = new ServerVerdict(detail, CutCodePoints((string)Plain(i["level"])!, 24), CutCodePoints((string)Plain(i["confidence"])!, 24), text);
            }
            outList.Add(verdict);
        }
        return outList;
    }

    // ---- the device queue ----
    const int QueueVersion = 3;

    public static string QueueLine(AttemptRecord r)
    {
        var line = new JsonObject { ["v"] = QueueVersion, ["s"] = r.ServerId, ["p"] = r.Product, ["o"] = OutcomeText(r.Outcome), ["f"] = r.FailedStep, ["d"] = r.Detail, ["e"] = r.ElapsedMs, ["t"] = r.AttemptedAtMs, ["n"] = r.NetworkToken };
        if (r.ReportId.Length > 0) line["r"] = r.ReportId; if (r.Via.Length > 0) line["w"] = r.Via;
        if (r.Foreign is not null) line["g"] = new JsonObject { ["h"] = r.Foreign.Host, ["p"] = r.Foreign.Protocol, ["m"] = r.Foreign.Name };
        var details = DetailsJson(r.DetailsOrEmpty); if (details.Count > 0) line["x"] = details;
        if (r.Carrier.Length > 0)
        {
            line["c"] = r.Carrier; if (r.CoreCode.Length > 0) line["k"] = r.CoreCode;
            if (r.ChecksOrEmpty.Count > 0) { var q = new JsonObject(); foreach (var (probe, check) in r.ChecksOrEmpty) q[probe] = CheckJson(check); line["q"] = q; }
            if (r.Complete is not null) line["z"] = r.Complete;
            var l = r.LineOrEmpty;
            if (!l.IsEmpty) { var lo = new JsonObject { ["kf"] = l.KeyFp, ["if"] = l.IpFamily, ["pr"] = l.PrevReportId, ["ce"] = l.CoreErr, ["no"] = l.Notice, ["ns"] = l.NoticeStage }; if (l.SharedDevices is { } sd) lo["sd"] = sd; if (l.Attempt is { IsEmpty: false } around) lo["at"] = around.Json(); if (l.Phase.Length > 0) lo["ph"] = l.Phase; line["l"] = lo; }   // «sd»: schema 5 lost the field in the queue until 0.9.54 (m0ioo 2026-12-19: every report came as schema 4)
        }
        return PyJson.Dumps(line, ensureAscii: true);
    }

    /// Python's `data.get("v") not in (1, 2, 3)`: `True == 1` and `3.0 == 3` there.
    static bool VersionKnown(JsonNode? n) => n is JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<long>(out var l) ? l is 1 or 2 or QueueVersion : v.TryGetValue<double>(out var d) && d is 1.0 or 2.0 or QueueVersion);

    public static AttemptRecord? ParseQueueLine(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject data || !VersionKnown(data["v"])) return null;
            // Python reads a line with `str(data[key])` and `int(data[key])`: a number where a string is expected becomes its text, a string of digits becomes a number; a missing key is an error
            string S(string k) => PyStr(data, k);
            long L(string k) => PyInt(data, k);
            ForeignServer? foreign = data["g"] is JsonObject g ? new ForeignServer(Plain(g["h"])?.ToString() ?? "", Plain(g["p"])?.ToString() ?? "", Plain(g["m"])?.ToString() ?? "") : null;
            string Opt(string k) { var p = Plain(data[k]); return p is string s ? s : p is null || p is false || (p is long l && l == 0) ? "" : p.ToString() ?? ""; }
            var record = new AttemptRecord(S("s"), S("p"), OutcomeOf(data["o"] is JsonValue ov && ov.TryGetValue<string>(out var os) ? os : throw new FormatException()), S("f"), S("d"), L("e"), L("t"), S("n"), foreign, data["x"] is JsonObject x ? DetailsFrom(x) : new AttemptDetails(), Opt("r"), Opt("w"), Opt("c"), Opt("k"), ChecksFrom(data["q"]), Plain(data["z"]) is bool z ? z : null, LineFrom(data["l"]));
            // a line written while the v4 fields were live, read by a build where they are off: the fields go, the report stays
            if (!IsValid(record) && record.Line is not null) record = record with { Line = null };
            return IsValid(record) ? record : null;
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    static LineFacts? LineFrom(JsonNode? node)
    {
        if (node is not JsonObject o) return null; string S(string k) => Plain(o[k]) as string ?? "";
        int? sd = Plain(o["sd"]) is long n && o["sd"]!.GetValueKind() == JsonValueKind.Number && n is >= 0 and <= ReportContract.MaxSharedDevices ? (int)n : null;
        var l = new LineFacts(S("kf"), S("if"), S("pr"), S("ce"), S("no"), S("ns"), sd, ReportChecks.PhaseLive ? S("ph") : "", ReportChecks.AttemptLive && AttemptBlock.Parse(o["at"]) is { IsEmpty: false } around ? around : null); return l.IsEmpty ? null : l;   // a build with the field off keeps the other facts of the line
    }

    static string PyStr(JsonObject data, string key)
    {
        if (!data.ContainsKey(key)) throw new KeyNotFoundException(key);
        return data[key] switch
        {
            null => "None", JsonValue v when v.TryGetValue<string>(out var s) => s, JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False", JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
            JsonValue v when v.TryGetValue<double>(out var d) => d == Math.Floor(d) && Math.Abs(d) < 1e16 ? d.ToString("F1", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
            _ => throw new FormatException("a list or an object is never a valid field"),
        };
    }

    static long PyInt(JsonObject data, string key) { if (!data.ContainsKey(key)) throw new KeyNotFoundException(key); return PyInt(data[key]); }

    /// Python's `int(value)` of a JSON value: a number (a float is cut), a bool, or a string of digits; anything else is an error.
    public static long PyInt(JsonNode? node)
    {
        if (node is not JsonValue v) throw new FormatException();
        if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d)) { if (double.IsNaN(d) || double.IsInfinity(d)) throw new FormatException(); return (long)Math.Truncate(d); }
        if (v.TryGetValue<string>(out var s) && Kvn.Routing.SchemaEditing.TryPyInt(s, out var parsed)) return parsed;
        throw new FormatException();
    }

    static List<(string, Check)> ChecksFrom(JsonNode? value)
    {
        var found = new List<(string, Check)>(); if (value is not JsonObject o) return found;
        foreach (var kv in o)
            if (kv.Value is JsonObject item)
            {
                string? R = Plain(item["r"]) as string; long? Ms = Plain(item["ms"]) is long ms && item["ms"]!.GetValueKind() == JsonValueKind.Number ? ms : null; long? B = Plain(item["b"]) is long b && item["b"]!.GetValueKind() == JsonValueKind.Number ? b : null; bool? Same = Plain(item["same"]) as bool?;
                // a wrong type makes the check invalid as a whole (a line edited by hand is invalid, not silently trimmed)
                found.RemoveAll(f => f.Item1 == kv.Key); found.Add((kv.Key, new Check(R ?? "\u0000bad", Ms ?? -1, item["b"] is null ? null : B ?? -1, item["same"] is null ? null : Same)));
            }
        return found;
    }

    // ---- the network token, the ingest's clock ----
    public sealed record NetworkToken(string Value, long ObtainedAtMs);

    static void WriteAtomic(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, text, new UTF8Encoding(false)); File.Move(tmp, path, true); }

    /// The token of `GET /v1/network`: the network the ingest saw, signed for this install. Windows has no stable handle of the physical network that survives a move between networks, so a token is trusted only for a short while: an attempt
    /// is reported with a token obtained close to it (`usableMs`), and a new one is asked when it is older than `refreshAfterMs`.
    public sealed class NetworkTokenCache(string path, long usableMs = 2 * 3600 * 1000, long refreshAfterMs = 3600 * 1000)
    {
        readonly object _lock = new(); NetworkToken? _cached; bool _loaded;
        NetworkToken? Load()
        {
            if (!_loaded)
            {
                _loaded = true;
                try { var lines = File.ReadAllText(path).Split('\n').Select(l => l.TrimEnd('\r')).Where((_, i) => true).ToList(); var token = new NetworkToken(lines[1], long.Parse(lines[0], CultureInfo.InvariantCulture)); _cached = IsNetworkToken(token.Value) ? token : null; }
                catch (Exception e) when (e is IOException or FormatException or ArgumentOutOfRangeException or UnauthorizedAccessException or OverflowException) { _cached = null; }
            }
            return _cached;
        }
        public string Current(long nowMs) { lock (_lock) { var t = Load(); return t is null || !(nowMs - t.ObtainedAtMs >= 0 && nowMs - t.ObtainedAtMs < usableMs) ? "" : t.Value; } }
        public bool NeedsRefresh(long nowMs) { lock (_lock) { var t = Load(); return t is null || !(nowMs - t.ObtainedAtMs >= 0 && nowMs - t.ObtainedAtMs < refreshAfterMs); } }
        public void Store(NetworkToken token) { if (!IsNetworkToken(token.Value)) return; lock (_lock) { _cached = token; _loaded = true; WriteAtomic(path, $"{token.ObtainedAtMs}\n{token.Value}\n"); } }
    }

    /// The ingest's clock from the `Date` header of its replies (vpnbot 2026-11-20: PCs whose clock runs ahead had whole batches refused as `client_report_invalid_attempted_at`). An offset under `ThresholdMs` is ignored: `Date` has whole seconds and
    /// the reply takes a round trip.
    public sealed class ReportClock
    {
        public const long ThresholdMs = 60_000; long _offset;
        public void Learn(long? serverMs, long localMs) { if (serverMs is > 0) _offset = serverMs.Value - localMs; }
        public long Applied() => Math.Abs(_offset) > ThresholdMs ? _offset : 0;
    }

    static readonly Regex DateRe = new(@"^\s*(?:[A-Za-z]{3,},\s*)?(\d{1,2})\s+([A-Za-z]{3})[A-Za-z]*\s+(\d{4})\s+(\d{1,2}):(\d{2})(?::(\d{2}))?\s+(GMT|UTC|UT|Z|[+-]\d{4})\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

    /// An HTTP `Date` header (RFC 2822 / IMF-fixdate) as epoch milliseconds, or null. Like Python's `parsedate_to_datetime`: no zone, an impossible date and the «unknown zone» `-0000` give nothing.
    public static long? DateHeaderMs(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null; var m = DateRe.Match(value); if (!m.Success) return null;
        int month = Array.IndexOf(Months, m.Groups[2].Value.ToLowerInvariant()) + 1; if (month == 0) return null;
        var zone = m.Groups[7].Value.ToUpperInvariant(); if (zone == "-0000") return null;
        int offsetMinutes = zone is "GMT" or "UTC" or "UT" or "Z" ? 0 : (zone[0] == '-' ? -1 : 1) * (int.Parse(zone[1..3], CultureInfo.InvariantCulture) * 60 + int.Parse(zone[3..5], CultureInfo.InvariantCulture));
        try
        {
            var local = new DateTime(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), month, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture), m.Groups[6].Success ? int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) : 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, TimeSpan.FromMinutes(offsetMinutes)).ToUnixTimeMilliseconds();
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    // ---- delivery ----
    public const int SplitBudget = 16;

    /// A refused batch (400 or 413) is never dropped with its good reports (vpnbot 2026-11-20: the ingest validates the whole batch and names no index). `send(part)` says what happened to one batch; a refused one is split in halves until the
    /// refused reports stand alone, and only those are dropped. `resolved(part, action)` gets every part that is done (accepted or refused alone). Null when the whole batch is done, else the action that stopped the rest. The split makes at
    /// most `SplitBudget` extra requests; past it the refused part is dropped whole.
    public static SendAction? Deliver<T>(IReadOnlyList<T> batch, Func<IReadOnlyList<T>, SendAction> send, Action<IReadOnlyList<T>, SendAction> resolved, int[]? budget = null)
    {
        budget ??= new[] { SplitBudget }; var action = send(batch);
        if (action == SendAction.Remove || (action == SendAction.Drop && (batch.Count == 1 || budget[0] < 2))) { resolved(batch, action); return null; }
        if (action != SendAction.Drop) return action;
        budget[0] -= 2; int half = batch.Count / 2;
        foreach (var part in new[] { batch.Take(half).ToList(), batch.Skip(half).ToList() }) { var stopped = Deliver(part, send, resolved, budget); if (stopped is not null) return stopped; }
        return null;
    }

    public static SendAction AfterResponse(int? status) => status is null ? SendAction.TryOtherPath : status is 200 or 202 ? SendAction.Remove : status is 400 or 413 ? SendAction.Drop : SendAction.KeepAndStop;

    /// The head of the queue: consecutive records while the body is at most `maxBytes` and the count at most `maxCount`; one record always goes (it is under a kilobyte).
    public static List<T> TakeBatch<T>(IReadOnlyList<T> records, int maxCount, int maxBytes, Func<IReadOnlyList<T>, int> bodyBytes)
    {
        int size = 0; for (int count = 1; count <= Math.Min(maxCount, records.Count); count++) { if (count > 1 && bodyBytes(records.Take(count).ToList()) > maxBytes) break; size = count; }
        return records.Take(size).ToList();
    }
}
