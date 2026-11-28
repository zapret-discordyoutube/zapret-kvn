using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Kvn.Services.Diagnostics;

/// Python's `ipaddress` view of a host string, as `diagnostics/runtime_logging.py` uses it (3.13 rules): the strict parse, the canonical text and the
/// loopback/private/link-local/unspecified/multicast/reserved flags that decide whether an address may stay in a log.
public sealed record PyAddress(string Text, bool IsPublic)
{
    static readonly (uint Net, int Bits)[] V4Private = { (0x00000000, 8), (0x0A000000, 8), (0x7F000000, 8), (0xA9FE0000, 16), (0xAC100000, 12), (0xC0000000, 24), (0xC00000AA, 31), (0xC0000200, 24), (0xC0A80000, 16),
        (0xC6120000, 15), (0xC6336400, 24), (0xCB007100, 24), (0xF0000000, 4), (0xFFFFFFFF, 32) };
    static readonly (uint Net, int Bits)[] V4PrivateExceptions = { (0xC0000009, 32), (0xC000000A, 32) };

    static bool InV4(uint ip, (uint Net, int Bits) n) => n.Bits == 0 || (ip >> (32 - n.Bits)) == (n.Net >> (32 - n.Bits));
    static bool V4Flag(uint ip) => ip >> 24 == 127 || (ip >> 16) == 0xA9FE || ip == 0 || (ip >> 28) == 0xE || (ip >> 28) == 0xF
        || (V4Private.Any(n => InV4(ip, n)) && !V4PrivateExceptions.Any(n => InV4(ip, n)));   // loopback, link-local, unspecified, multicast, reserved, private

    // IPv6 prefixes (high bits first): the private list, its exceptions and the reserved list of Python 3.13.
    static readonly (string Net, int Bits)[] V6Private = { ("::1", 128), ("::", 128), ("::ffff:0:0", 96), ("64:ff9b:1::", 48), ("100::", 64), ("2001::", 23), ("2001:db8::", 32), ("2002::", 16), ("3fff::", 20), ("fc00::", 7), ("fe80::", 10) };
    static readonly (string Net, int Bits)[] V6PrivateExceptions = { ("2001:1::1", 128), ("2001:1::2", 128), ("2001:3::", 32), ("2001:4:112::", 48), ("2001:20::", 28), ("2001:30::", 28) };
    static readonly (string Net, int Bits)[] V6Reserved = { ("::", 8), ("100::", 8), ("200::", 7), ("400::", 6), ("800::", 5), ("1000::", 4), ("4000::", 3), ("6000::", 3), ("8000::", 3), ("a000::", 3), ("c000::", 3), ("e000::", 4), ("f000::", 5), ("f800::", 6), ("fe00::", 9) };

    static bool InV6(byte[] ip, (string Net, int Bits) n)
    {
        var net = IPAddress.Parse(n.Net).GetAddressBytes(); int full = n.Bits / 8, rest = n.Bits % 8;
        for (int i = 0; i < full; i++) if (ip[i] != net[i]) return false;
        return rest == 0 || (ip[full] >> (8 - rest)) == (net[full] >> (8 - rest));
    }

    /// Null when the text is not an IP address (a domain name).
    public static PyAddress? Parse(string host)
    {
        var v4 = ParseV4(host);
        if (v4 is { } ip) return new PyAddress($"{ip >> 24}.{(ip >> 16) & 255}.{(ip >> 8) & 255}.{ip & 255}", !V4Flag(ip));
        if (!host.Contains(':')) return null;
        string scope = ""; var body = host; int pct = host.IndexOf('%');
        if (pct >= 0) { scope = host[pct..]; body = host[..pct]; if (scope.Length < 2) return null; }
        if (body.Any(c => !(char.IsAsciiHexDigit(c) || c == ':' || c == '.')) || !IPAddress.TryParse(body, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6) return null;
        var b = parsed.GetAddressBytes();
        bool mapped = b.Take(10).All(x => x == 0) && b[10] == 0xFF && b[11] == 0xFF;
        if (mapped)
        {
            uint m = (uint)(b[12] << 24 | b[13] << 16 | b[14] << 8 | b[15]);
            return new PyAddress($"::ffff:{b[12]}.{b[13]}.{b[14]}.{b[15]}" + scope, !V4Flag(m));
        }
        bool closed = (InV6(b, ("::1", 128)) || InV6(b, ("::", 128)) || InV6(b, ("fe80::", 10)) || InV6(b, ("ff00::", 8)) || V6Reserved.Any(n => InV6(b, n)))
            || (V6Private.Any(n => InV6(b, n)) && !V6PrivateExceptions.Any(n => InV6(b, n)));
        return new PyAddress(Format6(b) + scope, !closed);
    }

    static uint? ParseV4(string s)
    {
        var parts = s.Split('.'); if (parts.Length != 4) return null; uint ip = 0;
        foreach (var p in parts)
        {
            if (p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit) || (p.Length > 1 && p[0] == '0')) return null;
            int v = int.Parse(p); if (v > 255) return null; ip = ip << 8 | (uint)v;
        }
        return ip;
    }

