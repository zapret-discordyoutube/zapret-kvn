using System.Net;
using System.Net.Sockets;
using Kvn.Import;
namespace Kvn.Cores;

/// Port of `network/server_family.py`: the order of address families when the app itself pins one address (Hysteria, Naive, the latency probe), and the
/// memory of which family worked for a server, the same logic as the core's own (a family that did not answer is not put first again until the memory
/// expires or the network changes). Local data only: no probes into the network.
public static class ServerFamily
{
    public static readonly FamilyMemory Memory = new();

    static int FamilyOf(string value)
    {
        if (!IPAddress.TryParse(value, out var ip)) return 0;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6) return 4;
        return ip.AddressFamily == AddressFamily.InterNetworkV6 ? 6 : 4;
    }

    /// Addresses in the order of attempts: the wanted family first, inside it as given. `ipv6First=false`: IPv4 first. Enabled: IPv6 first unless the memory
    /// says IPv6 did not answer or IPv4 worked. `provenOnly`: for a single socket with no fallback, IPv6 only if it already worked with this name.
    public static IEnumerable<string> OrderAddresses(string name, IEnumerable<string> addresses, bool ipv6First, FamilyMemory? memory = null, bool provenOnly = false)
    {
        var values = addresses.ToList(); bool prefer6 = ipv6First;
        if (prefer6 && provenOnly) prefer6 = memory is not null && memory.WorkedIpv6(name);
        else if (prefer6 && memory is not null) prefer6 = memory.PreferIpv6(name, true);
        int first = prefer6 ? 6 : 4, second = prefer6 ? 4 : 6;
        return values.Where(v => FamilyOf(v) == first).Concat(values.Where(v => FamilyOf(v) == second)).Concat(values.Where(v => FamilyOf(v) is not (4 or 6)));
    }

    /// The first address of another family than `tried`, or null.
    public static string? OtherFamily(IEnumerable<string> addresses, string tried) { int f = FamilyOf(tried); return addresses.FirstOrDefault(a => FamilyOf(a) != 0 && FamilyOf(a) != f); }

    /// The address an app-pinned helper (Naive) is started on: ordered by family and memory, the retry address wins when it is one of them, and an IPv6 address is only
    /// pinned when «IPv6 first» is on (an IPv6-only server with it off is left for the helper to resolve). Null = pin nothing.
    public static AddressPin? Pin(string host, IEnumerable<string> addresses, bool ipv6First, string? retryAddress, FamilyMemory memory)
    {
        host = host.Trim().ToLowerInvariant(); var ordered = OrderAddresses(host, addresses, ipv6First, memory).ToList();
        var address = retryAddress is not null && ordered.Contains(retryAddress) ? retryAddress : ordered.FirstOrDefault() ?? "";
        if (address.Length == 0 || (address.Contains(':') && !ipv6First)) return null;
        return new AddressPin(host, address, ordered);
    }

    /// `hy2://auth@name:443,5000-6000/?…` → the same URI with the address instead of the name.
    public static string ReplaceServerHost(string uri, string address)
    {
        var parts = UrlSplit.Parse(uri); var netloc = parts.Netloc; int at = netloc.LastIndexOf('@'); var userinfo = at >= 0 ? netloc[..(at + 1)] : ""; var hostport = netloc[(at + 1)..];
        string rest; if (hostport.StartsWith('[')) rest = hostport[(hostport.IndexOf(']') + 1)..]; else { int c = hostport.IndexOf(':'); rest = c < 0 ? "" : hostport[c..]; }
        return parts.With(netloc: userinfo + (address.Contains(':') ? $"[{address}]" : address) + rest).Geturl();
    }
}

/// One address a helper is pinned to, with all the server's addresses in the order of attempts.
public sealed record AddressPin(string Host, string Address, IReadOnlyList<string> Ordered, string Source = "")
{
    public bool IsV6 => Address.Contains(':');
    /// The first address of the other family (what a silent IPv6 falls back to), or null.
    public string? Fallback => ServerFamily.OtherFamily(Ordered, Address);
}

