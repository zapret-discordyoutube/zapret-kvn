using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Domain;
namespace Kvn.Import;

public class LinkParseException(string message) : Exception(message);
/// A scheme that exists in the Python importer but is not ported to C# yet. Never swallowed: an unported scheme must fail loudly.
public sealed class NotPortedException(string what) : Exception($"not ported yet: {what}");

/// `Group` is a server-list folder set by the parser itself (NaiveProxy keys have their own folder, owner request 2026-11-27); empty means "by subscription".
public sealed record ImportedNode(string Name, string Scheme, string Server, int Port, string Link, JsonObject Outbound, string Group = "")
{
    public NodeInfo Info => new(Scheme, Outbound["protocol"]?.GetValue<string>(), Outbound["type"]?.GetValue<string>(), (Outbound["streamSettings"] as JsonObject)?["security"]?.ToString());
}

/// Port of `importer/link_parser.py`, slice 1: VLESS, Hysteria2 and WireGuard/AWG configs (the schemes of the real test subscription).
/// The outbound dictionaries carry only what the ownership table needs for now; the full conversion arrives with the planner milestone.
public static partial class LinkParser
{
    static readonly HashSet<string> Hysteria2Obfs = new() { "plain", "salamander", "gecko" };

    public static ImportedNode ParseSingle(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0) throw new LinkParseException("empty input");
        if (text.StartsWith('{')) return ParseJsonOutbound(text);
        if (LooksLikeWireGuardConf(text)) return ParseWireGuardConf(text);
        var scheme = UrlSplit.Parse(text).Scheme;
        return scheme switch
        {
            "vless" => ParseVless(text),
            "vmess" => ParseVmess(text),
            "trojan" => ParseTrojan(text),
            "ss" => ParseShadowsocks(text),
            "hysteria" => ParseHysteria(text),
            "hy2" or "hysteria2" => ParseHysteria2(text),
            "tuic" => ParseTuic(text),
            "naive+https" or "naive+quic" => ParseNaive(text),   // QUIC is refused there with its own words
            "socks" or "socks5" => ParseSocks(text),
            "http" or "https" => ParseHttpProxy(text),
            _ => throw new LinkParseException($"unsupported scheme: {(scheme.Length == 0 ? "unknown" : scheme)}"),
        };
    }

    public static bool LooksLikeWireGuardConf(string text) => SplitLines(text).Any(l => l.Trim().ToLowerInvariant() == "[interface]");

    /// Python `str.splitlines()`.
    public static IEnumerable<string> SplitLines(string text)
    {
        var sb = new StringBuilder(); int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\u0085' or '\u2028' or '\u2029')
            { yield return sb.ToString(); sb.Clear(); if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; }
            else sb.Append(c);
            i++;
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    static string CleanName(string fragment, string fallback) { var v = UrlSplit.Unquote(fragment).Trim(); return v.Length > 0 ? v : fallback; }

    static readonly HashSet<string> KnownSecurity = new() { "none", "tls", "reality" };
    static readonly HashSet<string> XhttpModes = new() { "auto", "packet-up", "stream-up", "stream-one" };
    static readonly Regex PinSha256 = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    static bool ToBool(string v) => v.ToLowerInvariant() is "1" or "true" or "yes" or "on";

    static string NormalizeCertPins(string raw)
    {
        var pins = new List<string>();
        foreach (var item in (raw ?? "").Split(','))
        {
            var v = item.Trim().Replace(":", "").Replace(" ", "").ToLowerInvariant(); if (v.Length == 0) continue;
            if (!PinSha256.IsMatch(v)) throw new LinkParseException("Параметр pcs (pinnedPeerCertSha256) должен содержать SHA-256 отпечаток сертификата: 64 шестнадцатеричных символа (двоеточия допустимы), несколько значений через запятую.");
            if (!pins.Contains(v)) pins.Add(v);
        }
        return string.Join(",", pins);
    }
    static string NormalizeCertNames(string raw) => string.Join(",", (raw ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));

    static JsonObject BuildXhttpSettings(Dictionary<string, string> p, string host, string path)
    {
        var settings = new JsonObject();
        if (path.Length > 0) settings["path"] = path;
        if (host.Length > 0) settings["host"] = host;
        var mode = UrlSplit.GetParam(p, new[] { "mode" }).Trim().ToLowerInvariant(); if (XhttpModes.Contains(mode)) settings["mode"] = mode;
        var rawExtra = UrlSplit.GetParam(p, new[] { "extra" }).Trim();
        if (rawExtra.Length > 0 && rawExtra != "null")
        {
            JsonNode? extra; try { extra = JsonNode.Parse(rawExtra); } catch (JsonException) { throw new LinkParseException("Не удалось разобрать XHTTP extra: ожидается URL-кодированный JSON-объект."); }
            if (extra is not JsonObject eo) throw new LinkParseException("XHTTP extra должен быть URL-кодированным JSON-объектом.");
            if (eo.Count > 0) settings["extra"] = eo;
        }
        return settings;
    }

    static JsonObject BuildStreamSettings(Dictionary<string, string> p, string defaultNetwork = "tcp", string defaultSecurity = "none", bool xrayOnly = false)
    {
        var network = UrlSplit.GetParam(p, new[] { "type", "net" }, defaultNetwork.Length > 0 ? defaultNetwork : "tcp"); if (network.Length == 0) network = "tcp"; network = network.ToLowerInvariant();
        network = Kvn.Domain.XraySettings.TransportName(network); if (network == "splithttp") network = "xhttp";
        var security = UrlSplit.GetParam(p, new[] { "security", "tls" }, defaultSecurity.Length > 0 ? defaultSecurity : "none"); if (security.Length == 0) security = "none"; security = security.ToLowerInvariant();
        if (security == "none" && UrlSplit.GetParam(p, new[] { "tls" }) == "tls") security = "tls";
        if (!KnownSecurity.Contains(security)) throw new LinkParseException($"unsupported security mode: {security}");
        var stream = new JsonObject { ["network"] = network, ["security"] = security };
        var host = UrlSplit.GetParam(p, new[] { "host" }); var path = UrlSplit.GetParam(p, new[] { "path" });
        switch (network)
        {
            case "ws": { var ws = new JsonObject(); if (path.Length > 0) ws["path"] = path; if (host.Length > 0) ws["headers"] = new JsonObject { ["Host"] = host }; stream["wsSettings"] = ws; break; }
            case "httpupgrade": { var u = new JsonObject(); if (path.Length > 0) u["path"] = path; if (host.Length > 0) u["host"] = host; stream["httpupgradeSettings"] = u; break; }
            case "http" or "h2": { var h = new JsonObject(); if (host.Length > 0) h["host"] = new JsonArray(host.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => (JsonNode?)x).ToArray()); if (path.Length > 0) h["path"] = path; stream["httpSettings"] = h; break; }
            case "xhttp": stream["xhttpSettings"] = BuildXhttpSettings(p, host, path); break;
            case "grpc":
                {
                    var g = new JsonObject(); var sn = UrlSplit.GetParam(p, new[] { "serviceName", "service_name" }); if (sn.Length > 0) g["serviceName"] = sn;
                    var au = UrlSplit.GetParam(p, new[] { "authority" }); if (au.Length > 0) g["authority"] = au; if (UrlSplit.GetParam(p, new[] { "mode" }) == "multi") g["multiMode"] = true; stream["grpcSettings"] = g; break;
                }
            case "quic":
                {
                    var qs = UrlSplit.GetParam(p, new[] { "quicSecurity", "quic_security" }); var ht = UrlSplit.GetParam(p, new[] { "headerType", "header_type" });
                    stream["quicSettings"] = new JsonObject { ["security"] = qs.Length > 0 ? qs : "none", ["key"] = UrlSplit.GetParam(p, new[] { "key" }), ["header"] = new JsonObject { ["type"] = ht.Length > 0 ? ht : "none" } }; break;
                }
            case "kcp":
                {
                    var k = new JsonObject(); var ht = UrlSplit.GetParam(p, new[] { "headerType", "header_type" }); if (ht.Length == 0) ht = "none";
                    if (ht.Trim().ToLowerInvariant() is not ("" or "none")) k["header"] = new JsonObject { ["type"] = ht }; stream["kcpSettings"] = k; break;
                }
        }
        if (security == "tls")
        {
            var tls = new JsonObject(); var sni = UrlSplit.GetParam(p, new[] { "sni", "serverName", "server_name" }); if (sni.Length > 0) tls["serverName"] = sni;
            var alpn = UrlSplit.GetParam(p, new[] { "alpn" });
            if (alpn.Length > 0)
            {
                var items = alpn.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (network is "ws" or "httpupgrade") items = items.Where(x => x.ToLowerInvariant() is not ("h2" or "h3")).ToList();
                if (items.Count > 0) tls["alpn"] = new JsonArray(items.Select(x => (JsonNode?)x).ToArray());
            }
            var fp = UrlSplit.GetParam(p, new[] { "fp", "fingerprint" }); if (fp.Length > 0) tls["fingerprint"] = fp;
            var pins = NormalizeCertPins(UrlSplit.GetParam(p, new[] { "pcs", "pinnedPeerCertSha256", "pinned_peer_cert_sha256" })); if (pins.Length > 0) tls["pinnedPeerCertSha256"] = pins;
            var names = NormalizeCertNames(UrlSplit.GetParam(p, new[] { "vcn", "verifyPeerCertByName", "verify_peer_cert_by_name" })); if (names.Length > 0) tls["verifyPeerCertByName"] = names;
            var insecure = UrlSplit.GetParam(p, new[] { "allowInsecure", "allow_insecure", "insecure" }); if (pins.Length == 0 && !xrayOnly && ToBool(insecure)) tls["allowInsecure"] = true;
            stream["tlsSettings"] = tls;
        }
        else if (security == "reality")
        {
            var r = new JsonObject(); var sni = UrlSplit.GetParam(p, new[] { "sni", "serverName", "server_name" }); if (sni.Length > 0) r["serverName"] = sni;
            var fp = UrlSplit.GetParam(p, new[] { "fp", "fingerprint" }); if (fp.Length > 0) r["fingerprint"] = fp;
            var pbk = UrlSplit.GetParam(p, new[] { "pbk", "publicKey", "public_key", "password" }); if (pbk.Length > 0) r["publicKey"] = pbk;
            var sid = UrlSplit.GetParam(p, new[] { "sid", "shortId", "short_id" }); if (sid.Length > 0) r["shortId"] = sid;
            var spx = UrlSplit.GetParam(p, new[] { "spx", "spiderX", "spider_x" }); if (spx.Length > 0) r["spiderX"] = spx;
            stream["realitySettings"] = r;
        }
        return stream;
    }

    static ImportedNode ParseVless(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        string user = UrlSplit.Unquote(u.Username ?? ""); string server = u.Hostname ?? "";
        int port; try { port = u.Port ?? 443; } catch (FormatException e) { throw new LinkParseException(e.Message); }
        if (port == 0) port = 443;   // Python: `parsed.port or 443`
        if (user.Length == 0 || server.Length == 0) throw new LinkParseException("invalid vless link");
        var enc = UrlSplit.GetParam(p, new[] { "encryption" }); var flow = UrlSplit.GetParam(p, new[] { "flow" });
        var userObj = new JsonObject { ["id"] = user, ["encryption"] = enc.Length > 0 ? enc : "none" }; if (flow.Length > 0) userObj["flow"] = flow;
        var outbound = new JsonObject
        {
            ["protocol"] = "vless",
            ["settings"] = new JsonObject { ["vnext"] = new JsonArray(new JsonObject { ["address"] = server, ["port"] = port, ["users"] = new JsonArray(userObj) }) },
            ["streamSettings"] = BuildStreamSettings(p, "tcp", p.GetValueOrDefault("security", "none"), xrayOnly: true),
        };
        return new ImportedNode(CleanName(u.Fragment, $"vless-{server}:{port}"), "vless", server, port, link, outbound);
    }

    // ---- Hysteria2 (hysteria://-style port hopping included) ----
    static string UrlPortSpec(UrlSplit u)
    {
        var hp = u.HostPort;
        if (hp.StartsWith('[')) { int c = hp.IndexOf(']'); if (c < 0) return ""; var suffix = hp[(c + 1)..]; return suffix.StartsWith(':') ? suffix[1..] : ""; }
        return hp.Contains(':') ? hp[(hp.LastIndexOf(':') + 1)..] : "";
    }

    static (int port, List<string> ports) NormalizeServerPorts(string value, int defaultPort, bool allowHopping)
    {
        var raw = (value ?? "").Trim(); if (raw.Length == 0) return (defaultPort, new());
        var parts = raw.Replace("/", ",").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList(); if (parts.Count == 0) return (defaultPort, new());
        if (!allowHopping && parts.Count != 1) throw new LinkParseException("port hopping is not supported for this protocol");
        var normalized = new List<string>(); int first = 0; bool hasRange = false;
        foreach (var item in parts)
        {
            string sep = item.Contains('-') ? "-" : item.Contains(':') ? ":" : "";
            if (sep.Length > 0)
            {
                if (!allowHopping) throw new LinkParseException("port hopping is not supported for this protocol");
                var ab = item.Split(sep[0], 2); if (!int.TryParse(ab[0], out int a) || !int.TryParse(ab[1], out int b)) throw new LinkParseException($"invalid port range: {item}");
                if (!(1 <= a && a <= b && b <= 65535)) throw new LinkParseException($"invalid port range: {item}");
                normalized.Add($"{a}:{b}"); if (first == 0) first = a; hasRange = true; continue;
            }
            if (!int.TryParse(item, out int port)) throw new LinkParseException($"invalid port: {item}");
            if (port < 1 || port > 65535) throw new LinkParseException($"invalid port: {item}");
            normalized.Add(port.ToString()); if (first == 0) first = port;
        }
        return normalized.Count == 1 && !hasRange ? (first, new()) : (first, normalized);
    }

    static int ParseMbps(string value, string field)
    {
        var n = (value ?? "").Trim().ToLowerInvariant().Replace("mbps", "").Trim();
        if (!double.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) || double.IsNaN(d) || double.IsInfinity(d)) throw new LinkParseException($"invalid {field}: {value}");
        int r = (int)Math.Truncate(d); if (r < 0) throw new LinkParseException($"invalid {field}: {value}"); return r;
    }

    static ImportedNode ParseHysteria2(string link)
    {
        if (HysteriaUri.Invalid(link) is { } why) throw new LinkParseException(why.Length > 0 ? why : "invalid hysteria2 link");
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        string server = u.Hostname ?? ""; if (server.Length == 0) throw new LinkParseException("missing server address");
        var (port, ports) = NormalizeServerPorts(UrlPortSpec(u), 443, allowHopping: true);
        string password = u.Password is null ? UrlSplit.Unquote(u.Username ?? "") : $"{UrlSplit.Unquote(u.Username ?? "")}:{UrlSplit.Unquote(u.Password)}";
        if (password.Length == 0) throw new LinkParseException("invalid hysteria2 link: missing authentication password");
        var over = UrlSplit.GetParam(p, new[] { "mport", "ports" });
        if (over.Length > 0) (port, ports) = NormalizeServerPorts(over, port, allowHopping: true);
        var obfs = UrlSplit.GetParam(p, new[] { "obfs" }).ToLowerInvariant();
        var outbound = new JsonObject { ["type"] = "hysteria2", ["server"] = server, ["password"] = password };
        if (ports.Count > 0) outbound["server_ports"] = new JsonArray(ports.Select(x => (JsonNode?)x).ToArray()); else outbound["server_port"] = port;
        var up = UrlSplit.GetParam(p, new[] { "up", "up_mbps", "upmbps" }); var down = UrlSplit.GetParam(p, new[] { "down", "down_mbps", "downmbps" });
        if (up.Length > 0) outbound["up_mbps"] = ParseMbps(up, "up_mbps");
        if (down.Length > 0) outbound["down_mbps"] = ParseMbps(down, "down_mbps");
        if (obfs.Length > 0 && !Hysteria2Obfs.Contains(obfs)) throw new LinkParseException($"unsupported Hysteria2 obfs type '{obfs}'; supported types: salamander, gecko");
        if (obfs is "salamander" or "gecko")
        {
            var op = UrlSplit.GetParam(p, new[] { "obfs-password", "obfs_password" }); if (op.Length == 0) throw new LinkParseException($"invalid hysteria2 link: {obfs} obfs requires obfs-password");
            outbound["obfs"] = new JsonObject { ["type"] = obfs, ["password"] = op };
        }
        var sni = UrlSplit.GetParam(p, new[] { "sni", "peer" });
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni.Length > 0 ? sni : server };
        if (ToBool(UrlSplit.GetParam(p, new[] { "insecure", "skip-cert-verify", "allow_insecure" }))) tls["insecure"] = true;
        outbound["tls"] = tls;
        var pin = UrlSplit.GetParam(p, new[] { "pinSHA256", "pin_sha256", "pinsha256" }); if (pin.Length > 0) outbound["certificate_sha256"] = pin.Trim().ToLowerInvariant().Replace(":", "").Replace("-", "");
        var hop = UrlSplit.GetParam(p, new[] { "hop_interval", "hopInterval" }); if (hop.Length > 0 && ports.Count > 0) outbound["hop_interval"] = hop;
        return new ImportedNode(CleanName(u.Fragment, $"hysteria2-{server}:{port}"), "hysteria2", server, port, link, outbound);
    }

    // ---- WireGuard / AmneziaWG config ----
    static readonly string[] AmneziaKeys =
    {
        "jc", "jmin", "jmax", "s1", "s2", "s3", "s4", "h1", "h2", "h3", "h4", "i1", "i2", "i3", "i4", "i5",
        "randomtrailers", "disablecookies", "headerprotectionkey",
        "contentpaddingaddition", "rekeyaftertime", "rekeytimeout", "rejectaftertime", "keepalivetimeout", "maxhandshakeattempts",
    };
    static readonly HashSet<string> RemovedKeys = new() { "j1", "j2", "j3", "itime" };
    static readonly HashSet<string> PeerKeys = new() { "endpoint", "publickey", "presharedkey", "allowedips", "persistentkeepalive" };

    static (string host, int port) SplitEndpoint(string value)
    {
        var ep = (value ?? "").Trim();
        if (ep.StartsWith('['))
        {
            int c = ep.IndexOf(']'); if (c < 0 || !ep[(c + 1)..].StartsWith(':')) throw new LinkParseException($"некорректный Endpoint: {value}");
            return (ep[1..c], WgInt(ep[(c + 2)..], "Endpoint"));
        }
        if (!ep.Contains(':')) throw new LinkParseException($"некорректный Endpoint: {value}");
        int i = ep.LastIndexOf(':'); var host = ep[..i]; if (host.Length == 0) throw new LinkParseException($"некорректный Endpoint: {value}");
        return (host, WgInt(ep[(i + 1)..], "Endpoint"));
    }
    static int WgInt(string v, string field) => int.TryParse(v.Trim(), out int r) ? r : throw new LinkParseException($"некорректное число в поле {field}: {v}");
    /// Canonical base64 for a 32-byte key; errors never echo key material.
    internal static string WgKey(string value, string field)
    {
        var text = (value ?? "").Trim(); byte[] raw;
        try { raw = Convert.FromBase64String(text + new string('=', ((4 - text.Length % 4) % 4))); } catch (FormatException) { throw new LinkParseException($"некорректный {field}: не base64"); }
        if (raw.Length != 32) throw new LinkParseException($"некорректный {field}: {raw.Length} байт вместо 32");
        return Convert.ToBase64String(raw);
    }
    const long Uint32Max = 0xFFFFFFFFL;
    static readonly Regex AllDigits = new("^[0-9]+$", RegexOptions.Compiled), RangeRe = new("^([0-9]+)-([0-9]+)$", RegexOptions.Compiled);
    /// AWG 3.0 range: one number or "A-B" within uint32, A <= B (returns a JSON number or the normalized "A-B" string).
    internal static JsonNode WgUint32Range(string value, string field)
    {
        var text = (value ?? "").Trim();
        if (AllDigits.IsMatch(text)) { if (!long.TryParse(text, out var n) || n > Uint32Max) throw new LinkParseException($"слишком большое значение в поле {field}: {value}"); return JsonValue.Create(n)!; }
        var m = RangeRe.Match(text); if (!m.Success) throw new LinkParseException($"некорректный диапазон в поле {field}: {value} (ожидается число или A-B)");
        if (!long.TryParse(m.Groups[1].Value, out var lo) || !long.TryParse(m.Groups[2].Value, out var hi) || hi > Uint32Max) throw new LinkParseException($"слишком большое значение в поле {field}: {value}");
        if (lo > hi) throw new LinkParseException($"перевёрнутый диапазон в поле {field}: {value}");
        return JsonValue.Create($"{lo}-{hi}")!;
    }
    static readonly string[] AmneziaIntKeys = { "jc", "jmin", "jmax", "s1", "s2", "s3", "s4" }, AmneziaIntOrStrKeys = { "h1", "h2", "h3", "h4" }, AmneziaStrKeys = { "i1", "i2", "i3", "i4", "i5" };
    static readonly (string conf, string json, string pretty)[] Awg3Range =
    {
        ("contentpaddingaddition", "content_padding_addition", "ContentPaddingAddition"), ("rekeyaftertime", "rekey_after_time", "RekeyAfterTime"), ("rekeytimeout", "rekey_timeout", "RekeyTimeout"),
        ("rejectaftertime", "reject_after_time", "RejectAfterTime"), ("keepalivetimeout", "keepalive_timeout", "KeepaliveTimeout"), ("maxhandshakeattempts", "max_handshake_attempts", "MaxHandshakeAttempts"),
    };
    static JsonObject ParseAmneziaParams(Dictionary<string, string> iface)
    {
        var a = new JsonObject();
        foreach (var k in AmneziaIntKeys) if (iface.TryGetValue(k, out var v))
            { long n = WgInt(v, k); long limit = k.StartsWith('s') ? 65535 : Uint32Max; if (n < 0 || n > limit) throw new LinkParseException($"параметр {k} вне диапазона 0..{limit}"); a[k] = n; }
        foreach (var k in AmneziaIntOrStrKeys) if (iface.TryGetValue(k, out var v)) a[k] = WgUint32Range(v, k);
        foreach (var k in AmneziaStrKeys) if (iface.TryGetValue(k, out var v)) a[k] = v.Trim();
        foreach (var k in RemovedKeys) if (iface.TryGetValue(k, out var v) && v.Trim().Length > 0) throw new LinkParseException($"параметр {k.ToUpperInvariant()} не поддерживается ядром sing-box extended 2.6.x (AWG 1.5-надстройка удалена из схемы amnezia)");
        foreach (var (k, jk) in new[] { ("randomtrailers", "random_trailers"), ("disablecookies", "disable_cookies") })
        {
            if (!iface.TryGetValue(k, out var v)) continue; var lv = v.Trim().ToLowerInvariant();
            if (lv is not ("true" or "false" or "t" or "f" or "1" or "0" or "on" or "off")) throw new LinkParseException($"параметр {k} должен быть true или false");
            a[jk] = lv is "true" or "t" or "1" or "on";
        }
        if (iface.TryGetValue("headerprotectionkey", out var hk)) a["header_protection_key"] = WgKey(hk, "HeaderProtectionKey");
        foreach (var (conf, json, pretty) in Awg3Range) if (iface.TryGetValue(conf, out var v)) a[json] = WgUint32Range(v, pretty);
        return a;
    }

    static ImportedNode ParseWireGuardConf(string text)
    {
        var iface = new Dictionary<string, string>(); var peers = new List<Dictionary<string, string>>(); Dictionary<string, string>? current = null;
        string name = ""; bool seenSection = false, seenInterface = false;
        foreach (var rawLine in SplitLines(text))
        {
            var line = rawLine.Trim(); if (line.Length == 0) continue;
            if (line.StartsWith('#') || line.StartsWith(';')) { if (!seenSection && name.Length == 0) name = line.TrimStart('#', ';').Trim(); continue; }
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                seenSection = true; var section = line[1..^1].Trim().ToLowerInvariant();
                if (section == "interface") { if (seenInterface) throw new LinkParseException("секция [Interface] указана несколько раз"); seenInterface = true; current = iface; }
                else if (section == "peer") { if (!seenInterface) throw new LinkParseException("секция [Peer] указана раньше [Interface]"); current = new(); peers.Add(current); }
                else throw new LinkParseException($"неизвестная секция [{section}] в WireGuard-конфиге");
                continue;
            }
            if (current == null || !line.Contains('=')) throw new LinkParseException($"некорректная строка WireGuard-конфига: {line}");
            int eq = line.IndexOf('='); var key = line[..eq].Trim().ToLowerInvariant().Replace("_", ""); var val = line[(eq + 1)..].Trim();
            if (current.ContainsKey(key)) { if (key is "address" or "dns" or "allowedips") { current[key] += "," + val; continue; } throw new LinkParseException($"параметр {key} указан несколько раз"); }
            current[key] = val;
        }
        var known = new HashSet<string> { "privatekey", "address", "dns", "mtu", "listenport" }; foreach (var k in AmneziaKeys) known.Add(k); foreach (var k in RemovedKeys) known.Add(k);
        var unknown = iface.Keys.Where(k => !known.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList(); if (unknown.Count > 0) throw new LinkParseException($"неподдерживаемые параметры [Interface]: {string.Join(", ", unknown)}");
        foreach (var peer in peers) { var bad = peer.Keys.Where(k => !PeerKeys.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList(); if (bad.Count > 0) throw new LinkParseException($"неподдерживаемые параметры [Peer]: {string.Join(", ", bad)}"); }
        if (!iface.TryGetValue("privatekey", out var pk) || pk.Length == 0) throw new LinkParseException("в [Interface] отсутствует PrivateKey");
        if (peers.Count == 0) throw new LinkParseException("WireGuard-конфиг не содержит секцию [Peer]");
        var outbound = new JsonObject { ["type"] = "wireguard" };
        var address = (iface.GetValueOrDefault("address", "")).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (address.Count > 0) outbound["address"] = new JsonArray(address.Select(x => (JsonNode?)x).ToArray());
        outbound["private_key"] = WgKey(pk, "PrivateKey");
        if (iface.TryGetValue("mtu", out var mtu)) outbound["mtu"] = WgInt(mtu, "MTU");
        if (iface.TryGetValue("listenport", out var lp)) outbound["listen_port"] = WgInt(lp, "ListenPort");
        var peerArr = new JsonArray();
        foreach (var rp in peers)
        {
            if (!rp.TryGetValue("endpoint", out var ep) || ep.Length == 0) throw new LinkParseException("в [Peer] отсутствует Endpoint");
            var (h, pt) = SplitEndpoint(ep); var peer = new JsonObject { ["address"] = h, ["port"] = pt };
            peer["public_key"] = WgKey(rp.GetValueOrDefault("publickey", ""), "PublicKey");
            if (rp.TryGetValue("presharedkey", out var psk) && psk.Length > 0) peer["pre_shared_key"] = WgKey(psk, "PresharedKey");
            var allowed = rp.GetValueOrDefault("allowedips", "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (allowed.Count > 0) peer["allowed_ips"] = new JsonArray(allowed.Select(x => (JsonNode?)x).ToArray());
            if (rp.TryGetValue("persistentkeepalive", out var pka)) peer["persistent_keepalive_interval"] = pka.ToLowerInvariant() == "off" ? JsonValue.Create(0) : WgUint32Range(pka, "PersistentKeepalive");
            peerArr.Add(peer);
        }
        outbound["peers"] = peerArr;
        var amnezia = ParseAmneziaParams(iface); if (amnezia.Count > 0) outbound["amnezia"] = amnezia;
        var dns = iface.GetValueOrDefault("dns", "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (dns.Count > 0) outbound["_dns"] = new JsonArray(dns.Select(x => (JsonNode?)x).ToArray());
        string scheme = amnezia.Count > 0 ? "awg" : "wireguard"; var first = peerArr[0]!.AsObject(); string server = first["address"]!.GetValue<string>(); int port = first["port"]!.GetValue<int>();
        return new ImportedNode(name.Length > 0 ? name : $"{scheme}-{server}:{port}", scheme, server, port, text, outbound);
    }
}
