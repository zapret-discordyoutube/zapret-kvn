using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
namespace Kvn.Cores;

/// The physical interface the AWG UDP socket must bind to (the helper needs a valid non-zero index, no default-bind fallback), and the DNS of that adapter.
/// The OS decides: `GetBestInterfaceEx` names the interface that reaches the server, which is the physical uplink even while a tunnel holds the default route.
public static class PhysicalUplink
{
    [DllImport("iphlpapi.dll")] static extern int GetBestInterfaceEx(byte[] destination, out uint index);

    public sealed record Uplink(int InterfaceIndex, IReadOnlyList<string> Dns);

    public static async Task<Uplink> ResolveAsync(string? destinationIpv4, int attempts = 5, TimeSpan? retryDelay = null, CancellationToken ct = default, string? ownTun = null)
    {
        for (int i = 0; i < attempts; i++)
        {
            var found = TryResolve(destinationIpv4 ?? "8.8.8.8", ownTun); if (found is not null) return found;
            if (i + 1 < attempts) await Task.Delay(retryDelay ?? TimeSpan.FromMilliseconds(300), ct);   // the uplink can be briefly missing during a network change
        }
        throw new InvalidOperationException("Физический интерфейс для UDP-транспорта Amnezia не найден");
    }

    /// Sends one socket of the app past our own TUN: bound to the network card that has the default gateway (`IP_UNICAST_IF`, what the cores do for their own sockets). False = no such card.
    public static bool Bind(Socket socket, string tunInterface)
    {
        bool v6 = socket.AddressFamily == AddressFamily.InterNetworkV6;
        foreach (var n in NetworkAdapters.All().Where(n => n.OperationalStatus == OperationalStatus.Up && n.Name != tunInterface && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)))
        {
            if (NetworkAdapters.Properties(n) is not { } ip || !ip.GatewayAddresses.Any(g => g.Address.AddressFamily == socket.AddressFamily && !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any))) continue;
            int index; try { index = (v6 ? ip.GetIPv6Properties()?.Index : ip.GetIPv4Properties()?.Index) ?? 0; } catch (NetworkInformationException) { continue; } if (index <= 0) continue;
            socket.SetSocketOption(v6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP, (SocketOptionName)31, v6 ? index : IPAddress.HostToNetworkOrder(index)); return true;
        }
        return false;
    }

    /// The name of the card that leads to this address past our own TUN; null = none is known. A core of its own that looks for «the main card» beside a running TUN finds the TUN (win10, 2027-01-01).
    public static string? CardPast(string destinationIpv4, string ownTun) => IPAddress.TryParse(destinationIpv4, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && TryResolve(destinationIpv4, ownTun) is { } up ? NetworkAdapters.All().FirstOrDefault(n => NetworkAdapters.IPv4Index(n) == up.InterfaceIndex && n.Name != ownTun)?.Name : null;

    /// `ownTun`: our own adapter while a connection is up. Windows names it as the best way to any address then, and its kind does not always say «tunnel».
    public static Uplink? TryResolve(string destinationIpv4, string? ownTun = null)
    {
        var nics = NetworkAdapters.All();
        int Index(NetworkInterface n) => NetworkAdapters.IPv4Index(n) ?? 0;
        bool Usable(NetworkInterface n) => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) && n.Name != ownTun;
        bool Leads(NetworkInterface n) => NetworkAdapters.Properties(n)?.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) == true;
        Uplink Make(NetworkInterface n, int index) => new(index, NetworkAdapters.Properties(n)?.DnsAddresses.Select(a => a.ToString()).ToList() ?? new List<string>());

        var ip = IPAddress.Parse(destinationIpv4); var sa = new byte[16]; sa[0] = 2; ip.GetAddressBytes().CopyTo(sa, 4);   // sockaddr_in
        if (GetBestInterfaceEx(sa, out var best) == 0 && best > 0)
        {
            var nic = nics.FirstOrDefault(n => Index(n) == (int)best);
            if (nic is null) return new Uplink((int)best, Array.Empty<string>());
            if (Usable(nic)) return Make(nic, (int)best);
        }
        // Fallback: an up adapter with a routable IPv4 address that is not a loopback or tunnel, the lowest index for determinism.
        var pick = nics.Where(n => n.OperationalStatus == OperationalStatus.Up && Usable(n) && Index(n) > 0
                && NetworkAdapters.Properties(n) is { } own && own.UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.")))
            .OrderByDescending(n => ownTun is not null && Leads(n)).ThenBy(Index).FirstOrDefault();   // beside our own TUN a card with a gateway first: a virtual adapter without one leads nowhere
        return pick is null ? null : Make(pick, Index(pick));
    }
}
