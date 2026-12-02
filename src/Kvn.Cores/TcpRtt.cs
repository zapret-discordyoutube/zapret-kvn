using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
namespace Kvn.Cores;

/// The round-trip time of a LIVE TCP connection, as the Windows kernel itself measures it (TCP extended statistics, «path» group: the smoothed RTT of the connection's own acknowledgements). No packet is sent for it: the number is read from the
/// system, so the latency to the server of the tunnel's own connection costs the network nothing and cannot be told from the traffic that is there anyway (owner 2026-11-29: a probe right after connecting is a pattern a filter can learn).
/// Needs administrator rights (the app has them for TUN) and the statistics must be switched on for the connection: they fill from that moment, with the next acknowledgements. TCP only: UDP protocols have no such number.
public static class TcpRtt
{
    const int PathStats = 3;   // TcpConnectionEstatsPath
    const int PathRodBytes = 40 * 4;   // TCP_ESTATS_PATH_ROD_v0: forty ULONG counters
    const int SmoothedRttOffset = 27 * 4, MinRttOffset = 30 * 4, CountRttOffset = 32 * 4;

    [StructLayout(LayoutKind.Sequential)] struct Row4 { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort; }
    [StructLayout(LayoutKind.Sequential)] struct Row6 { public uint State; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddr; public uint LocalScope, LocalPort; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddr; public uint RemoteScope, RemotePort; }
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcpConnectionEStats(ref Row4 row, int type, byte[] rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcpConnectionEStats(ref Row4 row, int type, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);
    [DllImport("iphlpapi.dll")] static extern uint SetPerTcp6ConnectionEStats(ref Row6 row, int type, byte[] rw, uint rwVersion, uint rwSize, uint offset);
    [DllImport("iphlpapi.dll")] static extern uint GetPerTcp6ConnectionEStats(ref Row6 row, int type, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);

    static uint Port(int p) => (uint)(ushort)IPAddress.HostToNetworkOrder((short)p);
    static Row4 R4(IPEndPoint local, IPEndPoint remote) => new() { State = 5, LocalAddr = BitConverter.ToUInt32(local.Address.GetAddressBytes(), 0), LocalPort = Port(local.Port), RemoteAddr = BitConverter.ToUInt32(remote.Address.GetAddressBytes(), 0), RemotePort = Port(remote.Port) };
    static Row6 R6(IPEndPoint local, IPEndPoint remote) => new() { State = 5, LocalAddr = local.Address.GetAddressBytes(), LocalScope = (uint)local.Address.ScopeId, LocalPort = Port(local.Port), RemoteAddr = remote.Address.GetAddressBytes(), RemoteScope = (uint)remote.Address.ScopeId, RemotePort = Port(remote.Port) };

    /// Switch the statistics on for one connection. False: refused (no administrator rights, or the connection is gone).
    public static bool Enable(IPEndPoint local, IPEndPoint remote)
    {
        var rw = new byte[] { 1 };
        try { if (remote.AddressFamily == AddressFamily.InterNetworkV6) { var r = R6(local, remote); return SetPerTcp6ConnectionEStats(ref r, PathStats, rw, 0, 1, 0) == 0; } else { var r = R4(local, remote); return SetPerTcpConnectionEStats(ref r, PathStats, rw, 0, 1, 0) == 0; } }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// The kernel's smoothed round-trip time (ms) and the number of samples behind it; null when the statistics are not on, not filled yet, or not readable.
    public static (int SmoothedMs, int MinMs, int Samples)? Read(IPEndPoint local, IPEndPoint remote)
    {
        var rod = Marshal.AllocHGlobal(PathRodBytes);
        try
        {
            for (int i = 0; i < PathRodBytes; i += 4) Marshal.WriteInt32(rod, i, 0);
            uint code;
            if (remote.AddressFamily == AddressFamily.InterNetworkV6) { var r = R6(local, remote); code = GetPerTcp6ConnectionEStats(ref r, PathStats, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, PathRodBytes); }
            else { var r = R4(local, remote); code = GetPerTcpConnectionEStats(ref r, PathStats, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, PathRodBytes); }
            if (code != 0) return null;
            var all = new int[PathRodBytes / 4]; Marshal.Copy(rod, all, 0, all.Length);
            return Plausible(all) ? (all[27], all[30], all[32]) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { Marshal.FreeHGlobal(rod); }
    }

    /// The kernel sometimes hands back a block that is not the path counters of this connection (seen on a loopback pair: whole blocks of noise, a «smoothed RTT» of 32763 ms and of hundreds of millions). A real block is consistent: samples were taken, min <= smoothed <= max, the mean of all samples lies between min and max, and nothing is longer than a minute.
    public static bool Plausible(int[] c)
    {
        if (c.Length < 33) return false; int smoothed = c[27], max = c[29], min = c[30], sum = c[31], count = c[32];
        if (count <= 0 || smoothed < 0 || min < 0 || max < min || smoothed < min || smoothed > max || max > 60_000) return false;
        double mean = (double)(uint)sum / (uint)count; return mean >= min - 1 && mean <= max + 1;
    }

    /// All forty counters of the path group of one connection (for checking the offsets against a real connection); null when not readable.
    public static int[]? ReadAll(IPEndPoint local, IPEndPoint remote)
    {
        var rod = Marshal.AllocHGlobal(PathRodBytes);
        try
        {
            for (int i = 0; i < PathRodBytes; i += 4) Marshal.WriteInt32(rod, i, 0); uint code;
            if (remote.AddressFamily == AddressFamily.InterNetworkV6) { var r = R6(local, remote); code = GetPerTcp6ConnectionEStats(ref r, PathStats, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, PathRodBytes); }
            else { var r = R4(local, remote); code = GetPerTcpConnectionEStats(ref r, PathStats, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, PathRodBytes); }
            if (code != 0) return null; var all = new int[PathRodBytes / 4]; Marshal.Copy(rod, all, 0, all.Length); return all;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { Marshal.FreeHGlobal(rod); }
    }

    /// The established connections of this machine to `remoteAddress:port` (a tunnel's own connection to its server): (local, remote) pairs.
    public static IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> ConnectionsTo(IEnumerable<IPAddress> remoteAddresses, int port)
    {
        var set = remoteAddresses.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToHashSet();
        return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
            .Where(c => c.State == System.Net.NetworkInformation.TcpState.Established && c.RemoteEndPoint.Port == port && set.Contains(c.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? c.RemoteEndPoint.Address.MapToIPv4() : c.RemoteEndPoint.Address))
            .Select(c => (c.LocalEndPoint, c.RemoteEndPoint)).ToList();
    }
}
