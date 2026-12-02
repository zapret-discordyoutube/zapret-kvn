using System.Net;
using System.Net.NetworkInformation;
namespace Kvn.Cores;

/// Port of `network/connection_family.py`: over which address family the app is connected to the VPN server (IPv6 or IPv4).
/// The decision belongs to the core (sing-box races the families with a memory) or to the app (Hysteria, Naive and Amnezia are pinned to one address), so «which»
/// is READ from what came out: a server pinned by the app = the pinned address's family; otherwise the table of ESTABLISHED TCP connections of the system, where a
/// connection to one of the server's addresses has an IPv6 or an IPv4 remote. It is what the OS sees: no probes into the network, no core patch. UDP has no such
/// table (Hysteria and WireGuard are pinned and come through `pinned`), and an entry through WARP is a connection to the WARP edge, not to the server: the answer is null.
public static class ConnectionFamily
{
    public static string Label(int? family) => family switch { 4 => "IPv4", 6 => "IPv6", _ => "" };

    static IPAddress Norm(IPAddress a)
    {
        if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return a;   // `ScopeId` throws for an IPv4 address
        if (a.ScopeId != 0) a = new IPAddress(a.GetAddressBytes());   // the zone is not part of the address the server was resolved to
        return a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
    }

    /// 4 or 6 by the connections to the server's addresses; null = none. With both families, the one with more connections (a tie goes to IPv4).
    public static int? OfConnections(IEnumerable<IPAddress> remotes, IEnumerable<string> addresses)
    {
        var known = new HashSet<IPAddress>();
        foreach (var value in addresses) if (IPAddress.TryParse(value.Split('%')[0], out var a)) known.Add(Norm(a));
        int v4 = 0, v6 = 0;
        foreach (var remote in remotes) { var a = Norm(remote); if (!known.Contains(a)) continue; if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) v6++; else v4++; }
        if (v4 == 0 && v6 == 0) return null;
        return v6 > v4 ? 6 : 4;
    }

    /// The remote addresses of the ESTABLISHED TCP connections of this machine (both families, no network traffic).
    public static IReadOnlyList<IPAddress> EstablishedRemotes() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Where(c => c.State == TcpState.Established).Select(c => c.RemoteEndPoint.Address).ToList();

    /// The family of the current connection to `host` (4, 6 or null). `pinned` (4/6) is taken as it is and nothing is read.
    public static async Task<int?> ObserveAsync(string host, int? pinned, BootstrapDns? dns, CancellationToken ct = default)
    {
        if (pinned is 4 or 6) return pinned;
        IReadOnlyCollection<string> addresses;
        if (IPAddress.TryParse(host, out var literal)) addresses = new[] { literal.ToString() };
        else
        {
            if (dns is null) return null;
            try { addresses = (await dns.ResolveAsync(host, TimeSpan.FromSeconds(5), ct, allowSystem: false)).Addresses; }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException) { addresses = dns.CachedAddresses(host); }
        }
        if (addresses.Count == 0) return null;
        return OfConnections(EstablishedRemotes(), addresses);
    }
}
