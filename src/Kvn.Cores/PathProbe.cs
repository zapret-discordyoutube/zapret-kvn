using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
namespace Kvn.Cores;

/// What one address family of a server answers: «проходит» (a real TLS handshake with the server's own name came back), «данные не пришли» (the connection opened but nothing answered the hello: the signature of a filter on the path that lets the
/// handshake of TCP through and drops the data), «соединение не открылось», «нет маршрута» (this PC has no route in that family), or «нет адреса» (DNS has no record of that family).
public sealed record PathResult(int Family, string Address, string Verdict, int? Ms, string Detail)
{
    public bool Passes => Verdict == PathProbe.Passes;
    public string Line => $"IPv{Family}{(Address.Length > 0 ? " " + Address : "")}: {Verdict}{(Ms is { } m ? $" ({m} мс)" : "")}{(Detail.Length > 0 ? " — " + Detail : "")}";
}

/// The «Проверка пути» of a server (owner request 2026-11-29, for the entries whose IPv4 is filtered on some networks while their IPv6 passes): for each family the trusted address of the server gets a TCP connection and a real TLS handshake
/// with the server's own name, exactly what a client's first packets do, so the answer is «the path works» or «the data does not arrive», not a ping. Raw sockets of this PC: with a TUN tunnel up they would enter the tunnel, so the caller must not run it then.
public static class PathProbe
{
    public const string Passes = "проходит", NoData = "данные не пришли", NoConnect = "соединение не открылось", NoRoute = "нет маршрута", NoAddress = "нет адреса";
    public static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(4), HelloWait = TimeSpan.FromSeconds(5);

    public static async Task<IReadOnlyList<PathResult>> RunAsync(string host, int port, BootstrapDns dns, CancellationToken ct = default)
    {
        IReadOnlyCollection<string> addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) addresses = new[] { literal.ToString() };
        else
        {
            try { addresses = (await dns.ResolveAsync(host, TimeSpan.FromSeconds(6), ct, allowSystem: false)).Addresses; }
            catch (Exception e) when (e is IOException or SocketException) { return new[] { new PathResult(0, "", NoAddress, null, "адрес сервера не узнать без открытого DNS: " + e.Message) }; }
        }
        var results = new List<PathResult>();
        foreach (var family in new[] { 4, 6 })
        {
            var address = addresses.FirstOrDefault(a => IPAddress.TryParse(a, out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 ? 6 : 4) == family);
            if (address is null) { results.Add(new PathResult(family, "", NoAddress, null, $"в DNS у имени нет записи {(family == 6 ? "AAAA" : "A")}")); continue; }
            results.Add(await OneAsync(family, address, host.Trim('[', ']'), port, ct));
        }
        return results;
    }

    static async Task<PathResult> OneAsync(int family, string address, string name, int port, CancellationToken ct)
    {
        var ip = IPAddress.Parse(address); using var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true }; var clock = Stopwatch.StartNew();
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct); connectCts.CancelAfter(ConnectWait);
            try { await socket.ConnectAsync(new IPEndPoint(ip, port), connectCts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new PathResult(family, address, NoConnect, null, $"нет ответа на открытие соединения за {ConnectWait.TotalSeconds:0} с"); }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported)
            { return new PathResult(family, address, NoRoute, null, family == 6 ? "у этого компьютера нет работающего IPv6 до этого адреса" : "до адреса нет маршрута"); }
            catch (SocketException e) { return new PathResult(family, address, NoConnect, null, e.SocketErrorCode.ToString()); }
            int opened = (int)clock.ElapsedMilliseconds;
            using var stream = new NetworkStream(socket, ownsSocket: false); using var tls = new SslStream(stream, false);
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(ct); helloCts.CancelAfter(HelloWait);
            try { await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name, RemoteCertificateValidationCallback = (_, _, _, _) => true }, helloCts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new PathResult(family, address, NoData, null, $"соединение открылось за {opened} мс, но на запрос ответа нет {HelloWait.TotalSeconds:0} с"); }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException) { return new PathResult(family, address, NoData, null, $"соединение открылось, ответ оборван: {e.GetType().Name}"); }
            return new PathResult(family, address, Passes, (int)clock.ElapsedMilliseconds, "");
        }
        catch (ObjectDisposedException) { return new PathResult(family, address, NoConnect, null, "отменено"); }
    }
}