    /// `str(IPv6Address)`: lower case, no leading zeros, the longest run (two groups or more, the first on a tie) of zero groups becomes "::".
    static string Format6(byte[] b)
    {
        var g = new int[8]; for (int i = 0; i < 8; i++) g[i] = b[2 * i] << 8 | b[2 * i + 1];
        int bestStart = -1, bestLen = 0, start = -1, len = 0;
        for (int i = 0; i < 8; i++)
        {
            if (g[i] == 0) { if (start < 0) { start = i; len = 0; } len++; if (len > bestLen) { bestLen = len; bestStart = start; } } else start = -1;
        }
        if (bestLen < 2) return string.Join(":", g.Select(x => x.ToString("x")));
        var left = string.Join(":", g.Take(bestStart).Select(x => x.ToString("x"))); var right = string.Join(":", g.Skip(bestStart + bestLen).Select(x => x.ToString("x")));
        return left + "::" + right;
    }
}

/// Server addresses that must never reach a log or an export (port of `_ServerAddressRegistry`): the registry only grows during the session, one immutable snapshot
/// (pattern + names) is swapped atomically, so the core-reader threads mask lines without a lock.
public sealed class ServerAddressRegistry
{
    // The boundary of a name / IPv4: "1.2.3.4" is not matched inside "11.2.3.45", "a.example.com" not inside "b.a.example.com"; ":port" and a full stop at the end of a sentence keep the boundary.
    const string NameLeft = "(?<![0-9A-Za-z.-])", NameRight = @"(?![0-9A-Za-z-]|\.[0-9A-Za-z])", Ipv6Left = "(?<![0-9A-Fa-f:])", Ipv6Right = "(?![0-9A-Fa-f:])";
    static readonly Regex EmbeddedIpv4 = new(@"(?<![0-9])([0-9]{1,3})[.-]([0-9]{1,3})[.-]([0-9]{1,3})[.-]([0-9]{1,3})(?![0-9])", RegexOptions.Compiled);

    readonly object _lock = new(); readonly Dictionary<string, string> _refs = new();
    sealed record Snapshot(Regex? Pattern, Dictionary<string, string> Refs);
    volatile Snapshot _snapshot = new(null, new());

