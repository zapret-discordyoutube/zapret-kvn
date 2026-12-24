using System.Net;
using Microsoft.Win32;
namespace Kvn.Services;

/// The names and addresses of a private network this PC is in through another program: Tailscale, a company VPN (2026-12-24). In proxy mode a browser hands a NAME to our proxy, so Windows is never asked and the
/// VPN server gets a name only the private network knows. Measured on win10 with the real Tailscale beside 1.0.17: `http://homeserver:18181` opened, the full name, the 100.x address and a `home.arpa` name ended with 502.
/// They are left out of the proxy like the home network is; Windows then finds the name and the way by itself.
/// Which names: the ones Windows asks a separate DNS server for (its name resolution policy, NRPT), and only when that server is inside a private network. DNS services that open blocked sites write rules there too, with
/// public servers: such a site has to stay in the VPN.
public static class PrivateNames
{
    /// Names that are private by definition: every name of a tailnet, and the home domain of RFC 8375. They stand even when Tailscale starts after the connect.
    static readonly string[] Always = { "ts.net", "home.arpa" };
    /// 100.64.0.0/10, the addresses of Tailscale and of a provider's own network, as the masks of the Windows proxy.
    static readonly string[] SharedAddresses = Enumerable.Range(64, 64).Select(n => $"100.{n}.*").ToArray();
    const int Limit = 60;

    public sealed record Rule(IReadOnlyList<string> Names, string Servers);

    /// The domains of `rules` that belong to a private network. A rule for every name («.») and the reverse zones say nothing about a site.
    public static IReadOnlyList<string> Domains(IEnumerable<Rule> rules) => rules.Where(r => Servers(r.Servers) is { Count: > 0 } s && s.All(IsPrivate)).SelectMany(r => r.Names)
        .Select(n => n.Trim().Trim('.').ToLowerInvariant()).Where(n => IsDomain(n) && n != "arpa" && !n.EndsWith("in-addr.arpa") && !n.EndsWith("ip6.arpa"))
        .Except(Always).Distinct().Order(StringComparer.Ordinal).Take(Limit).ToList();

    /// The exceptions of the Windows proxy: what is always left out, and `domains`.
    public static string ProxyBypass(IReadOnlyList<string> domains) =>
        string.Join(';', ProxyPlan.Bypass.Split(';').SkipLast(1).Concat(SharedAddresses).Concat(Always.Concat(domains).SelectMany(d => new[] { "*." + d, d })).Append("<local>"));

    /// The same for `NO_PROXY`.
    public static string NoProxy(IReadOnlyList<string> domains) => string.Join(',', new[] { EnvProxyPlan.NoProxy, "100.64.0.0/10" }.Concat(Always.Concat(domains).Select(d => "." + d)));

    static List<IPAddress> Servers(string text)
    {
        var all = text.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).ToList();
        return all.Any(ip => ip is null) ? new() : all!;
    }

    /// A server inside a private network. The PC itself is not one: a local DNS program answers for the whole internet.
    static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false; var b = ip.GetAddressBytes();
        return b.Length == 16 ? (b[0] & 0xFE) == 0xFC : b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    static bool IsDomain(string name) => name.Length is > 0 and <= 253 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') && name.Split('.').All(l => l.Length is > 0 and <= 63);

    /// The name resolution policy of this PC: the rules programs wrote and the ones of a group policy.
    public static IReadOnlyList<Rule> ReadWindows()
    {
        var rules = new List<Rule>();
        foreach (var path in new[] { @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig", @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig" })
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(path); if (root is null) continue;
                foreach (var id in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(id); if (k is null) continue;
                    var names = k.GetValue("Name") switch { string[] many => many, string one => new[] { one }, _ => Array.Empty<string>() };
                    if (names.Length > 0 && k.GetValue("GenericDNSServers") is string servers) rules.Add(new(names, servers));
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }   // no right to read: the names that are always private still stand
        return rules;
    }
}
