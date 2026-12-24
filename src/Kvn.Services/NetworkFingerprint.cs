using System.Net.NetworkInformation;
using System.Net.Sockets;
namespace Kvn.Services;

/// The identity of the physical way to the internet: the adapter, its address and its gateway. It ignores our own TUN adapter (its appearance is
/// not a change of the network, and reconnecting on it would loop). An empty string means "no network at the moment".
public static class NetworkFingerprint
{
    public static string Current(string? ownTunInterface = null)
    {
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().OrderBy(IndexOf))
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (ownTunInterface is not null && (n.Name.Equals(ownTunInterface, StringComparison.OrdinalIgnoreCase) || n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase))) continue;
                if (Kvn.Cores.NetworkAdapters.Properties(n) is not { } props) continue;   // gone meanwhile: the others still say which network this is
                var gateway = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                var address = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."));
                if (gateway is null || address is null) continue;
                return $"{n.Id}|{address.Address}|{gateway.Address}";
            }
        }
        catch (NetworkInformationException) { }
        return "";
    }
    /// The adapters a TUN start can leave through, for the journal (field report 2026-12-04: on one PC every direct connection out of the TUN, the NaiveProxy and Hysteria helpers' own included, got no answer
    /// while the same servers worked in the proxy mode; which adapter carried them was nowhere to be read). Names and kinds only, never an address. The first one is where Windows sends a default route first.
    public static string Describe(string? ownTunInterface = null)
    {
        var all = new List<string>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().OrderBy(IndexOf))
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (ownTunInterface is not null && n.Name.Equals(ownTunInterface, StringComparison.OrdinalIgnoreCase)) continue;
                if (Kvn.Cores.NetworkAdapters.Properties(n) is not { } props) continue; bool v4 = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)), v6 = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetworkV6 && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
                if (!v4 && !v6) continue;   // no default route through it: never a way out
                all.Add($"«{n.Name}» ({n.Description}, {n.NetworkInterfaceType}, шлюз {(v4 && v6 ? "IPv4+IPv6" : v4 ? "IPv4" : "IPv6")})");
            }
        }
        catch (NetworkInformationException) { }
        return all.Count == 0 ? "адаптеров со шлюзом нет" : string.Join("; ", all);
    }
    static int IndexOf(NetworkInterface n) => Kvn.Cores.NetworkAdapters.IPv4Index(n) ?? int.MaxValue;
}
