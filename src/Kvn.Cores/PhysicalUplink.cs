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

    public static async Task<Uplink> ResolveAsync(string? destinationIpv4, int attempts = 5, TimeSpan? retryDelay = null, CancellationToken ct = default)
    {
        for (int i = 0; i < attempts; i++)
        {
            var found = TryResolve(destinationIpv4 ?? "8.8.8.8"); if (found is not null) return found;
            if (i + 1 < attempts) await Task.Delay(retryDelay ?? TimeSpan.FromMilliseconds(300), ct);   // the uplink can be briefly missing during a network change
        }
        throw new InvalidOperationException("Физический интерфейс для UDP-транспорта Amnezia не найден");
    }

    public static Uplink? TryResolve(string destinationIpv4)
    {
        var nics = NetworkInterface.GetAllNetworkInterfaces();
        int Index(NetworkInterface n) { try { return n.GetIPProperties().GetIPv4Properties()?.Index ?? 0; } catch (NetworkInformationException) { return 0; } }
        bool Usable(NetworkInterface n) => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel);
        Uplink Make(NetworkInterface n, int index) => new(index, n.GetIPProperties().DnsAddresses.Select(a => a.ToString()).ToList());

        var ip = IPAddress.Parse(destinationIpv4); var sa = new byte[16]; sa[0] = 2; ip.GetAddressBytes().CopyTo(sa, 4);   // sockaddr_in
        if (GetBestInterfaceEx(sa, out var best) == 0 && best > 0)
        {
            var nic = nics.FirstOrDefault(n => Index(n) == (int)best);
            if (nic is null) return new Uplink((int)best, Array.Empty<string>());
            if (Usable(nic)) return Make(nic, (int)best);
        }
        // Fallback: an up adapter with a routable IPv4 address that is not a loopback or tunnel, the lowest index for determinism.
        var pick = nics.Where(n => n.OperationalStatus == OperationalStatus.Up && Usable(n) && Index(n) > 0
                && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.")))
            .OrderBy(Index).FirstOrDefault();
        return pick is null ? null : Make(pick, Index(pick));
    }
}
