using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Domain;
namespace Kvn.Import;

/// Slice 2 of `importer/link_parser.py`: VMess, Trojan (Xray-owned), Shadowsocks, Hysteria v1, TUIC, SOCKS, HTTP (sing-box-owned),
/// NaiveProxy keys (stock naive client) and raw JSON outbounds. Every function keeps the Python rules, including what it tolerates.
public static partial class LinkParser
{
    // ---- Python value semantics for JSON payloads (a vmess:// body is user data: numbers and strings are used interchangeably) ----
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonObject o => o.Count > 0,
        JsonArray a => a.Count > 0,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when TryNumber(v, out var d) => d != 0,
        _ => true,
    };
    /// A JSON number whatever the CLR type behind the node is (`TryGetValue<double>` fails for a node that holds an int).
    internal static bool TryNumber(JsonNode n, out decimal value) { value = 0; return n is JsonValue v && !v.TryGetValue<string>(out _) && !v.TryGetValue<bool>(out _) && decimal.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value); }
    /// `str(x)`.
    internal static string PyStr(JsonNode? n) => n switch
    {
        null => "None",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False",
        _ => n.ToJsonString(),
    };
    /// `str(x or fallback)`.
    internal static string StrOr(JsonNode? n, string fallback = "") => Truthy(n) ? PyStr(n) : fallback;
    /// `int(x or fallback)`: a string must be a whole number, like Python's `int()`.
    internal static int IntOr(JsonNode? n, int fallback, string field)
    {
        if (!Truthy(n)) return fallback;
        if (n is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return int.TryParse(s.Trim(), out var r) ? r : throw new LinkParseException($"invalid {field}: {s}");
            if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
            if (TryNumber(v, out var d)) return (int)Math.Truncate(d);
        }
        throw new LinkParseException($"invalid {field}");
    }

    static readonly char[] B64Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/".ToCharArray();
    /// Python's non-validating `b64decode`: characters outside the alphabet are dropped, padding is rebuilt.
    static byte[] LenientBase64(string text)
    {
        var sb = new StringBuilder(); foreach (var c in text) if (Array.IndexOf(B64Alphabet, c) >= 0) sb.Append(c);
        if (sb.Length % 4 == 1) throw new FormatException("Incorrect padding");
        while (sb.Length % 4 != 0) sb.Append('=');
        return Convert.FromBase64String(sb.ToString());
    }
    /// `_decode_b64`: url-safe alphabet first, standard second, then UTF-8 (strict, like Python).
    static string DecodeB64(string data)
    {
        data = data.Trim(); data += new string('=', (4 - data.Length % 4) % 4);
        byte[] raw; try { raw = LenientBase64(data.Replace('-', '+').Replace('_', '/')); } catch (FormatException) { raw = LenientBase64(data); }
        try { return new UTF8Encoding(false, true).GetString(raw); } catch (DecoderFallbackException) { throw new LinkParseException("invalid base64 payload"); }
    }

    static int PortOr(UrlSplit u, int fallback)
    {
        int? port; try { port = u.Port; } catch (FormatException e) { throw new LinkParseException(e.Message); }
        return port is null or 0 ? fallback : port.Value;   // Python: `parsed.port or default`
    }
    static string UrlAuth(UrlSplit u) => u.Password is null ? UrlSplit.Unquote(u.Username ?? "") : $"{UrlSplit.Unquote(u.Username ?? "")}:{UrlSplit.Unquote(u.Password)}";
    static JsonArray Strs(IEnumerable<string> items) => new(items.Select(x => (JsonNode?)x).ToArray());

    // ---- VMess (`vmess://<base64 json>`, v2rayN format) ----
    static ImportedNode ParseVmess(string link)
    {
        JsonObject payload;
        try { payload = JsonNode.Parse(DecodeB64(link["vmess://".Length..])) as JsonObject ?? throw new LinkParseException("invalid vmess link"); }
        catch (JsonException e) { throw new LinkParseException("invalid vmess link: " + e.Message); }
        string server = StrOr(payload["add"]); int port = IntOr(payload["port"], 443, "port"); string userId = StrOr(payload["id"]);
        if (server.Length == 0 || userId.Length == 0) throw new LinkParseException("invalid vmess link");
        var security = StrOr(payload["tls"], "none").ToLowerInvariant(); var net = StrOr(payload["net"], "tcp");
        var insecureNode = payload["allowInsecure"] is not null ? payload["allowInsecure"] : (Truthy(payload["insecure"]) ? payload["insecure"] : null);
        var p = new Dictionary<string, string>
        {
            ["net"] = net, ["type"] = net, ["security"] = security is "tls" or "reality" ? "tls" : "none",
            ["host"] = StrOr(payload["host"]), ["path"] = StrOr(payload["path"]),
            ["sni"] = StrOr(payload["sni"], StrOr(payload["host"])), ["alpn"] = StrOr(payload["alpn"]), ["fp"] = StrOr(payload["fp"]),
            ["serviceName"] = StrOr(payload["serviceName"]),
            ["allowInsecure"] = insecureNode is null ? "" : PyStr(insecureNode),
            ["pcs"] = StrOr(payload["pcs"], StrOr(payload["pinnedPeerCertSha256"])), ["vcn"] = StrOr(payload["vcn"], StrOr(payload["verifyPeerCertByName"])),
        };
        if (StrOr(payload["net"]).ToLowerInvariant() is "xhttp" or "splithttp")
        {
            // v2rayN puts the XHTTP mode in `type`, and `extra` is a string or an object.
            var mode = StrOr(payload["type"]).Trim().ToLowerInvariant(); p["mode"] = XhttpModes.Contains(mode) ? mode : "";
            var extra = payload["extra"]; p["extra"] = extra is JsonObject or JsonArray ? extra.ToJsonString() : StrOr(extra);
        }
        var outbound = new JsonObject
        {
            ["protocol"] = "vmess",
            ["settings"] = new JsonObject { ["vnext"] = new JsonArray(new JsonObject { ["address"] = server, ["port"] = port, ["users"] = new JsonArray(new JsonObject { ["id"] = userId, ["alterId"] = IntOr(payload["aid"], 0, "aid"), ["security"] = StrOr(payload["scy"], "auto") }) }) },
            ["streamSettings"] = BuildStreamSettings(p, p["net"], p["security"], xrayOnly: true),
        };
        return new ImportedNode(CleanName(StrOr(payload["ps"]), $"vmess-{server}:{port}"), "vmess", server, port, link, outbound);
    }

    // ---- Trojan ----
    static ImportedNode ParseTrojan(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        var password = UrlSplit.Unquote(u.Username ?? ""); var server = u.Hostname ?? ""; int port = PortOr(u, 443);
        if (password.Length == 0 || server.Length == 0) throw new LinkParseException("invalid trojan link");
        var outbound = new JsonObject
        {
            ["protocol"] = "trojan",
            ["settings"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["address"] = server, ["port"] = port, ["password"] = password }) },
            ["streamSettings"] = BuildStreamSettings(p, "tcp", p.GetValueOrDefault("security", "tls"), xrayOnly: true),
        };
        return new ImportedNode(CleanName(u.Fragment, $"trojan-{server}:{port}"), "trojan", server, port, link, outbound);
    }

    // ---- Shadowsocks (SIP002 `ss://method:pass@host:port` and the legacy `ss://base64(method:pass@host:port)`) ----
    static ImportedNode ParseShadowsocks(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        string method, password, server = u.Hostname ?? ""; int port = PortOr(u, 8388);
        var user = u.Username ?? ""; var pass = u.Password ?? "";
        if (user.Length > 0 && pass.Length > 0) { method = UrlSplit.Unquote(user); password = UrlSplit.Unquote(pass); }
        else if (user.Length > 0)
        {
            var decoded = DecodeB64(user); int c = decoded.IndexOf(':'); if (c < 0) throw new LinkParseException("invalid shadowsocks credentials");
            method = decoded[..c]; password = decoded[(c + 1)..];
        }
        else
        {
            var inner = UrlSplit.Parse("ss://" + DecodeB64(u.Netloc));
            if (!string.IsNullOrEmpty(inner.Username) && !string.IsNullOrEmpty(inner.Password) && !string.IsNullOrEmpty(inner.Hostname))
            { method = UrlSplit.Unquote(inner.Username); password = UrlSplit.Unquote(inner.Password); server = inner.Hostname; port = PortOr(inner, 8388); }
            else throw new LinkParseException("invalid shadowsocks link");
        }
        if (method.Length == 0 || password.Length == 0 || server.Length == 0) throw new LinkParseException("invalid shadowsocks link");
        var item = new JsonObject { ["address"] = server, ["port"] = port, ["method"] = method, ["password"] = password };
        var plugin = p.GetValueOrDefault("plugin", ""); if (plugin.Length > 0) item["plugin"] = plugin;
        var outbound = new JsonObject { ["protocol"] = "shadowsocks", ["settings"] = new JsonObject { ["servers"] = new JsonArray(item) } };
        return new ImportedNode(CleanName(u.Fragment, $"ss-{server}:{port}"), "ss", server, port, link, outbound);
    }

    // ---- sing-box-owned QUIC protocols ----
    static (string server, int port, List<string> ports) LinkServer(UrlSplit u, int defaultPort = 443, bool allowHopping = false)
    {
        var server = u.Hostname ?? ""; if (server.Length == 0) throw new LinkParseException("missing server address");
        var (port, ports) = NormalizeServerPorts(UrlPortSpec(u), defaultPort, allowHopping); return (server, port, ports);
    }
    static void ApplyServerPorts(JsonObject outbound, int port, List<string> ports) { if (ports.Count > 0) outbound["server_ports"] = Strs(ports); else outbound["server_port"] = port; }
    static void SetHysteriaBandwidth(JsonObject outbound, Dictionary<string, string> p, string field)
    {
        var mbps = UrlSplit.GetParam(p, new[] { $"{field}_mbps", $"{field}mbps" });
        if (mbps.Length > 0) { outbound[$"{field}_mbps"] = ParseMbps(mbps, $"{field}_mbps"); return; }
        var value = UrlSplit.GetParam(p, new[] { field }); if (value.Length == 0) return;
        if (value.Trim().Length > 0 && value.Trim().All(char.IsAsciiDigit) && int.TryParse(value.Trim(), out var n)) outbound[$"{field}_mbps"] = n; else outbound[field] = value;
    }

    static ImportedNode ParseHysteria(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        var (server, port, ports) = LinkServer(u, allowHopping: true);
        var over = UrlSplit.GetParam(p, new[] { "mport", "ports" }); if (over.Length > 0) (port, ports) = NormalizeServerPorts(over, port, allowHopping: true);
        var outbound = new JsonObject { ["type"] = "hysteria", ["server"] = server }; ApplyServerPorts(outbound, port, ports);
        var auth = UrlSplit.GetParam(p, new[] { "auth", "auth_str" }); if (auth.Length == 0) auth = UrlAuth(u); if (auth.Length > 0) outbound["auth_str"] = auth;
        SetHysteriaBandwidth(outbound, p, "up"); SetHysteriaBandwidth(outbound, p, "down");
        var obfs = UrlSplit.GetParam(p, new[] { "obfs", "obfsParam", "obfs_param" }); if (obfs.Length > 0) outbound["obfs"] = obfs;
        var sni = UrlSplit.GetParam(p, new[] { "peer", "sni" });
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni.Length > 0 ? sni : server };
        var alpn = UrlSplit.GetParam(p, new[] { "alpn" }); if (alpn.Length > 0) tls["alpn"] = Strs(alpn.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
        var ca = UrlSplit.GetParam(p, new[] { "ca" }); if (ca.Length > 0) tls["certificate_path"] = ca;
        var caStr = UrlSplit.GetParam(p, new[] { "ca_str" }); if (caStr.Length > 0) tls["certificate"] = Strs(SplitLines(caStr));
        if (ToBool(UrlSplit.GetParam(p, new[] { "insecure", "skip-cert-verify", "allow_insecure" }))) tls["insecure"] = true;
        outbound["tls"] = tls;
        if (ToBool(UrlSplit.GetParam(p, new[] { "tfo", "tcp-fast-open", "tcp_fast_open" }))) outbound["tcp_fast_open"] = true;
        var hop = UrlSplit.GetParam(p, new[] { "hop_interval", "hopInterval" }); if (hop.Length > 0 && ports.Count > 0) outbound["hop_interval"] = hop;
        return NativeNode(link, "hysteria", outbound, server, port);
    }

    static ImportedNode NativeNode(string link, string scheme, JsonObject outbound, string server, int port) =>
        new(CleanName(UrlSplit.Parse(link).Fragment, $"{scheme}-{server}:{port}"), scheme, server, port, link, outbound);

    static ImportedNode ParseTuic(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        var (server, port, _) = LinkServer(u);
        var uuid = UrlSplit.Unquote(u.Username ?? ""); if (uuid.Length == 0) throw new LinkParseException("invalid tuic link: missing uuid");
        var password = UrlSplit.Unquote(u.Password ?? "");
        var outbound = new JsonObject { ["type"] = "tuic", ["server"] = server, ["server_port"] = port, ["uuid"] = uuid };
        if (password.Length > 0) outbound["password"] = password;
        var cc = UrlSplit.GetParam(p, new[] { "congestion_control", "congestion-controller", "congestionControl" }); if (cc.Length > 0 && cc != "cubic") outbound["congestion_control"] = cc;
        if (ToBool(UrlSplit.GetParam(p, new[] { "udp_over_stream", "udp-over-stream" }))) outbound["udp_over_stream"] = true;
        else { var mode = UrlSplit.GetParam(p, new[] { "udp_relay_mode", "udp-relay-mode" }); if (mode.Length > 0) outbound["udp_relay_mode"] = mode; }
        if (ToBool(UrlSplit.GetParam(p, new[] { "zero_rtt_handshake", "reduce_rtt", "zero-rtt-handshake" }))) outbound["zero_rtt_handshake"] = true;
        var hb = UrlSplit.GetParam(p, new[] { "heartbeat_interval", "heartbeat" }); if (hb.Length > 0) outbound["heartbeat"] = hb;
        if (ToBool(UrlSplit.GetParam(p, new[] { "tfo", "tcp-fast-open", "tcp_fast_open" }))) outbound["tcp_fast_open"] = true;
        var sni = UrlSplit.GetParam(p, new[] { "sni" });
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni.Length > 0 ? sni : server };
        if (ToBool(UrlSplit.GetParam(p, new[] { "insecure", "skip-cert-verify", "allow_insecure" }))) tls["insecure"] = true;
        if (ToBool(UrlSplit.GetParam(p, new[] { "disable_sni" }))) tls["disable_sni"] = true;
        var alpn = UrlSplit.GetParam(p, new[] { "alpn" }); if (alpn.Length > 0) tls["alpn"] = Strs(alpn.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
        outbound["tls"] = tls;
        return NativeNode(link, "tuic", outbound, server, port);
    }

    // ---- SOCKS / HTTP proxies ----
    static ImportedNode ParseProxyServer(string link, string kind, string scheme, int defaultPort)
    {
        var u = UrlSplit.Parse(link); var server = u.Hostname ?? ""; int port = PortOr(u, defaultPort);
        if (server.Length == 0) throw new LinkParseException($"invalid {(kind == "socks" ? "socks" : "http proxy")} link");
        var user = UrlSplit.Unquote(u.Username ?? ""); var password = UrlSplit.Unquote(u.Password ?? "");
        var item = new JsonObject { ["address"] = server, ["port"] = port };
        if (user.Length > 0) item["users"] = new JsonArray(new JsonObject { ["user"] = user, ["pass"] = password });
        var outbound = new JsonObject { ["protocol"] = kind, ["settings"] = new JsonObject { ["servers"] = new JsonArray(item) } };
        return new ImportedNode(CleanName(u.Fragment, $"{scheme}-{server}:{port}"), scheme, server, port, link, outbound);
    }
    static ImportedNode ParseSocks(string link) => ParseProxyServer(link, "socks", "socks", 1080);
    static ImportedNode ParseHttpProxy(string link) => ParseProxyServer(link, "http", "http", UrlSplit.Parse(link).Scheme == "https" ? 443 : 80);

    // ---- NaiveProxy key: run by the stock naive client, never translated to a sing-box outbound ----
    public const string NaiveGroup = "NaiveProxy";
    static ImportedNode ParseNaive(string link)
    {
        var key = NaiveKey.Parse(link); return NaiveNode(key, link);
    }
    /// `link` is what the server is stored as: the stock client starts only from it.
    static ImportedNode NaiveNode(NaiveKey key, string link)
    {
        var outbound = new JsonObject { ["type"] = "naive", ["server"] = key.Host, ["server_port"] = key.Port };
        if (key.Concurrency > 1) outbound["insecure_concurrency"] = key.Concurrency;   // no credentials: this dictionary is safe to export
        return new ImportedNode(key.Name.Length > 0 ? key.Name : $"naive-{key.UrlHost}:{key.Port}", "naive", key.Host, key.Port, link, outbound, NaiveGroup);
    }

    // ---- raw JSON: an Xray outbound, a sing-box outbound/endpoint, or a whole config whose `proxy` (or first) outbound is taken ----
    static ImportedNode ParseJsonOutbound(string text)
    {
        JsonObject payload;
        try { payload = JsonNode.Parse(text) as JsonObject ?? throw new LinkParseException("JSON must contain `protocol`, `type`, `outbounds`, or `endpoints`"); }
        catch (JsonException e) { throw new LinkParseException("invalid JSON: " + e.Message); }
        if (NaiveKey.IsClientConfig(payload)) { var own = NaiveKey.FromClientConfig(payload); return NaiveNode(own, own.ToLink()); }   // naive's own config.json
        JsonObject outbound;
        if (payload.ContainsKey("protocol") || payload.ContainsKey("type")) outbound = (JsonObject)payload.DeepClone();
        else if (payload["outbounds"] is JsonArray obs && obs.Count > 0) outbound = PickProxy(obs, "outbounds");
        else if (payload["endpoints"] is JsonArray eps && eps.Count > 0) outbound = PickProxy(eps, "endpoints");
        else throw new LinkParseException("JSON must contain `protocol`, `type`, `outbounds`, or `endpoints`");
        XraySettings.ToStored(outbound);
        string protocol = StrOr(outbound["protocol"], StrOr(outbound["type"], "custom")); string tag = StrOr(outbound["tag"], protocol);
        if (protocol == "hysteria" && XrayHysteria.ToLink(outbound, StrOr(outbound["tag"]), out _) is { } hy2) return ParseHysteria2(hy2);   // official Hysteria core, see XrayHysteria
        if (!Truthy(outbound["protocol"]) && protocol.Trim().Equals("naive", StringComparison.OrdinalIgnoreCase)) { var key = NaiveKey.FromSingBox(outbound); return NaiveNode(key, key.ToLink()); }   // the stock naive client, never sing-box
        string server = ""; int port = 0;
        if (Truthy(outbound["type"]) && !Truthy(outbound["protocol"]))
        {
            var native = StrOr(outbound["type"]).Trim().ToLowerInvariant();
            if (native == "wireguard")
            {
                var peer = outbound["peers"] is JsonArray pa && pa.Count > 0 && pa[0] is JsonObject po ? po : new JsonObject();
                server = StrOr(peer["address"]); port = SafeInt(peer["port"]);
                if (outbound["amnezia"] is JsonObject am && am.Count > 0) protocol = "awg";
                return new ImportedNode($"json-{tag}", protocol, server, port, text, outbound);
            }
            server = StrOr(outbound["server"]); port = SafeInt(outbound["server_port"]);
            if (port <= 0)
            {
                var sp = outbound["server_ports"]; var list = sp is JsonArray a ? a.ToList() : (Truthy(sp) ? new List<JsonNode?> { sp } : new());
                if (list.Count > 0) { var first = PyStr(list[0]).Split(':', 2)[0]; port = int.TryParse(first, out var fp) ? fp : 0; }
            }
        }
        else
        {
            var settings = outbound["settings"] as JsonObject ?? new JsonObject();
            if (protocol is "vless" or "vmess") { var vnext = settings["vnext"] is JsonArray v && v.Count > 0 && v[0] is JsonObject vo ? vo : new JsonObject(); server = StrOr(vnext["address"]); port = IntOr(vnext["port"], 0, "port"); }
            else if (protocol is "trojan" or "shadowsocks" or "socks" or "http") { var s0 = settings["servers"] is JsonArray v && v.Count > 0 && v[0] is JsonObject vo ? vo : new JsonObject(); server = StrOr(s0["address"]); port = IntOr(s0["port"], 0, "port"); }
        }
        return new ImportedNode($"json-{tag}", protocol, server, port, text, outbound);
    }
    static int SafeInt(JsonNode? n) { try { return IntOr(n, 0, "port"); } catch (LinkParseException) { return 0; } }
    static JsonObject PickProxy(JsonArray items, string what)
    {
        var candidates = items.OfType<JsonObject>().ToList(); if (candidates.Count == 0) throw new LinkParseException($"JSON `{what}` must contain an object");
        return (JsonObject)(candidates.FirstOrDefault(i => i["tag"]?.ToString() == "proxy") ?? candidates[0]).DeepClone();
    }

    /// `_wg_uint32_range` for a value that came from JSON (a number, "A-B", or `{"from": a, "to": b}`).
    internal static JsonNode WgUint32RangeNode(JsonNode? value, string field)
    {
        if (value is JsonObject o)
        {
            bool ok = o.Count == 2 && o.ContainsKey("from") && o.ContainsKey("to") && o.All(kv => kv.Value is JsonValue v && !v.TryGetValue<bool>(out _) && TryNumber(v, out var n) && n == decimal.Truncate(n) && n >= 0 && n <= 0xFFFFFFFFL);
            if (!ok) throw new LinkParseException($"некорректный диапазон в поле {field}: ожидаются from/to UInt32");
            value = $"{o["from"]}-{o["to"]}";
        }
        if (value is JsonValue b && b.TryGetValue<bool>(out _)) throw new LinkParseException($"поле {field} должно быть числом или диапазоном");
        return WgUint32Range(value is null ? "" : PyStr(value), field);
    }
}
