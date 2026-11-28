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
                var props = n.GetIPProperties();
                var gateway = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                var address = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."));
                if (gateway is null || address is null) continue;
                return $"{n.Id}|{address.Address}|{gateway.Address}";
            }
        }
        catch (NetworkInformationException) { }
        return "";
    }
    static int IndexOf(NetworkInterface n) { try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? int.MaxValue; } catch (NetworkInformationException) { return int.MaxValue; } }
}
