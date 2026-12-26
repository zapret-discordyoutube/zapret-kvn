using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// The way in for a TV that has only a DNS field. The TLS hello is the real one of this platform's TLS stack; the live test is a «TV»: it knows nothing but the DNS server and opens real sites through a real core.
public class TvDoorTests
{
    /// A real question as a resolver sends it: id, «recursion desired», one question, class IN.
    static byte[] Ask(string name, ushort type)
    {
        var b = new List<byte> { 0x4B, 0x56, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; foreach (var l in name.Split('.')) { b.Add((byte)l.Length); b.AddRange(Encoding.ASCII.GetBytes(l)); } b.AddRange(new byte[] { 0, (byte)(type >> 8), (byte)type, 0, 1 }); return b.ToArray();
    }

    static async Task<byte[]> RealHelloAsync(string site)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); using var client = new TcpClient(); var connect = client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port); using var server = await listener.AcceptTcpClientAsync(); await connect;
        using var tls = new SslStream(client.GetStream()); var hello = tls.AuthenticateAsClientAsync(site); var buffer = new byte[16384]; int n = 0;
        while (TvWire.TlsName(buffer.AsSpan(0, n)).State == FirstBytes.NeedMore) n += await server.GetStream().ReadAsync(buffer.AsMemory(n)).AsTask().WaitAsync(TimeSpan.FromSeconds(60));
        server.Close(); try { await hello; } catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException) { } return buffer[..n];
    }

    [Fact]
    public async Task The_site_is_read_from_a_real_hello_whole_or_cut_anywhere_and_split_into_records()
    {
        var hello = await RealHelloAsync("www.youtube.com"); Assert.Equal((FirstBytes.Name, "www.youtube.com"), TvWire.TlsName(hello));
        for (int cut = 0; cut < hello.Length; cut++) Assert.Equal(FirstBytes.NeedMore, TvWire.TlsName(hello.AsSpan(0, cut)).State);
        var body = hello[5..]; var records = body.Chunk(100).SelectMany(p => new byte[] { 22, 3, 1, (byte)(p.Length >> 8), (byte)p.Length }.Concat(p)).ToArray(); Assert.Equal((FirstBytes.Name, "www.youtube.com"), TvWire.TlsName(records));
        Assert.Equal(FirstBytes.NoName, TvWire.TlsName(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_9.6\r\n")).State);
    }

    [Fact]
    public void The_host_of_a_plain_request_is_read_and_an_address_or_a_home_name_is_refused()
    {
        static (FirstBytes, string) Read(string text) => TvWire.HttpName(Encoding.ASCII.GetBytes(text));
        Assert.Equal((FirstBytes.Name, "example.com"), Read("GET / HTTP/1.1\r\nUser-Agent: Mozilla/5.0 (Linux; U; VIDAA)\r\nHost: example.com:80\r\n")); Assert.Equal(FirstBytes.NeedMore, Read("GET / HTTP/1.1\r\nHost: exam").Item1);
        foreach (var host in new[] { "192.168.1.1", "router.lan", "nas.local", "localhost", "printer" }) Assert.Equal(FirstBytes.NoName, Read($"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n").Item1);
    }

    [Fact]
    public void A_question_gets_this_PC_for_an_address_and_an_empty_answer_for_everything_else()
    {
        var ask = Ask("www.youtube.com", TvWire.A); var q = TvWire.Question(ask); Assert.Equal(("www.youtube.com", TvWire.A, ask.Length), q);
        var reply = TvWire.Answer(ask, q!.Value.End, new[] { IPAddress.Parse("192.168.1.20") }, 60); Assert.Equal(ask[..2], reply[..2]); Assert.Equal(0x81, reply[2]); Assert.Equal(1, reply[7]); Assert.Equal(new byte[] { 192, 168, 1, 20 }, reply[^4..]);
        var none = TvWire.Answer(ask, q.Value.End, Array.Empty<IPAddress>(), 60); Assert.Equal(0, none[7]); Assert.Equal(0, none[3] & 15);
        Assert.Null(TvWire.Question(reply)); Assert.Null(TvWire.Question(ask.AsSpan(0, 15)));
        Assert.True(TvWire.IsClock("pool.ntp.org")); Assert.True(TvWire.IsClock("time.google.com")); Assert.False(TvWire.IsClock("www.nytimes.com"));
    }

    static async Task<IPAddress[]> LookUpAsync(IPAddress dns, string name, ushort type = TvWire.A)
    {
        using var s = new UdpClient(); await s.SendAsync(Ask(name, type), new IPEndPoint(dns, 53)); var got = (await s.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10))).Buffer; int count = got[7]; var found = new List<IPAddress>(); int at = Ask(name, type).Length;
        for (int i = 0; i < count; i++) { found.Add(new IPAddress(got.AsSpan(at + 12, 4))); at += 16; } return found.ToArray();
    }

    /// KVN_TV_DOOR_CORE = the HTTP port of a running core with a real server; needs the ports 53, 80 and 443 of 127.0.0.2 (root on Linux).
    [Fact]
    public async Task Live_a_TV_with_nothing_but_the_DNS_field_opens_real_sites_through_the_VPN()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("KVN_TV_DOOR_CORE"), out var core)) return;
        var home = IPAddress.Parse("127.0.0.2"); int port = core; var steps = new System.Collections.Concurrent.ConcurrentQueue<TvStep>(); await using var door = new TvDoor(() => port, allowLoopback: true) { Reached = steps.Enqueue }; Assert.Equal("", door.Open(home));
        using var tv = new HttpClient(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.Zero, ConnectCallback = async (c, ct) => { var to = await LookUpAsync(home, c.DnsEndPoint.Host); Assert.Equal(new[] { home }, to); var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(new IPEndPoint(to[0], c.DnsEndPoint.Port), ct); return new NetworkStream(s, true); } }) { Timeout = TimeSpan.FromSeconds(40) };
        using var past = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(40) };
        static string Exit(string trace) => trace.Split('\n').First(l => l.StartsWith("ip=")); const string Trace = "https://www.cloudflare.com/cdn-cgi/trace";
        Assert.Equal(HttpStatusCode.NoContent, (await tv.GetAsync("https://www.youtube.com/generate_204")).StatusCode); Assert.Contains("Example Domain", await tv.GetStringAsync("http://example.com/"));
        var direct = Exit(await past.GetStringAsync(Trace)); Assert.True(Exit(await tv.GetStringAsync(Trace)) != direct, "the TV must leave through the VPN");
        var clock = System.Diagnostics.Stopwatch.StartNew(); var bytes = (await tv.GetByteArrayAsync("https://dl.google.com/go/go1.22.0.linux-amd64.tar.gz")).Length; Assert.True(bytes > 60_000_000); var mbit = bytes * 8 / 1e6 / clock.Elapsed.TotalSeconds;
        var pages = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => tv.GetAsync("https://www.gstatic.com/generate_204"))); Assert.All(pages, p => Assert.Equal(HttpStatusCode.NoContent, p.StatusCode));
        Assert.DoesNotContain(home, await LookUpAsync(home, "pool.ntp.org")); Assert.Empty(await LookUpAsync(home, "www.youtube.com", 65)); Assert.Empty(await LookUpAsync(home, "www.youtube.com", 28)); Assert.NotEmpty(door.Guests); Assert.Equal(new[] { TvStep.Asked, TvStep.OpenedByVpn }, steps);   // each once, whatever the number of sites
        port = 0; Assert.True(Exit(await tv.GetStringAsync(Trace)) == direct, "with the VPN off the TV goes past it"); Assert.Equal(new[] { TvStep.Asked, TvStep.OpenedByVpn, TvStep.OpenedPast }, steps);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "kvn-tv-door.txt"), FormattableString.Invariant($"youtube 204, http page, exit differs, {mbit:0} Mbit/s, 40 at once, VPN off = direct"));
    }
}
