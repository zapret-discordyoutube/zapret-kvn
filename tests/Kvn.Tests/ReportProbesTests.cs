using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Kvn.Services.Reports;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// The path-check probes on REAL sockets of this machine: a listening port, a closed one, a TLS server, a listener that closes at once or says nothing, an HTTP server that gives 64 KB, stalls or ends early. Only the names (DNS) are
/// stood in for, so that the ladder can be walked on loopback. What these probes see on a real censor's network is not proven here.
public class ReportProbesTests
{
    static (TcpListener Listener, int Port) Listen() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return (l, ((IPEndPoint)l.LocalEndpoint).Port); }
    static int ClosedPort() { var (l, p) = Listen(); l.Stop(); return p; }

    [Fact]
    public async Task Tcp_answers_on_a_listening_port_and_is_refused_on_a_closed_one()
    {
        var (l, port) = Listen(); try { Assert.Equal("answered", await ReportProbes.TcpAsync("127.0.0.1", port)); } finally { l.Stop(); }
        Assert.Equal("refused", await ReportProbes.TcpAsync("127.0.0.1", ClosedPort()));
    }

    static async Task<string> Hello(Func<TcpClient, Task> server, TimeSpan? timeout = null)
    {
        var (l, port) = Listen(); var accepted = Task.Run(async () => { using var c = await l.AcceptTcpClientAsync(); await server(c); });
        try { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(IPAddress.Loopback, port); var result = await ReportProbes.SystemHelloAsync(s, "example.test", timeout ?? TimeSpan.FromSeconds(30) /* a guard against a hang, not a measure: a loaded host needed more than 2 s for a loopback connection (gate of 1.1.1) */); await Task.WhenAny(accepted, Task.Delay(1500)); return result; } finally { l.Stop(); }
    }

    [Fact]
    public async Task The_system_hello_tells_a_TLS_server_from_a_closing_one_a_silent_one_and_rubbish()
    {
        using var cert = ShareCert.MakeSelfSigned();
        Assert.Equal("answered", await Hello(async c => { using var tls = new SslStream(c.GetStream(), false); await tls.AuthenticateAsServerAsync(cert); await Task.Delay(300); }));   // a certificate for another name is an answer
        Assert.Equal("reset", await Hello(c => { c.Client.LingerState = new LingerOption(true, 0); c.Close(); return Task.CompletedTask; }));   // RST instead of a server hello
        Assert.Equal("reset", await Hello(c => { c.Close(); return Task.CompletedTask; }));   // EOF instead of a server hello
        Assert.Equal("timeout", await Hello(async c => await Task.Delay(2500), TimeSpan.FromSeconds(1)));   // silence
        var rubbish = await Hello(async c => { var buf = new byte[4096]; await c.GetStream().ReadAsync(buf); await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n")); await Task.Delay(300); });
        Assert.True(rubbish is "unknown" or "answered", "plain HTTP spoken to in TLS: " + rubbish);   // the server said something, but not TLS: nothing is proven either way
    }

    static async Task<Check?> Flow(Func<NetworkStream, Task> respond)
    {
        var (l, port) = Listen(); var served = Task.Run(async () => { using var c = await l.AcceptTcpClientAsync(); var s = c.GetStream(); var buf = new byte[4096]; await s.ReadAsync(buf); await respond(s); });
        try { return await ReportProbes.MeasureFlowAsync(null, $"http://127.0.0.1:{port}/file", new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan }); } finally { l.Stop(); await Task.WhenAny(served, Task.Delay(1000)); }
    }
    static byte[] Head(int status, long length) => Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n");

    [Fact]
    public async Task The_flow_probe_reads_up_to_64_KiB_and_tells_a_stall_an_early_end_and_a_refusal_apart()
    {
        var full = await Flow(async s => { await s.WriteAsync(Head(206, 65536)); await s.WriteAsync(new byte[65536]); }); Assert.Equal("answered", full!.R); Assert.Equal(65536, full.B);
        var early = await Flow(async s => { await s.WriteAsync(Head(206, 65536)); await s.WriteAsync(new byte[20000]); }); Assert.Equal("reset", early!.R); Assert.Equal(20000, early.B);   // the end came before the 64 KiB
        var refusal = await Flow(async s => await s.WriteAsync(Head(403, 0))); Assert.Equal("unknown", refusal!.R); Assert.Equal(0, refusal.B);
        Assert.Null(await ReportProbes.MeasureFlowAsync(null));   // no local proxy: not run
        var stalled = await Flow(async s => { await s.WriteAsync(Head(206, 65536)); await s.WriteAsync(new byte[10000]); await Task.Delay(7000); }); Assert.Equal("timeout", stalled!.R); Assert.Equal(10000, stalled.B);   // silent for the stall time
    }

    // ---- the ladder, walked on loopback ----
    sealed class Rig
    {
        public Dictionary<string, (string Host, int Port)> Map = new(); public List<string> Log = new(); public string Hello = "answered"; public HashSet<string>? Doh = new(); public Exception? DohError; public HashSet<string> System = new(); public string FrontHost = "front.test";
        public BlockProbe Probe() => new(() => new[] { FrontHost }, new Random(5),
            connect: async (address, port, timeout) => { Log.Add($"connect {address}:{port}"); var (h, p) = Map.TryGetValue($"{address}:{port}", out var m) ? m : ("127.0.0.1", ClosedPort()); var s = new Socket(SocketType.Stream, ProtocolType.Tcp); try { using var cts = new CancellationTokenSource(timeout); await s.ConnectAsync(IPAddress.Parse(h), p, cts.Token); return s; } catch { s.Dispose(); throw; } },
            systemLookup: host => { Log.Add("system " + host); return Task.FromResult(host == FrontHost ? new HashSet<string> { "198.51.100.1" } : host.EndsWith(".ru") ? new HashSet<string> { "198.51.100.2" } : System); },
            dohLookup: host => { Log.Add("doh " + host); if (DohError is not null) throw DohError; return Task.FromResult(Doh!); }, hello: (s, n) => { Log.Add("hello " + n); s.Dispose(); return Task.FromResult(Hello); }, pause: _ => Task.CompletedTask);
    }

    [Fact]
    public async Task The_ladder_stops_where_the_answer_is_known_and_never_touches_the_server_when_even_the_front_is_silent()
    {
        var (front, frontPort) = Listen(); var (server, serverPort) = Listen();
        try
        {
            // the front is cut: the neutral site is asked, the server never
            var rig = new Rig(); var cut = await rig.Probe().RunAsync(new ProbeTarget("203.0.113.9", 8443, "srv.test", true, false));
            Assert.Equal(new[] { "control_front", "control_neutral" }, cut.Checks.Keys.ToArray()); Assert.Equal("refused", cut.Checks["control_front"].R); Assert.DoesNotContain(rig.Log, l => l.Contains("203.0.113.9"));
            // the front answers, the server's port is closed: tcp_target refused, nothing more (a refusal is an answer)
            rig = new Rig(); rig.Map["198.51.100.1:443"] = ("127.0.0.1", frontPort); var closed = await rig.Probe().RunAsync(new ProbeTarget("203.0.113.9", 8443, "srv.test", true, false));
            Assert.Equal(new[] { "control_front", "tcp_target" }, closed.Checks.Keys.ToArray()); Assert.Equal("refused", closed.Checks["tcp_target"].R); Assert.Equal("203.0.113.9", closed.ProbedAddress);
            // the port answers, the real name gets no TLS answer: the neutral name on the same address is tried
            rig = new Rig { Hello = "timeout" }; rig.Map["198.51.100.1:443"] = ("127.0.0.1", frontPort); rig.Map["203.0.113.9:8443"] = ("127.0.0.1", serverPort);
            var tls = await rig.Probe().RunAsync(new ProbeTarget("203.0.113.9", 8443, "srv.test", true, false)); Assert.Equal(new[] { "control_front", "tcp_target", "tls_real", "tls_neutral" }, tls.Checks.Keys.ToArray()); Assert.Equal("timeout", tls.Checks["tls_real"].R);
            Assert.Contains("hello srv.test", rig.Log); Assert.Contains(rig.Log, l => l.StartsWith("hello ") && ReportProbes.NeutralNames.Contains(l[6..]));
            // a UDP line gets no probe of the server: the core's own handshake already was one
            rig = new Rig(); rig.Map["198.51.100.1:443"] = ("127.0.0.1", frontPort); var udp = await rig.Probe().RunAsync(new ProbeTarget("203.0.113.9", 443, null, false, true)); Assert.Equal(new[] { "control_front" }, udp.Checks.Keys.ToArray()); Assert.Equal("203.0.113.9", udp.ProbedAddress);
            // silent on a port that is not 443: 443 is tried too; an address already known needs no DNS
            rig = new Rig(); rig.Map["198.51.100.1:443"] = ("127.0.0.1", frontPort); var known = await rig.Probe().RunAsync(new ProbeTarget("srv.test", 8443, null, false, false), knownAddress: "203.0.113.9"); Assert.Equal("203.0.113.9", known.ProbedAddress); Assert.DoesNotContain(rig.Log, l => l.StartsWith("doh "));
        }
        finally { front.Stop(); server.Stop(); }
    }

    [Fact]
    public async Task A_name_is_asked_of_the_encrypted_resolver_first_and_of_the_system_one_only_when_that_is_silent()
    {
        var (front, frontPort) = Listen();
        try
        {
            Rig Make() { var r = new Rig(); r.Map["198.51.100.1:443"] = ("127.0.0.1", frontPort); return r; }
            var rig = Make(); rig.Doh = new() { "203.0.113.5", "2001:db8::5" }; var ok = await rig.Probe().RunAsync(new ProbeTarget("srv.test", 8443, null, false, false)); Assert.Equal("answered", ok.Checks["dns_doh"].R); Assert.Equal("203.0.113.5", ok.ProbedAddress); Assert.DoesNotContain(rig.Log, l => l == "system srv.test");
            rig = Make(); rig.DohError = new Kvn.Cores.BootstrapNameNotFoundException("srv.test"); var gone = await rig.Probe().RunAsync(new ProbeTarget("srv.test", 8443, null, false, false)); Assert.Equal("nxdomain", gone.Checks["dns_doh"].R); Assert.False(gone.Checks.ContainsKey("dns_system")); Assert.Null(gone.ProbedAddress);   // the name does not exist: nothing is asked in plaintext
            rig = Make(); rig.Doh = new(); rig.System = new() { "203.0.113.6" }; var fallback = await rig.Probe().RunAsync(new ProbeTarget("srv.test", 8443, null, false, false)); Assert.Equal("unknown", fallback.Checks["dns_doh"].R); Assert.Equal("answered", fallback.Checks["dns_system"].R); Assert.Equal("203.0.113.6", fallback.ProbedAddress);
        }
        finally { front.Stop(); }
    }

    [Fact]
    public async Task The_no_data_results_and_the_relay_health_follow_the_rules_of_the_contract()
    {
        static SocketException Sock(SocketError e) => new((int)e);
        var s = TimeSpan.FromSeconds(1); var long_ = TimeSpan.FromSeconds(6);
        Assert.Equal("unknown", ReportProbes.NoDataResult("tunnel_a", new ReportProbes.LocalRelayException("x"), s));   // the core's own inbound refused: proves nothing
        Assert.Equal("unknown", ReportProbes.NoDataResult("tunnel_b", Sock(SocketError.HostNotFound), s)); Assert.Equal("timeout", ReportProbes.NoDataResult("tunnel_b", Sock(SocketError.HostNotFound), long_));
        Assert.Equal("reset", ReportProbes.NoDataResult("tunnel_a", Sock(SocketError.ConnectionRefused), s));   // through the tunnel a drop is never a refusal
        Assert.Equal("refused", ReportProbes.NoDataResult("direct_a", Sock(SocketError.ConnectionRefused), s)); Assert.Equal("reset", ReportProbes.NoDataResult("direct_a", new ReportProbes.AfterConnectException(Sock(SocketError.ConnectionReset)), s));
        Assert.Equal("unknown", ReportProbes.NoDataResult("tunnel_a", new System.Security.Authentication.AuthenticationException("x"), s)); Assert.Equal("timeout", ReportProbes.NoDataResult("direct_b", new TimeoutException(), s));
        var endpoints = ReportProbes.HttpsEndpoints; var relay = new Relay(1, "u", "p");
        async Task<string> Health(params Exception?[] outcomes) { int i = 0; return await ReportProbes.RelayHealthAsync(relay, endpoints, s, null, (r, t, n, p, to, ct) => { var o = outcomes[i++]; return o is null ? Task.CompletedTask : Task.FromException(o); }); }
        Assert.Equal("answered", await Health(new IOException("x"), null)); Assert.Equal("reset", await Health(new TimeoutException(), Sock(SocketError.ConnectionReset), new TimeoutException()));
        Assert.Equal("timeout", await Health(new TimeoutException(), new ReportProbes.LocalRelayException("x"), new TimeoutException())); Assert.Equal("unknown", await Health(new ReportProbes.LocalRelayException("x"), new IOException("no HTTP answer"), new ReportProbes.LocalRelayException("y")));
    }
}
