using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Cores;
namespace Kvn.Services.Reports;

/// Reports v4 (owner order 2026-12-03, fields agreed with the vpnbot reports chat): which key the line used, over which address family, the attempt this one followed, and the core's own error class. Raw facts only: vpnbot alone
/// decides the failing stage and the side (owner 2026-11-19: the apps are open source, the judgement stays private). Every field is optional; an empty one is not sent.
/// `Notice` / `NoticeStage` (second owner order 2026-12-03, agreed with vpnbot for the same release): what the person was shown for this attempt (`FailureNotice` codes) and the stage it names (the contract's step words).
/// `Phase` (client-reports schema 6, agreed with the intake 2026-12-23): `running` = the server answered at least once in this connection and then went silent; `start` = every other attempt. Before it a line that died under a working connection
/// looked exactly like a failed start. Only with an outcome `failed` may it be `running`.
/// `SharedDevices` (client-reports schema 5, agreed with the intake 2026-12-17): the phones that used this PC's VPN in the last 24 hours, the PC not counted; only with `KeyFp` (the intake finds the person by it) and only from Windows.
public sealed record LineFacts(string KeyFp = "", string IpFamily = "", string PrevReportId = "", string CoreErr = "", string Notice = "", string NoticeStage = "", int? SharedDevices = null, string Phase = "", AttemptBlock? Attempt = null)
{
    public bool IsEmpty => KeyFp.Length == 0 && IpFamily.Length == 0 && PrevReportId.Length == 0 && CoreErr.Length == 0 && Notice.Length == 0 && NoticeStage.Length == 0 && SharedDevices is null && Phase.Length == 0 && (Attempt is null or { IsEmpty: true });
    public const string Start = "start", Running = "running";
    static readonly Regex Fp = new("^[0-9a-f]{12}$", RegexOptions.Compiled), Id = new("^[0-9a-f]{32}$", RegexOptions.Compiled);
    static bool Full(Regex r, string s) { var m = r.Match(s); return m.Success && m.Length == s.Length; }
    public bool IsValid => (KeyFp.Length == 0 || Full(Fp, KeyFp)) && (IpFamily.Length == 0 || ReportChecks.IpFamilies.Contains(IpFamily)) && (PrevReportId.Length == 0 || Full(Id, PrevReportId))
        && (CoreErr.Length == 0 || ReportChecks.CoreErrs.Contains(CoreErr)) && (Notice.Length == 0 || FailureNotice.Codes.Contains(Notice))
        && (NoticeStage.Length == 0 || (ReportContract.Steps.Contains(NoticeStage) && Notice.Length > 0 && Notice != FailureNotice.None))
        && (SharedDevices is null || (ReportChecks.SharedDevicesLive && KeyFp.Length > 0 && SharedDevices is >= 0 and <= ReportContract.MaxSharedDevices))
        && (Phase.Length == 0 || (ReportChecks.PhaseLive && Phase is Start or Running))
        && ((Attempt is null or { IsEmpty: true }) || (ReportChecks.AttemptLive && Attempt.IsValid));
}

public static class KeyFingerprint
{
    public const string Prefix = "zapret-key-fp-v1:";

    /// The first 12 hex of SHA-256(prefix + credential): the VLESS/VMess uuid, the Trojan/Shadowsocks/Hysteria2 password, the NaiveProxy "user:pass". vpnbot computes the same from its own key store, so it can tell whether this person's key
    /// is on that exit; the key itself never leaves the device. Empty when the line has no credential of its own (WireGuard/Amnezia keys are not covered by the agreement).
    public static string Of(string credential) => credential.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Prefix + credential)))[..12].ToLowerInvariant();

    /// The credential of a stored node's outbound, in either core's shape (Xray `settings.vnext/servers`, sing-box flat fields).
    public static string CredentialOf(string outboundJson)
    {
        JsonObject o; try { o = JsonNode.Parse(outboundJson) as JsonObject ?? new JsonObject(); } catch (System.Text.Json.JsonException) { return ""; }
        static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        var protocol = (S(o["protocol"]) is { Length: > 0 } p ? p : S(o["type"])).ToLowerInvariant();
        if (o["settings"] is JsonObject settings)
        {
            // Xray: vless/vmess users[0].id, trojan/shadowsocks servers[0].password (or the flat Xray 25 shape: settings.id / settings.password)
            if (settings["vnext"] is JsonArray vnext && vnext.FirstOrDefault() is JsonObject first && first["users"] is JsonArray users && users.FirstOrDefault() is JsonObject user && S(user["id"]) is { Length: > 0 } uid) return uid;
            if (settings["servers"] is JsonArray servers && servers.FirstOrDefault() is JsonObject server && S(server["password"]) is { Length: > 0 } spw) return spw;
            if (S(settings["id"]) is { Length: > 0 } flatId) return flatId;
            if (S(settings["password"]) is { Length: > 0 } flatPw) return flatPw;
        }
        if (protocol == "naive") { var user = S(o["username"]); var pass = S(o["password"]); return user.Length > 0 || pass.Length > 0 ? $"{user}:{pass}" : ""; }
        if (S(o["uuid"]) is { Length: > 0 } uuid) return uuid;
        return S(o["password"]);
    }

    public static string ForNode(string outboundJson) => Of(CredentialOf(outboundJson));
}

public static class CoreErrClass
{
    /// The core's error class for the failed flow, from the lines the core printed during the attempt (and the start's own error message): the most recent line the shared runtime catalogue places on the server's path wins. The catalogue
    /// puts EOF and a reset under one code (`TARGET_CONNECTION_CLOSED`); the agreement separates them, so that code is split by the line's own words. Lines of the app's own side (`LOCAL_*`) say nothing about the server and are skipped.
    public static string Of(IEnumerable<string> lines)
    {
        foreach (var line in lines.Reverse())
        {
            var cls = OfLine(line); if (cls.Length > 0) return cls;
        }
        return "";
    }

    public static string OfLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return ""; var code = RuntimeErrors.Classify(line).Code; var text = line.ToLowerInvariant();
        switch (code)
        {
            case "TARGET_NETWORK_TIMEOUT": return "timeout";
            case "TARGET_CONNECTION_REFUSED": return "refused";
            case "TARGET_AUTH_REJECTED": case "TARGET_OBFS_REJECTED": return "auth";
            case "TARGET_TLS_INTERNAL": case "TARGET_TLS_REJECTED": case "TARGET_TLS_UNKNOWN_AUTHORITY": case "TARGET_PIN_MISMATCH": return "tls";
            case "CORE_STREAM_CANCELED": return "closed";
            case "TARGET_CONNECTION_CLOSED": return text.Contains("reset") || text.Contains("forcibly closed") ? "reset" : text.Contains("eof") ? "eof" : "closed";
            case "TARGET_DESTINATION_UNREACHABLE": return text.Contains("no such host") ? "dns" : "other";
        }
        if (code.StartsWith("LOCAL_", StringComparison.Ordinal)) return "";
        return text.Contains("no such host") || text.Contains("server misbehaving") ? "dns" : "";
    }
}

public static class IpFamilyOf
{
    /// "v6" / "v4" for the literal address the start itself connected to; empty when it is not known (a name only, or an address the path check probed instead).
    public static string Address(string? address) => ReportContract.IsIpLiteral(address) ? (address!.Contains(':') ? "v6" : "v4") : "";
}
