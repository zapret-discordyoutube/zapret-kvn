using System.Globalization;
using System.Text.Json.Nodes;
namespace Kvn.Import;

/// An Xray-JSON `protocol: hysteria` (version 2) outbound written as the `hy2://` link the official Hysteria client takes (owner decision
/// 2026-11-04: Hysteria2 runs on the official core, which starts only from a link). Owner PC 2026-12-05: «bs-fallback-1» came as Xray JSON,
/// the ownership rule had no link to give the Hysteria core and handed it to sing-box, which refused it.
/// A field the link cannot carry (another finalmask, several pins, ECH, non-TLS security) keeps the node as Xray JSON: Xray is then its
/// native core (`ProtocolOwner`), so nothing the server needs is silently dropped.
/// Field names are those of Xray-core `infra/conf` (HysteriaClientConfig, StreamConfig, HysteriaConfig, FinalMask, QuicParamsConfig, TLSConfig).
public static class XrayHysteria
{
    /// The `hy2://` link for this outbound, or null with the reason it stays Xray JSON. `name` becomes the link's fragment.
    public static string? ToLink(JsonObject outbound, string name, out string why)
    {
        why = "";
        if (LinkParser.StrOr(outbound["protocol"]).Trim().ToLowerInvariant() != "hysteria") { why = "не Xray hysteria"; return null; }
        var settings = outbound["settings"] as JsonObject ?? new JsonObject(); var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject();
        var hs = stream["hysteriaSettings"] as JsonObject ?? new JsonObject(); var tls = stream["tlsSettings"] as JsonObject ?? new JsonObject();
        var mask = stream["finalmask"] as JsonObject ?? new JsonObject(); var quic = mask["quicParams"] as JsonObject ?? new JsonObject();
        var host = LinkParser.StrOr(settings["address"]).Trim(); int port = Int(settings["port"]);
        if (host.Length == 0 || port is < 1 or > 65535) { why = "нет адреса или порта"; return null; }
        var auth = LinkParser.StrOr(hs["auth"]); if (auth.Length == 0) { why = "нет hysteriaSettings.auth"; return null; }
        var security = LinkParser.StrOr(stream["security"]).Trim().ToLowerInvariant();
        if (security is not ("" or "tls")) { why = $"security {security}"; return null; }
        if (LinkParser.Truthy(tls["echConfigList"]) || LinkParser.Truthy(tls["verifyPeerCertByName"])) { why = "ECH или проверка сертификата по имени"; return null; }
        var pins = LinkParser.StrOr(tls["pinnedPeerCertSha256"]).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (pins.Length > 1) { why = "несколько закреплённых сертификатов"; return null; }
        var udp = mask["udp"] as JsonArray ?? new JsonArray();
        if (udp.Count > 1 || (mask["tcp"] is JsonArray t && t.Count > 0)) { why = "несколько масок finalmask"; return null; }
        string obfsPassword = "";
        if (udp.Count == 1)
        {
            var m = udp[0] as JsonObject ?? new JsonObject();
            if (LinkParser.StrOr(m["type"]).Trim().ToLowerInvariant() != "salamander") { why = $"маска {LinkParser.StrOr(m["type"])}"; return null; }
            obfsPassword = LinkParser.StrOr((m["settings"] as JsonObject)?["password"]); if (obfsPassword.Length == 0) { why = "salamander без пароля"; return null; }
        }
        var congestion = LinkParser.StrOr(quic["congestion"]).Trim().ToLowerInvariant();
        if (congestion is not ("" or "bbr" or "brutal")) { why = $"congestion {congestion}"; return null; }
        // quicParams is where Xray reads them now; the old hysteriaSettings fields are still accepted with a warning, so either place counts.
        var hop = quic["udpHop"] as JsonObject ?? hs["udphop"] as JsonObject;
        string ports = port.ToString(CultureInfo.InvariantCulture), interval = "";
        if (hop != null)
        {
            var list = PortList(hop["ports"]); if (list is null) { why = "непонятный список портов udpHop"; return null; }
            if (list.Length > 0) ports = list;
            var seconds = IntervalSeconds(hop["interval"]); if (seconds is null) { why = "непонятный интервал udpHop"; return null; }
            if (seconds > 0) interval = seconds + "s";
        }
        var up = Mbps(quic["brutalUp"] ?? hs["up"], out var badUp); var down = Mbps(quic["brutalDown"] ?? hs["down"], out var badDown);
        if (badUp || badDown) { why = "непонятная скорость brutal"; return null; }

        var q = new List<string>();
        var sni = LinkParser.StrOr(tls["serverName"]).Trim(); if (sni.Length > 0) q.Add("sni=" + Uri.EscapeDataString(sni));
        // In Xray a pin REPLACES chain verification (tls/config.go: pinnedPeerCertSha256 sets InsecureSkipVerify and checks the pin; allowInsecure itself
        // is refused since 2026-06-01). The official client says the same thing as insecure=1 + pinSHA256.
        if (LinkParser.Truthy(tls["allowInsecure"]) || pins.Length == 1) q.Add("insecure=1");
        if (pins.Length == 1) q.Add("pinSHA256=" + pins[0].Replace(":", "").ToLowerInvariant());
        if (obfsPassword.Length > 0) { q.Add("obfs=salamander"); q.Add("obfs-password=" + Uri.EscapeDataString(obfsPassword)); }
        if (up > 0) q.Add("up=" + up); if (down > 0) q.Add("down=" + down);
        if (interval.Length > 0 && (ports.Contains(',') || ports.Contains('-'))) q.Add("hop_interval=" + interval);   // an interval means nothing without hopping
        var authority = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        var link = $"hy2://{Uri.EscapeDataString(auth)}@{authority}:{ports}/" + (q.Count > 0 ? "?" + string.Join('&', q) : "") + (name.Length > 0 ? "#" + Uri.EscapeDataString(name) : "");
        if (HysteriaUri.Invalid(link) is { } invalid) { why = invalid; return null; }
        return link;
    }