    public static string NodeRef(string? nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return "unknown";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nodeId))).ToLowerInvariant()[..12];
    }

    static string HostOf(string? address) => (address ?? "").Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();

    public static IReadOnlySet<string> Variants(string? address)
    {
        var host = HostOf(address); var result = new HashSet<string>();
        if (host.Length < 4 || host == "localhost") return result;
        var parsed = PyAddress.Parse(host);
        if (parsed is { IsPublic: false }) return result;
        result.Add(host);
        if (parsed is not null) { result.Add(parsed.Text); return result; }
        foreach (Match m in EmbeddedIpv4.Matches(host))
        {
            var octets = m.Groups.Cast<Group>().Skip(1).Select(g => int.Parse(g.Value)).ToArray();
            if (octets.All(o => o <= 255)) { var embedded = string.Join(".", octets); if (PyAddress.Parse(embedded) is { IsPublic: true }) result.Add(embedded); }
        }
        return result;
    }

    public void Register(IEnumerable<(string Address, string Ref)> pairs)
    {
        lock (_lock)
        {
            bool changed = false;
            foreach (var (address, reference) in pairs) foreach (var variant in Variants(address)) if (_refs.TryAdd(variant, reference)) changed = true;
            if (changed) Rebuild();
        }
    }

    /// Remember the addresses of servers: in text they become `<сервер node_ref>`.
    public void RegisterServers(IEnumerable<(string Id, string Server)> servers) => Register(servers.Select(s => (s.Server, NodeRef(s.Id))));

    /// Addresses the app resolved for an already known server name get the same reference.
    public void RegisterAliases(string server, IEnumerable<string> addresses)
    {
        if (!_snapshot.Refs.TryGetValue(HostOf(server), out var reference)) return;
        Register(addresses.Select(a => (a, reference)));
    }

    public void Clear() { lock (_lock) { _refs.Clear(); _snapshot = new(null, new()); } }

    void Rebuild()
    {
        var names = _refs.Keys.Where(k => !k.Contains(':')).ToList(); var v6 = _refs.Keys.Where(k => k.Contains(':')).ToList(); var parts = new List<string>();
        if (names.Count > 0) parts.Add(NameLeft + Trie(names) + NameRight);
        if (v6.Count > 0) parts.Add(Ipv6Left + Trie(v6) + Ipv6Right);
        _snapshot = new(parts.Count == 0 ? null : new Regex(string.Join("|", parts), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), new(_refs));
    }

    public string Redact(string? text)
    {
        var s = _snapshot; var value = text ?? "";
        if (s.Pattern is null || value.Length == 0) return value;
        return s.Pattern.Replace(value, m => $"<сервер {(s.Refs.TryGetValue(m.Value.ToLowerInvariant(), out var r) ? r : "unknown")}>");
    }

    sealed class TrieNode { public readonly SortedDictionary<char, TrieNode> Children = new(); public bool Terminal; }

    /// An alternation with shared prefixes (hundreds of pool addresses without trying each one); greedy: the longest match first.
    static string Trie(IEnumerable<string> words)
    {
        var root = new TrieNode();
        foreach (var w in words) { var n = root; foreach (var c in w) { if (!n.Children.TryGetValue(c, out var next)) n.Children[c] = next = new TrieNode(); n = next; } n.Terminal = true; }
        return Build(root);
    }

    static string Build(TrieNode node)
    {
        var branches = node.Children.OrderBy(kv => kv.Key, Comparer<char>.Create((a, b) => a.CompareTo(b))).Select(kv => Regex.Escape(kv.Key.ToString()) + Build(kv.Value)).ToList();
        if (branches.Count == 0) return "";
        var body = branches.Count == 1 ? branches[0] : "(?:" + string.Join("|", branches) + ")";
        return node.Terminal ? $"(?:{body})?" : body;
    }
}

/// Port of `redact_runtime_log` and the pieces of `export.py` that strip a text: terminal decoration, share links, secret pairs, ids, server addresses, URLs.
public sealed partial class LogRedactor(ServerAddressRegistry registry)
{
    public static LogRedactor Shared { get; } = new(new ServerAddressRegistry());
    public ServerAddressRegistry Registry => registry;

    [GeneratedRegex(@"\x1b(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])")] private static partial Regex Ansi();
    [GeneratedRegex(@"[\x00-\x08\x0b-\x1f\x7f]")] private static partial Regex Control();
    [GeneratedRegex(@"\b(?:hy2|hysteria2|hysteria|vless|vmess|trojan|ss)://\S+", RegexOptions.IgnoreCase)] private static partial Regex ShareUri();
    [GeneratedRegex("((?:[\"']?)(?:auth|password|passwd|obfs[-_]?password|pinsha256|pin_sha256|clientkey|client_key|privatekey|private_key|publickey|public_key|shortid|uuid|presharedkey|pre_shared_key|header[_-]?protection[_-]?key|certificate_sha256|token|ech)(?:[\"']?)\\s*[=:]\\s*)(\"[^\"]*\"|'[^']*'|[^\\s,;}]+)", RegexOptions.IgnoreCase)] private static partial Regex SecretPair();
    [GeneratedRegex(@"\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b", RegexOptions.IgnoreCase)] private static partial Regex Uuid();
    [GeneratedRegex(@"https?://[^\s'""<>]+", RegexOptions.IgnoreCase)] private static partial Regex Url();

    public static string StripTerminalControls(string? text) => Control().Replace(Ansi().Replace(text ?? "", ""), "");

    /// Removes transport credentials and server addresses, keeping the error reason.
    public string RedactRuntimeLog(string? text, IEnumerable<string>? secrets = null)
    {
        var clean = StripTerminalControls(text);
        clean = ShareUri().Replace(clean, "<ссылка скрыта>");
        clean = SecretPair().Replace(clean, m => m.Groups[1].Value + "<скрыто>");
        clean = Uuid().Replace(clean, "<скрыто>");
        if (secrets is not null) foreach (var secret in secrets) if (secret.Length >= 4) clean = clean.Replace(secret, "<скрыто>", StringComparison.Ordinal);
        return registry.Redact(clean).Trim();
    }

    /// `_redact_log_line`: the runtime redaction, then every http(s) address.
    public string RedactLine(string? line) => Url().Replace(RedactRuntimeLog(line), "<URL скрыт>");
}
