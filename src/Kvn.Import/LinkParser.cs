using System.Text;
using Kvn.Domain;
namespace Kvn.Import;

public class LinkParseException(string message) : Exception(message);
/// A scheme that exists in the Python importer but is not ported to C# yet. Never swallowed: an unported scheme must fail loudly.
public sealed class NotPortedException(string what) : Exception($"not ported yet: {what}");

public sealed record ImportedNode(string Name, string Scheme, string Server, int Port, string Link, Dictionary<string, object?> Outbound)
{
    public NodeInfo Info => new(Scheme, Outbound);
}

/// Port of `importer/link_parser.py`, slice 1: VLESS, Hysteria2 and WireGuard/AWG configs (the schemes of the real test subscription).
/// The outbound dictionaries carry only what the ownership table needs for now; the full conversion arrives with the planner milestone.
public static class LinkParser
{
    static readonly HashSet<string> Hysteria2Obfs = new() { "plain", "salamander", "gecko" };

    public static ImportedNode ParseSingle(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0) throw new LinkParseException("empty input");
        if (text.StartsWith('{')) throw new NotPortedException("raw JSON outbound");
        if (LooksLikeWireGuardConf(text)) return ParseWireGuardConf(text);
        var scheme = UrlSplit.Parse(text).Scheme;
        return scheme switch
        {
            "vless" => ParseVless(text),
            "hy2" or "hysteria2" => ParseHysteria2(text),
            "vmess" or "trojan" or "ss" or "hysteria" or "tuic" or "naive+https" or "socks" or "socks5" or "http" or "https" => throw new NotPortedException(scheme),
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

    static ImportedNode ParseVless(string link)
    {
        var u = UrlSplit.Parse(link);
        string user = UrlSplit.Unquote(u.Username ?? ""); string server = u.Hostname ?? "";
        int port; try { port = u.Port ?? 443; } catch (FormatException e) { throw new LinkParseException(e.Message); }
        if (port == 0) port = 443;   // Python: `parsed.port or 443`
        if (user.Length == 0 || server.Length == 0) throw new LinkParseException("invalid vless link");
        var outbound = new Dictionary<string, object?> { ["protocol"] = "vless" };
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

    static ImportedNode ParseHysteria2(string link)
    {
        var u = UrlSplit.Parse(link); var p = UrlSplit.ParseQueryFirst(u.Query);
        string server = u.Hostname ?? ""; if (server.Length == 0) throw new LinkParseException("missing server address");
        var (port, ports) = NormalizeServerPorts(UrlPortSpec(u), 443, allowHopping: true);
        string password = u.Password is null ? UrlSplit.Unquote(u.Username ?? "") : $"{UrlSplit.Unquote(u.Username ?? "")}:{UrlSplit.Unquote(u.Password)}";
        if (password.Length == 0) throw new LinkParseException("invalid hysteria2 link: missing authentication password");
        var over = UrlSplit.GetParam(p, new[] { "mport", "ports" });
        if (over.Length > 0) (port, ports) = NormalizeServerPorts(over, port, allowHopping: true);
        var obfs = UrlSplit.GetParam(p, new[] { "obfs" }).ToLowerInvariant();
        if (obfs.Length > 0 && !Hysteria2Obfs.Contains(obfs)) throw new LinkParseException($"unsupported Hysteria2 obfs type '{obfs}'; supported types: salamander, gecko");
        if (obfs is "salamander" or "gecko" && UrlSplit.GetParam(p, new[] { "obfs-password", "obfs_password" }).Length == 0) throw new LinkParseException($"invalid hysteria2 link: {obfs} obfs requires obfs-password");
        var outbound = new Dictionary<string, object?> { ["type"] = "hysteria2", ["server"] = server };
        // NOTE: Python also runs `classify_hysteria_uri` (capability check); its port is part of the next slice.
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
    static void WgKey(string v, string field)
    {
        try { var b = Convert.FromBase64String(v.Trim()); if (b.Length == 32) return; } catch { }
        throw new LinkParseException($"некорректный ключ {field}");   // never echoes key material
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
        WgKey(pk, "PrivateKey");
        foreach (var k in RemovedKeys) if (iface.TryGetValue(k, out var rv) && rv.Trim().Length > 0) throw new LinkParseException($"параметр {k.ToUpperInvariant()} не поддерживается ядром sing-box extended 2.6.x (AWG 1.5-надстройка удалена из схемы amnezia)");
        string? host = null; int port = 0;
        for (int i = 0; i < peers.Count; i++)
        {
            if (!peers[i].TryGetValue("endpoint", out var ep) || ep.Length == 0) throw new LinkParseException("в [Peer] отсутствует Endpoint");
            var (h, p) = SplitEndpoint(ep); if (i == 0) { host = h; port = p; }
            WgKey(peers[i].GetValueOrDefault("publickey", ""), "PublicKey");
        }
        bool amnezia = AmneziaKeys.Any(iface.ContainsKey);
        var scheme = amnezia ? "awg" : "wireguard"; var server = host ?? "";
        return new ImportedNode(name.Length > 0 ? name : $"{scheme}-{server}:{port}", scheme, server, port, text, new Dictionary<string, object?> { ["type"] = "wireguard" });
    }
}