    static int Int(JsonNode? n) { try { return LinkParser.IntOr(n, 0, "port"); } catch (LinkParseException) { return 0; } }

    /// Xray PortList: a number, or a string like "443,1000-2000"; "" when absent, null when unreadable. Returned in the link's own form.
    static string? PortList(JsonNode? n)
    {
        if (n is null) return "";
        var raw = n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString();
        var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries); var outParts = new List<string>();
        foreach (var p in parts)
        {
            var b = p.Split('-', 2, StringSplitOptions.TrimEntries);
            if (!b.All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)) return null;
            outParts.Add(string.Join('-', b));
        }
        return string.Join(',', outParts);
    }

    /// Xray Int32Range: a number, "5-10" or {from, to}; the official client hops at one interval, so the lower bound is taken. 0 = absent.
    static int? IntervalSeconds(JsonNode? n)
    {
        if (n is null) return 0;
        if (n is JsonObject o) return int.TryParse(LinkParser.StrOr(o["from"]), out var f) && f >= 0 ? f : null;
        var raw = n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString();
        return int.TryParse(raw.Split('-', 2)[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var x) ? x : null;
    }

    /// Xray Bandwidth ("100 mbps", "1g", "50m": binary multiples of bits, divided by 8 into bytes) as the whole Mbit/s the link carries.
    static int Mbps(JsonNode? n, out bool bad)
    {
        bad = false; var s = LinkParser.StrOr(n).Trim().ToLowerInvariant(); if (s.Length == 0) return 0;
        int idx = 0; while (idx < s.Length && (char.IsAsciiDigit(s[idx]) || s[idx] == '.')) idx++;
        if (!double.TryParse(s[..idx], NumberStyles.Float, CultureInfo.InvariantCulture, out var val)) { bad = true; return 0; }
        double mul = s[idx..].Trim() switch { "" or "b" or "bps" => 1, "k" or "kb" or "kbps" => 1024, "m" or "mb" or "mbps" => 1024 * 1024, "g" or "gb" or "gbps" => 1024d * 1024 * 1024, "t" or "tb" or "tbps" => 1024d * 1024 * 1024 * 1024, _ => -1 };
        if (mul < 0) { bad = true; return 0; }
        var bits = val * mul; return bits <= 0 ? 0 : Math.Max(1, (int)Math.Round(bits / 1_000_000));
    }
}
