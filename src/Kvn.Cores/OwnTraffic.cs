using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
namespace Kvn.Cores;

/// The program's own «straight» requests (owner 2026-12-25: what the service says and what the person tells it must get through when the line is dead). While our TUN holds the default route a plain socket goes into the tunnel, so «straight» was only a name:
/// with a dead line nothing got out. The one place that takes such a request past our own TUN: the socket is bound to the network card that has the default gateway, and the name is resolved the same way (the DNS of the system leads into the tunnel too).
/// Used by the reports, complaints, marks, diagnostics, subscriptions, the doors of the service and the updates.
public static class OwnTraffic
{
    /// The name of our TUN adapter while a TUN session runs; null = the default route is the network's own. Set once by the program.
    public static Func<string?> TunNow { get; set; } = () => null;

    static readonly TimeSpan NameLife = TimeSpan.FromMinutes(10), NameWait = TimeSpan.FromSeconds(2);
    static readonly ConcurrentDictionary<string, (IPAddress[] Addresses, DateTime At)> Names = new();
    static readonly BootstrapDns Dns = new(lookup: (server, host, timeout, ct) => BootstrapDns.DohLookupAsync(server, host, timeout, ct, GoStraight));

    /// The connections of this handler go past our TUN when there is one; without it nothing is changed.
    public static void GoStraight(SocketsHttpHandler handler)
    {
        handler.UseProxy = false; if (Tun() is null) return;
        handler.ConnectCallback = async (context, ct) => new NetworkStream(await ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct), ownsSocket: true);
    }

    static string? Tun() { try { return TunNow() is { Length: > 0 } name ? name : null; } catch (Exception) { return null; } }

    /// Our TUN holds the default route now, so a straight request has to be taken past it.
    public static bool PastTun => Tun() is not null;

    /// Binds one socket past our TUN; true when there is no TUN. False = there is one and no network card with a gateway for this kind of address.
    public static bool Bind(Socket socket) => Tun() is not { } tun || PhysicalUplink.Bind(socket, tun);

    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return new[] { literal };
        if (Names.TryGetValue(host, out var known) && DateTime.UtcNow - known.At < NameLife) return known.Addresses;
        var found = (await Dns.ResolveAsync(host, NameWait, ct)).Addresses.Select(IPAddress.Parse).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(4).ToArray();
        if (found.Length > 0) Names[host] = (found, DateTime.UtcNow); return found;
    }

    /// The encrypted lookup of the path check, past our TUN when there is one.
    public static Task<HashSet<string>> ResolveDohAsync(string host) => (PastTun ? Dns : new BootstrapDns()).ResolveDohAsync(host);

    /// The addresses of a public name as this computer's own network sees them: the system resolver, or, while our TUN holds the default route, an encrypted question past it (the resolver of the system leads into the tunnel).
    public static async Task<HashSet<string>> LookupAsync(string host)
    {
        if (!PastTun) return (await System.Net.Dns.GetHostAddressesAsync(host)).Select(a => a.ToString().ToLowerInvariant()).ToHashSet();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return (await ResolveAsync(host, cts.Token)).Select(a => a.ToString().ToLowerInvariant()).ToHashSet();
    }

    /// One plain connection to a known address, past our TUN when there is one.
    public static async Task<Socket> DialAsync(string address, int port, TimeSpan timeout)
    {
        var ip = IPAddress.Parse(address); var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try { if (!Bind(s)) throw new SocketException((int)SocketError.NetworkUnreachable); using var cts = new CancellationTokenSource(timeout); await s.ConnectAsync(new IPEndPoint(ip, port), cts.Token); return s; } catch { s.Dispose(); throw; }
    }

    static async Task<Socket> ConnectAsync(string host, int port, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var address in await ResolveAsync(host, ct))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var one = CancellationTokenSource.CreateLinkedTokenSource(ct); one.CancelAfter(TimeSpan.FromSeconds(3));
            try { if (!Bind(socket)) throw new IOException("нет сетевой карты с выходом в интернет"); await socket.ConnectAsync(new IPEndPoint(address, port), one.Token); return socket; }
            catch (Exception e) when (e is SocketException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { socket.Dispose(); last = e; }
            catch { socket.Dispose(); throw; }
        }
        throw new IOException("мимо VPN адрес не ответил", last);
    }
}
