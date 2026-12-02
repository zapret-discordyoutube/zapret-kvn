using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

/// "Мимо TUN": addresses that never enter the TUN adapter, written into the user's own sing-box JSON (port of `singbox_config/tun_bypass.py`). A rule can send a program to "Directly", but
/// its packets still pass the adapter. What keeps an address out of the adapter is the native field `route_exclude_address` of the TUN inbound (sing-box `auto_route`): Windows then sends
/// those prefixes through the physical network card by an ordinary route. There is no per-program form of it on Windows TUN, so the unit is an ADDRESS. Nothing here is hidden policy: the
/// field lives in the TUN inbound of the active JSON, the routing editor shows and edits it, and this class only reads and writes that list.
public static class TunBypass
{
    public const string Field = "route_exclude_address";
    /// A prefix shorter than this would take a large part of the internet out of the VPN by accident (`0.0.0.0/0` is "no VPN").
    public const int MinPrefixV4 = 8, MinPrefixV6 = 16;
    static readonly Regex Split = new(@"[\s,;]+", RegexOptions.Compiled), DomainLike = new("[A-Za-z]", RegexOptions.Compiled);

    public sealed record ParsedAddresses(List<string> Cidrs, List<string> Errors);

    public static List<JsonObject> TunInbounds(JsonObject document) => (document["inbounds"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(i => i["type"]?.ToString() == "tun").ToList();

    static bool InRange(IPAddress a, string from, string to) { var b = a.GetAddressBytes(); var f = IPAddress.Parse(from).GetAddressBytes(); var t = IPAddress.Parse(to).GetAddressBytes(); return b.Length == f.Length && Compare(b, f) >= 0 && Compare(b, t) <= 0; }
    static int Compare(byte[] x, byte[] y) { for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return x[i].CompareTo(y[i]); return 0; }

    /// Python's `network.is_private` for the networks an address can name (IANA special-purpose ranges, `ipaddress` of 3.13+).
    static bool IsPrivate(Cidr n)
    {
        var a = n.Address;
        if (n.Version == 4)
            foreach (var (net, bits) in new[] { ("0.0.0.0", 8), ("10.0.0.0", 8), ("127.0.0.0", 8), ("169.254.0.0", 16), ("172.16.0.0", 12), ("192.0.0.0", 24), ("192.0.0.170", 31), ("192.0.2.0", 24), ("192.88.99.0", 24), ("192.168.0.0", 16), ("198.18.0.0", 15), ("198.51.100.0", 24), ("203.0.113.0", 24), ("240.0.0.0", 4), ("255.255.255.255", 32) })
            { if (Cidr.TryParse($"{net}/{bits}", out var p) && p.Contains(n)) return true; }
        else
            foreach (var (net, bits) in new[] { ("::1", 128), ("::", 128), ("::ffff:0:0", 96), ("64:ff9b:1::", 48), ("100::", 64), ("2001::", 23), ("2001:db8::", 32), ("fc00::", 7), ("fe80::", 10) })
            { if (Cidr.TryParse($"{net}/{bits}", out var p) && p.Contains(n)) return true; }
        return false;
    }

    /// null when the prefix may leave the TUN, otherwise why not (shown to the user).
    public static string? IsExcludable(Cidr n)
    {
        // Like `ipaddress` for NETWORKS: a property holds only when both ends of the network have it (0.0.0.0/0 is not "unspecified", 1.0.0.0/7 is not "loopback").
        bool Both(Func<IPAddress, bool> test) => test(n.Address) && test(n.Last); bool v4 = n.Version == 4;
        bool Loop(IPAddress a) => IPAddress.IsLoopback(a); bool Unspec(IPAddress a) => a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any);
        bool Multi(IPAddress a) { var b = a.GetAddressBytes(); return v4 ? b[0] >= 224 && b[0] <= 239 : b[0] == 0xFF; }
        bool Link(IPAddress a) { var b = a.GetAddressBytes(); return v4 ? b[0] == 169 && b[1] == 254 : b[0] == 0xFE && (b[1] & 0xC0) == 0x80; }
        if (Both(Loop) || Both(Link) || Both(Multi) || Both(Unspec)) return "служебный адрес: он и так не идёт через TUN";
        if (IsPrivate(n)) return "локальная сеть: она и так не идёт через TUN";
        int floor = v4 ? MinPrefixV4 : MinPrefixV6; if (n.Prefix < floor) return $"подсеть шире /{floor}: так из VPN уйдёт слишком много адресов";
        return null;
    }

    /// IP addresses and subnets, separated by lines, commas or spaces: `203.0.113.7`, `24.105.0.0/18`, `2001:db8::/32`.
    public static ParsedAddresses ParseAddresses(string text)
    {
        var result = new ParsedAddresses(new(), new()); var seen = new HashSet<string>();
        var lines = Kvn.Import.LinkParser.SplitLines(text ?? "").Select(l => l.Split('#', 2)[0]);   // a comment runs to the end of its line
        foreach (var token in lines.SelectMany(l => Split.Split(l)).Where(t => t.Length > 0))
        {
            if (!Cidr.TryParse(token, out var network)) { result.Errors.Add(DomainLike.IsMatch(token) && token.Contains('.') && !token.Contains(':') ? $"«{token}»: нужен IP-адрес, а не имя сайта (в TUN нельзя исключить домен)" : $"«{token}»: не похоже на IP-адрес или подсеть"); continue; }
            var reason = IsExcludable(network); if (reason is not null) { result.Errors.Add($"«{token}»: {reason}"); continue; }
            if (seen.Add(network.ToString())) result.Cidrs.Add(network.ToString());
        }
        return new ParsedAddresses(Collapse(result.Cidrs), result.Errors);
    }

    /// Drops duplicates and entries that a broader entry already covers; keeps IPv4 before IPv6, each sorted.
    public static List<string> Collapse(IEnumerable<string> cidrs)
    {
        var all = new List<Cidr>(); foreach (var item in cidrs) if (Cidr.TryParse(item.Trim(), out var n)) all.Add(n);
        var result = new List<Cidr>();
        foreach (var version in new[] { 4, 6 })
        {
            var nets = all.Where(n => n.Version == version).Distinct().OrderBy(n => n.Address.GetAddressBytes(), ByteComparer.Instance).ThenBy(n => n.Prefix).ToList(); var kept = new List<Cidr>();
            foreach (var n in nets) if (!kept.Any(k => k.Contains(n))) kept.Add(n);
            // adjacent halves of one parent merge (ipaddress.collapse_addresses)
            bool merged = true; while (merged) { merged = false; for (int i = 0; i + 1 < kept.Count; i++) { var a = kept[i]; var b = kept[i + 1]; if (a.Prefix == b.Prefix && a.Prefix > 0 && Cidr.TryParse($"{a.Address}/{a.Prefix - 1}", out var parent) && parent.Contains(a) && parent.Contains(b)) { kept[i] = parent; kept.RemoveAt(i + 1); merged = true; break; } } }
            result.AddRange(kept);
        }
        return result.Select(n => n.ToString()).ToList();
    }
    sealed class ByteComparer : IComparer<byte[]> { public static readonly ByteComparer Instance = new(); public int Compare(byte[]? x, byte[]? y) { var a = x!; var b = y!; for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]); return a.Length.CompareTo(b.Length); } }

    /// Single IPv4 addresses to their /24 (IPv6 to /64): game servers of one realm usually sit side by side.
    public static List<string> WidenToSubnet(IEnumerable<string> addresses)
    {
        var widened = new List<string>();
        foreach (var item in addresses) { if (!Cidr.TryParse(item.Trim(), out var n)) continue; if (n.Prefix == n.MaxPrefix) { Cidr.TryParse($"{n.Address}/{(n.Version == 4 ? 24 : 64)}", out n); } widened.Add(n.ToString()); }
        return Collapse(widened);
    }

    /// What the TUN inbound already keeps out of the adapter.
    public static List<string> Current(JsonObject document)
    {
        var found = new List<string>();
        foreach (var inbound in TunInbounds(document)) { var v = inbound[Field]; if (v is JsonValue s && s.TryGetValue<string>(out var one)) found.Add(one); else if (v is JsonArray a) found.AddRange(a.Where(x => x is JsonValue jv && jv.TryGetValue<string>(out _)).Select(x => x!.ToString())); }
        return Collapse(found);
    }

    static JsonObject? TargetInbound(JsonObject document) { var tuns = TunInbounds(document); return tuns.FirstOrDefault(i => i["tag"]?.ToString() == "tun-in") ?? tuns.FirstOrDefault(); }

    /// Adds the prefixes to the TUN inbound; returns the ones that were new. Throws KeyNotFoundException when there is no TUN inbound.
    public static List<string> AddToDocument(JsonObject document, IEnumerable<string> cidrs)
    {
        var inbound = TargetInbound(document) ?? throw new KeyNotFoundException("В конфиге нет входа TUN: добавьте его в «Система → Входящие» или выберите шаблон с TUN");
        var existing = inbound[Field] is JsonArray ea ? ea.Select(x => x!.ToString()).ToList() : inbound[Field] is JsonValue ev && ev.TryGetValue<string>(out var one) ? new List<string> { one } : new();
        var before = Collapse(existing); var merged = Collapse(before.Concat(cidrs)); var added = merged.Where(i => !before.Contains(i)).ToList();
        // keep what the user wrote verbatim when nothing new came: no rewriting of their list for a no-op
        if (added.Count > 0 || inbound[Field] is not JsonArray) inbound[Field] = new JsonArray(merged.Select(x => (JsonNode?)x).ToArray());
        return added;
    }

    /// Removes the given prefixes (all of them when `cidrs` is null) from every TUN inbound; drops an emptied field.
    public static List<string> RemoveFromDocument(JsonObject document, IEnumerable<string>? cidrs = null)
    {
        var wanted = cidrs is null ? null : new HashSet<string>(Collapse(cidrs)); var removed = new List<string>();
        foreach (var inbound in TunInbounds(document))
        {
            var value = inbound[Field]; List<JsonNode?> items = value is JsonValue v && v.TryGetValue<string>(out var s) ? new() { JsonValue.Create(s) } : value is JsonArray a ? a.ToList() : new();
            if (value is null || (value is not JsonArray && value is not JsonValue)) continue; var kept = new List<JsonNode?>();
            foreach (var item in items) { if (wanted is null || wanted.Contains(item!.ToString())) removed.Add(item!.ToString()); else kept.Add(item?.DeepClone()); }
            if (kept.Count > 0) inbound[Field] = new JsonArray(kept.ToArray()); else inbound.Remove(Field);
        }
        return removed;
    }

    /// One established connection of a running program: the program's image path and the remote address.
    public sealed record Connection(string Path, string Remote);

    /// The public remote addresses the listed programs are connected to right now (as /32 and /128, sorted). An entry is whatever the programs list of a rule accepts: a program name, a full path,
    /// or a folder (trailing slash). It is matched with the very regular expression the routing rule would use, so the helper and the rule never disagree.
    public static List<string> RemoteAddressesOfPrograms(IEnumerable<Connection> connections, IEnumerable<string> entries)
    {
        var patterns = entries.Select(e => e.Trim()).Where(e => e.Length > 0 && !e.StartsWith('#')).Select(e => new Regex(SimpleRule.ProcessPattern(e))).ToList(); var found = new Dictionary<string, Cidr>();
        foreach (var (path, remote) in connections) { if (!patterns.Any(p => p.IsMatch(path))) continue; if (!Cidr.TryParse(remote, out var n) || remote.Contains('/')) continue; if (IsExcludable(n) is null) found[n.ToString()] = n; }
        return Collapse(found.Keys);
    }

    static string Plural(int count) { bool tail = (count % 100 >= 11 && count % 100 <= 19) || count % 10 == 0 || count % 10 >= 5; return tail ? "адресов" : count % 10 == 1 ? "адрес" : "адреса"; }
    public static string Summary(IReadOnlyList<string> cidrs) => cidrs.Count == 0 ? "адресов нет" : $"{cidrs.Count} {Plural(cidrs.Count)}: " + string.Join(", ", cidrs.Take(3)) + (cidrs.Count > 3 ? "…" : "");
}