/// Per server name: which family worked last and which did not answer.
public sealed class FamilyMemory(TimeSpan? ttl = null)
{
    sealed class Entry { public int Worked, Failed; public DateTime At; }
    readonly Dictionary<string, Entry> _entries = new(); readonly object _gate = new(); readonly TimeSpan _ttl = ttl ?? TimeSpan.FromMinutes(30); const int MaxEntries = 256;

    Entry? Fresh(string name) { if (!_entries.TryGetValue(name, out var e)) return null; if (DateTime.UtcNow - e.At > _ttl) { _entries.Remove(name); return null; } return e; }
    void Store(string name, Entry e) { if (!_entries.ContainsKey(name) && _entries.Count >= MaxEntries) _entries.Remove(_entries.MinBy(kv => kv.Value.At).Key); e.At = DateTime.UtcNow; _entries[name] = e; }

    public bool PreferIpv6(string name, bool dflt) { lock (_gate) { var e = Fresh(name); if (e is null) return dflt; if (e.Worked != 0) return e.Worked == 6; if (e.Failed == 6) return false; if (e.Failed == 4) return true; return dflt; } }
    public bool WorkedIpv6(string name) { lock (_gate) return Fresh(name)?.Worked == 6; }
    public void Succeeded(string name, int family) { if (name.Length == 0 || family is not (4 or 6)) return; lock (_gate) Store(name, new Entry { Worked = family }); }
    public void Failed(string name, string address) { int f = address.Contains(':') ? 6 : 4; if (name.Length == 0) return; lock (_gate) { var e = Fresh(name) ?? new Entry(); if (e.Worked == f) e.Worked = 0; e.Failed = f; Store(name, e); } }
    public void Reset() { lock (_gate) _entries.Clear(); }
}

/// «IPv6 first» for the temporary cores of the checks (port of `probe_ipv6_first`): the setting is on and the network has IPv6; the network is looked at no more than once in 30 s.
public sealed class CachedIpv6Gate(Func<bool> setting, Func<bool> networkHasIpv6, Func<DateTime>? clock = null)
{
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow); readonly object _gate = new(); DateTime _at; bool _value; bool _known;
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    public bool Value()
    {
        if (!setting()) return false;
        lock (_gate) { var now = _clock(); if (_known && now - _at < Ttl) return _value; }
        var fresh = networkHasIpv6();
        lock (_gate) { _value = fresh; _at = _clock(); _known = true; }
        return fresh;
    }
}

public static class UplinkIpv6
{
    /// A global address of the network itself (not link-local, not ULA, not a tunnel over IPv4: Teredo 2001::/32 and 6to4 2002::/16).
    public static bool IsNativeGlobal(string value)
    {
        if (!System.Net.IPAddress.TryParse(value.Split('%')[0], out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return false;
        var b = ip.GetAddressBytes(); if ((b[0] & 0xE0) != 0x20) return false;   // 2000::/3
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0) return false; if (b[0] == 0x20 && b[1] == 0x02) return false;
        return true;
    }

    /// Whether the main connection of the PC has its own global IPv6 (an up adapter with an IPv4 gateway, not a tunnel, the lowest index). Without it nothing changes: an IPv6 attempt would only lose time.
    public static bool Has(string? ownTunInterface = null)
    {
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().OrderBy(n => { try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? int.MaxValue; } catch (System.Net.NetworkInformation.NetworkInformationException) { return int.MaxValue; } }))
            {
                if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || n.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                if (n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) || (ownTunInterface is not null && n.Name.Equals(ownTunInterface, StringComparison.OrdinalIgnoreCase))) continue;
                var props = n.GetIPProperties();
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any))) continue;
                return props.UnicastAddresses.Any(a => IsNativeGlobal(a.Address.ToString()));   // the first such adapter is the main connection
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        return false;
    }
}
