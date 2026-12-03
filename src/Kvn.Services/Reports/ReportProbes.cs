using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Kvn.Cores;
namespace Kvn.Services.Reports;

public sealed record ProbeTarget(string Host, int Port, string? ServerName, bool UsesTls, bool Udp, string Protocol = "", string? Transport = null, string? Security = null, string Carrier = "tcp");
/// `ProbedAddress`: the address that was probed (`server_ip` of the report when the start named none).
public sealed record PathFacts(Dictionary<string, Check> Checks, string? ProbedAddress = null) { public static PathFacts Empty => new(new Dictionary<string, Check>()); }
public sealed record Relay(int Port, string Username, string Password);

/// The network side of the path check after a failure (port of `client_reports/probe.py`, owner decisions 2026-11-19). The app only collects facts: every probe it ran, what came back and how long it took; vpnbot judges. The owner asked three times for
/// the check to stay quiet on the wire («always do it randomly so TSPU doesn't notice, and not make unnecessary requests to the servers»), so: no hand-made packet goes on the wire (TLS probes use the system's TLS stack, the same ClientHello as countless
/// ordinary programs; no QUIC probe); the ladder is minimal (each probe runs only while it can still change the answer, nothing runs when the core's own code already proves the server answered, a UDP line gets no probe of the server); the reporter
/// runs it rarely; neutral names are drawn from pools on each run, with random gaps between probes.
public static class ReportProbes
{
    /// Not a Russian address, or the profile's «Russia directly» rule would take it past the server; the same file as the speed test. At most `FreezeReadBytes` are read.
    public const string FreezeUrl = "https://fra.download.datapacket.com/100mb.bin"; public const int FreezeReadBytes = 64 * 1024;
    public static readonly TimeSpan FreezeStall = TimeSpan.FromSeconds(5), ConnectTimeout = TimeSpan.FromSeconds(4), AnswerTimeout = TimeSpan.FromSeconds(5), LookupSilent = TimeSpan.FromSeconds(5);
    /// Neutral Russian names: open in any filtering mode, white lists included.
    public static readonly string[] NeutralNames = { "ya.ru", "vk.com", "www.gosuslugi.ru", "ozon.ru", "www.wildberries.ru" };
    public static readonly (double Min, double Max) Gap = (0.15, 0.7);
    /// Public connectivity checks; the node policy rejects public IP-discovery and DoH services, so probing those would measure the policy, not the path.
    public static readonly (string Address, string Name, string Path)[] HttpsEndpoints = { ("www.google.com", "www.google.com", "/generate_204"), ("connectivitycheck.gstatic.com", "connectivitycheck.gstatic.com", "/generate_204"), ("cp.cloudflare.com", "cp.cloudflare.com", "/generate_204") };
    /// Core codes that prove the server's address answered: a path probe would only repeat what is known.
    public static readonly HashSet<string> AnsweredCoreCodes = new() { "TARGET_AUTH_REJECTED", "TARGET_CONNECTION_REFUSED", "TARGET_CONNECTION_CLOSED", "TARGET_OBFS_REJECTED", "TARGET_TLS_REJECTED", "TARGET_TLS_INTERNAL", "TARGET_TLS_UNKNOWN_AUTHORITY", "TARGET_PIN_MISMATCH", "TARGET_DESTINATION_UNREACHABLE" };

    /// No probe when the core already proved the address answered, or the failure is the device's own.
    public static bool NeedsPathCheck(string? coreCode) { var code = coreCode ?? ""; return !AnsweredCoreCodes.Contains(code) && !code.StartsWith("LOCAL_", StringComparison.Ordinal) && code != ReportChecks.NetworkLost; }

    public static string? LiteralAddress(string? value)
    {
        var text = (value ?? "").Trim().Trim('[', ']'); var a = Kvn.Services.Sharing.ShareProtocol.ParseStrict(text); return a is null || text.Contains('%') ? null : a.ToString().ToLowerInvariant();
    }

    /// The first of the set, IPv4 before IPv6, then by text.
    public static string? Pick(IEnumerable<string>? values) => values?.OrderBy(v => v.Contains(':')).ThenBy(v => v, StringComparer.Ordinal).FirstOrDefault();

    /// An error as a probe result: before the connection was up a RST is `refused`, after it `reset`.
    public static string ResultOf(Exception error, bool connected)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException or OperationCanceledException) return ReportChecks.Timeout;
            if (e is SocketException s)
            {
                if (s.SocketErrorCode == SocketError.TimedOut) return ReportChecks.Timeout;
                if (s.SocketErrorCode is SocketError.ConnectionRefused or SocketError.ConnectionReset or SocketError.ConnectionAborted) return connected ? ReportChecks.Reset : ReportChecks.Refused;
            }
        }
        return ReportChecks.Unknown;
    }

    // ---- one probe each, with real sockets ----
    public static async Task<string> TcpAsync(string address, int port, TimeSpan? timeout = null, Func<string, int, TimeSpan, Task<Socket>>? connect = null)
    {
        try
        {
            if (connect is not null) { using var s = await connect(address, port, timeout ?? ConnectTimeout); return ReportChecks.Answered; }
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp); using var cts = new CancellationTokenSource(timeout ?? ConnectTimeout); await socket.ConnectAsync(IPAddress.Parse(address), port, cts.Token); return ReportChecks.Answered;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or FormatException) { return ResultOf(e, connected: false); }
    }

    /// A handshake by the system's TLS stack (no hand-made bytes: owner 2026-11-19). Any word from the server - a certificate (trusted or not, for this name or not) or an alert - is an answer; silence is `timeout`; a RST or EOF instead of an
    /// answer is `reset`. The socket is closed.
    public static async Task<string> SystemHelloAsync(Socket socket, string name, TimeSpan? timeout = null)
    {
        try
        {
            using var s = socket; using var cts = new CancellationTokenSource(timeout ?? AnswerTimeout); using var tls = new SslStream(new NetworkStream(s, ownsSocket: false), false);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name, RemoteCertificateValidationCallback = (_, _, _, _) => true }, cts.Token); return ReportChecks.Answered;
        }
        catch (System.Security.Authentication.AuthenticationException e) { return e.Message.Contains("alert", StringComparison.OrdinalIgnoreCase) || (e.InnerException?.Message.Contains("alert", StringComparison.OrdinalIgnoreCase) ?? false) ? ReportChecks.Answered : ReportChecks.Unknown; }   // the server spoke TLS and refused this hello
        catch (IOException e) when (e.InnerException is not SocketException || (e.InnerException as SocketException)?.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted) { return ReportChecks.Reset; }   // EOF or RST instead of an answer
        catch (Exception e) when (e is SocketException or OperationCanceledException or IOException) { return ResultOf(e, connected: true); }
    }

    /// `flow`: up to 64 KiB through the session; `b` is the body bytes before a stall. Null: no local proxy (not run).
    public static async Task<Check?> MeasureFlowAsync(int? proxyPort, string? url = null, HttpClient? client = null, Func<long>? clock = null)
    {
        if (client is null) { if (proxyPort is not > 0) return null; client = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}"), UseProxy = true, ConnectTimeout = FreezeStall }) { Timeout = Timeout.InfiniteTimeSpan }; }
        clock ??= () => Environment.TickCount64; var started = clock(); long total = 0;
        Check Done(string result) => new(result, ReportChecks.ClampMs(clock() - started), total);
        using var request = new HttpRequestMessage(HttpMethod.Get, url ?? FreezeUrl); request.Headers.TryAddWithoutValidation("Connection", "close"); request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity"); request.Headers.TryAddWithoutValidation("Range", $"bytes=0-{FreezeReadBytes - 1}");
        try
        {
            using var head = new CancellationTokenSource(FreezeStall); using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, head.Token);
            if ((int)response.StatusCode is not (200 or 206)) return Done(ReportChecks.Unknown);
            await using var stream = await response.Content.ReadAsStreamAsync(head.Token); var buffer = new byte[8192];
            while (total < FreezeReadBytes)
            {
                using var stall = new CancellationTokenSource(FreezeStall); int n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(8192, FreezeReadBytes - total)), stall.Token); if (n == 0) break; total += n;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or SocketException)
        {
            var told = ResultOf(e, connected: true);   // a stall, or a RST read off the socket; an end before the whole body (the connection closed with bytes still owed) is a reset too: EOF after the connection was up
            return Done(told == ReportChecks.Unknown && total > 0 && Chain(e).Any(x => x is IOException) ? ReportChecks.Reset : told);
        }
        return Done(total >= FreezeReadBytes ? ReportChecks.Answered : ReportChecks.Reset);
    }

    static IEnumerable<Exception> Chain(Exception e) { for (var x = e; x is not null; x = x.InnerException) yield return x; }

    // ---- through the relay: the no-data probes ----

    /// The core's own local SOCKS inbound refused the connection: the app's side, proves nothing about the path.
    public sealed class LocalRelayException(string message) : IOException(message);
    /// A request that failed after the connection was up: a RST now is a reset, not a refusal.
    public sealed class AfterConnectException(Exception inner) : IOException(inner.Message, inner);

    /// One no-data probe's error as a result (vpnbot 2026-11-19: tunnel_a «refused» after 2 s, tunnel_b «unknown»). Through the tunnel the core's local inbound accepts the connection before the core dials anything, so a drop there is the core's flow
    /// dropped (`reset`), never a refusal. Directly a RST is `refused` only to the SYN. A name lookup with no answer in `LookupSilent` is `timeout`; a quick failure proves nothing.
    public static string NoDataResult(string probe, Exception error, TimeSpan elapsed)
    {
        if (error is LocalRelayException) return ReportChecks.Unknown;
        for (var e = error; e is not null; e = e.InnerException) if (e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }) return elapsed >= LookupSilent ? ReportChecks.Timeout : ReportChecks.Unknown;
        if (error is System.Security.Authentication.AuthenticationException) return ReportChecks.Unknown;
        if (error is IOException { InnerException: null } && error.Message.Contains("unexpected EOF", StringComparison.OrdinalIgnoreCase)) return ReportChecks.Reset;
        bool connected = probe.StartsWith("tunnel_", StringComparison.Ordinal) || probe == ReportChecks.Health || error is AfterConnectException;
        return ResultOf(error, connected);
    }

    static async Task<Socket> OpenSocksAsync(Relay relay, string target, TimeSpan timeout, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp); using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        try { await socket.ConnectAsync(IPAddress.Loopback, relay.Port, cts.Token); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { socket.Dispose(); throw new LocalRelayException(e.Message); }   // only the local connect to 127.0.0.1 can be refused here
        catch { socket.Dispose(); throw; }
        try
        {
            var stream = new NetworkStream(socket, ownsSocket: false); byte method = (byte)(relay.Username.Length > 0 || relay.Password.Length > 0 ? 2 : 0);
            await stream.WriteAsync(new byte[] { 5, 1, method }, cts.Token); var answer = await ReadExact(stream, 2, cts.Token); if (answer[0] != 5 || answer[1] != method) throw new IOException("SOCKS authentication method rejected");
            if (method == 2)
            {
                var user = Encoding.UTF8.GetBytes(relay.Username); var secret = Encoding.UTF8.GetBytes(relay.Password); if (user.Length is 0 or > 255 || secret.Length is 0 or > 255) throw new ArgumentException("Invalid SOCKS credential length");
                await stream.WriteAsync(new byte[] { 1, (byte)user.Length }.Concat(user).Append((byte)secret.Length).Concat(secret).ToArray(), cts.Token); var auth = await ReadExact(stream, 2, cts.Token); if (auth[0] != 1 || auth[1] != 0) throw new IOException("SOCKS authentication rejected");
            }
            byte[] address; if (IPAddress.TryParse(target, out var ip)) address = new[] { (byte)(ip.AddressFamily == AddressFamily.InterNetwork ? 1 : 4) }.Concat(ip.GetAddressBytes()).ToArray(); else { var host = new IdnMapping().GetAscii(target); var bytes = Encoding.ASCII.GetBytes(host); if (bytes.Length is 0 or > 255) throw new ArgumentException("Invalid SOCKS destination"); address = new byte[] { 3, (byte)bytes.Length }.Concat(bytes).ToArray(); }
            await stream.WriteAsync(new byte[] { 5, 1, 0 }.Concat(address).Concat(new byte[] { 0x01, 0xBB }).ToArray(), cts.Token); var header = await ReadExact(stream, 4, cts.Token);
            if (header[0] != 5 || header[1] != 0 || header[2] != 0) throw new IOException($"SOCKS CONNECT rejected (reply={header[1]})");
            int length = header[3] switch { 1 => 4, 4 => 16, 3 => (await ReadExact(stream, 1, cts.Token))[0], _ => throw new IOException("Invalid SOCKS response address") }; await ReadExact(stream, length + 2, cts.Token); return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    static async Task<byte[]> ReadExact(Stream stream, int size, CancellationToken ct)
    {
        var data = new byte[size]; int have = 0; while (have < size) { int n = await stream.ReadAsync(data.AsMemory(have, size - have), ct); if (n == 0) throw new IOException("SOCKS connection closed"); have += n; } return data;
    }

    /// TLS to `name` over an open socket and one HEAD: any «HTTP/» at the start of the answer is an answer.
    static async Task HttpsAnswersAsync(Socket socket, string name, string path, CancellationToken ct)
    {
        using var tls = new SslStream(new NetworkStream(socket, ownsSocket: false), false); await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name }, ct);
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HEAD {path} HTTP/1.1\r\nHost: {name}\r\nConnection: close\r\n\r\n"), ct); var head = await ReadExact(tls, 5, ct);
        if (!Encoding.ASCII.GetString(head).StartsWith("HTTP/", StringComparison.Ordinal)) throw new IOException("no HTTP answer");
    }

    public static async Task HttpsThroughRelayAsync(Relay relay, string target, string name, string path, TimeSpan timeout, CancellationToken ct = default)
    {
        using var socket = await OpenSocksAsync(relay, target, timeout, ct); using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout); await HttpsAnswersAsync(socket, name, path, cts.Token);
    }

    internal static async Task HttpsDirectAsync(string target, string name, string path, TimeSpan timeout, CancellationToken ct)
    {
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp); using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        var addresses = IPAddress.TryParse(target, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(target, cts.Token); await socket.ConnectAsync(addresses[0], 443, cts.Token);
        try { await HttpsAnswersAsync(socket, name, path, cts.Token); } catch (IOException e) { throw new AfterConnectException(e); }   // a RST now is a reset, not a refusal
    }

    /// The app's own HTTPS check through the core's relay inbound (vpnbot «health» probe, 2026-11-20): `answered` when any endpoint answered, else the most telling failure. A reset on any endpoint proves the core dropped the flow; otherwise a silent
    /// endpoint is `timeout`; a local refusal or a non-HTTP answer proves nothing.
    public static async Task<string> RelayHealthAsync(Relay relay, IEnumerable<(string Address, string Name, string Path)> endpoints, TimeSpan timeout, Func<long>? clock = null, Func<Relay, string, string, string, TimeSpan, CancellationToken, Task>? through = null)
    {
        clock ??= () => Environment.TickCount64; through ??= (r, t, n, p, to, ct) => HttpsThroughRelayAsync(r, t, n, p, to, ct); var results = new List<string>();
        foreach (var (address, name, path) in endpoints)
        {
            var started = clock();
            try { await through(relay, address, name, path, timeout, CancellationToken.None); return ReportChecks.Answered; }
            catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException or TimeoutException) { results.Add(NoDataResult(ReportChecks.Health, e, TimeSpan.FromMilliseconds(clock() - started))); }
            catch (ArgumentException) { results.Add(ReportChecks.Unknown); }
        }
        foreach (var telling in new[] { ReportChecks.Reset, ReportChecks.Timeout }) if (results.Contains(telling)) return telling; return ReportChecks.Unknown;
    }
}

/// The ladder (docs/CLIENT_REPORTS.md «Path check»): `control_front` (TCP to our pool front); silent -> `control_neutral` (TCP+TLS to a neutral Russian site), stop; the address the start used, else `dns_doh` (encrypted, our resolver), else `dns_system`
/// (plaintext: only when DoH did not answer); TCP lines: `tcp_target`; silent and port != 443 -> `tcp_443`; answered and TLS -> `tls_real`; no answer -> `tls_neutral`; UDP lines: nothing more (the core's own handshake already was the probe).
public sealed class BlockProbe(Func<IReadOnlyList<string>> frontHosts, Random? rng = null, Func<string, int, TimeSpan, Task<Socket>>? connect = null, Func<string, Task<HashSet<string>>>? systemLookup = null, Func<string, Task<HashSet<string>>>? dohLookup = null,
    Func<Socket, string, Task<string>>? hello = null, Func<long>? clock = null, Func<TimeSpan, Task>? pause = null)
{
    readonly Random _rng = rng ?? Random.Shared; readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    readonly Func<string, int, TimeSpan, Task<Socket>> _connect = connect ?? (async (address, port, timeout) => { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); try { using var cts = new CancellationTokenSource(timeout); await s.ConnectAsync(IPAddress.Parse(address), port, cts.Token); return s; } catch { s.Dispose(); throw; } });
    readonly Func<string, Task<HashSet<string>>> _system = systemLookup ?? (async host => (await Dns.GetHostAddressesAsync(host)).Select(a => a.ToString().ToLowerInvariant()).ToHashSet());
    readonly Func<string, Task<HashSet<string>>> _doh = dohLookup ?? (host => new BootstrapDns().ResolveDohAsync(host));
    readonly Func<Socket, string, Task<string>> _hello = hello ?? ((s, n) => ReportProbes.SystemHelloAsync(s, n)); readonly Func<TimeSpan, Task> _pause = pause ?? (t => Task.Delay(t));

    Task Gap() => _pause(TimeSpan.FromSeconds(ReportProbes.Gap.Min + _rng.NextDouble() * (ReportProbes.Gap.Max - ReportProbes.Gap.Min)));
    async Task<Check> Timed(Func<Task<string>> probe) { var started = _clock(); string result; try { result = await probe(); } catch (Exception) { result = ReportChecks.Unknown; } return new Check(result, ReportChecks.ClampMs(_clock() - started)); }

    public async Task<PathFacts> RunAsync(ProbeTarget target, string? knownAddress = null)
    {
        var found = new Dictionary<string, Check>(); var front = await FrontAddress();
        found["control_front"] = await Timed(async () => front is not null ? await ReportProbes.TcpAsync(front, 443, null, _connect) : ReportChecks.Unknown);
        if (found["control_front"].R != ReportChecks.Answered) { await Gap(); var neutral = ReportProbes.NeutralNames[_rng.Next(ReportProbes.NeutralNames.Length)]; found["control_neutral"] = await Timed(() => TlsByName(neutral)); return new PathFacts(found); }
        var address = ReportProbes.LiteralAddress(target.Host) ?? (knownAddress is not null ? ReportProbes.LiteralAddress(knownAddress) : null); address ??= await Resolve(target.Host, found);
        if (address is null) return new PathFacts(found); if (target.Udp) return new PathFacts(found, address);
        await Gap(); found["tcp_target"] = await Timed(() => ReportProbes.TcpAsync(address, target.Port, null, _connect));
        if (found["tcp_target"].R != ReportChecks.Answered)
        {
            if (found["tcp_target"].R is ReportChecks.Timeout or ReportChecks.Unknown && target.Port != 443) { await Gap(); found["tcp_443"] = await Timed(() => ReportProbes.TcpAsync(address, 443, null, _connect)); }
            return new PathFacts(found, address);
        }
        var name = target.ServerName ?? target.Host; if (!target.UsesTls || name.Length == 0 || ReportProbes.LiteralAddress(name) is not null) return new PathFacts(found, address);
        await Gap(); found["tls_real"] = await Timed(() => Tls(address, target.Port, name));
        if (found["tls_real"].R != ReportChecks.Answered) { await Gap(); var neutral = ReportProbes.NeutralNames[_rng.Next(ReportProbes.NeutralNames.Length)]; found["tls_neutral"] = await Timed(() => Tls(address, target.Port, neutral)); }
        return new PathFacts(found, address);
    }

    /// DoH first (encrypted); the system resolver, which sends the server's name in plaintext, only when DoH did not answer.
    async Task<string?> Resolve(string host, Dictionary<string, Check> found)
    {
        await Gap(); var doh = new HashSet<string>(); var started = _clock(); string result;
        try { doh = await _doh(host); result = doh.Count > 0 ? ReportChecks.Answered : ReportChecks.Unknown; } catch (BootstrapNameNotFoundException) { result = ReportChecks.NxDomain; } catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { result = ReportChecks.Unknown; }
        found["dns_doh"] = new Check(result, ReportChecks.ClampMs(_clock() - started)); if (doh.Count > 0) return ReportProbes.Pick(doh); if (result == ReportChecks.NxDomain) return null;
        await Gap(); var system = new HashSet<string>(); started = _clock();
        try { system = await _system(host); result = system.Count > 0 ? ReportChecks.Answered : ReportChecks.NxDomain; }
        catch (SocketException e) { result = e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData ? ReportChecks.NxDomain : ReportChecks.Timeout; }
        catch (Exception e) when (e is IOException or OperationCanceledException) { result = ReportChecks.Unknown; }
        found["dns_system"] = new Check(result, ReportChecks.ClampMs(_clock() - started)); return ReportProbes.Pick(system);
    }

    async Task<string?> FrontAddress()
    {
        var hosts = frontHosts().ToList(); for (int i = hosts.Count - 1; i > 0; i--) { int j = _rng.Next(i + 1); (hosts[i], hosts[j]) = (hosts[j], hosts[i]); }
        foreach (var host in hosts.Take(3)) { try { var address = ReportProbes.Pick((await _system(host)).Where(a => !a.Contains(':'))); if (address is not null) return address; } catch (Exception e) when (e is SocketException or IOException) { } }
        return null;
    }

    /// ClientHello with `name`; the connection itself failing is `unknown` (TCP is its own probe).
    async Task<string> Tls(string address, int port, string name) { Socket s; try { s = await _connect(address, port, ReportProbes.ConnectTimeout); } catch (Exception e) when (e is SocketException or OperationCanceledException) { return ReportChecks.Unknown; } return await _hello(s, name); }

    /// TCP and TLS to a neutral site by name (`control_neutral`): connect errors count too.
    async Task<string> TlsByName(string name)
    {
        string? address; try { address = ReportProbes.Pick((await _system(name)).Where(a => !a.Contains(':'))); } catch (Exception e) when (e is SocketException or IOException) { return ReportChecks.Unknown; }
        if (address is null) return ReportChecks.Unknown; Socket s; try { s = await _connect(address, 443, ReportProbes.ConnectTimeout); } catch (Exception e) when (e is SocketException or OperationCanceledException) { return ReportProbes.ResultOf(e, connected: false); }
        return await _hello(s, name);
    }
}

/// Tunnel up, no data (owner 2026-11-19): the same connectivity-check service by a literal address (`tunnel_a`: no DNS in the tunnel) and by its name (`tunnel_b`: DNS through the tunnel), and the same two directly (`direct_a`/`direct_b`) when requests are
/// really direct. The address comes from our DoH outside the tunnel; the names are the relay check's own.
public sealed class NoDataProbe(Random? rng = null, Func<string, Task<HashSet<string>>>? dohLookup = null, Func<Relay, string, string, string, TimeSpan, Task>? throughRelay = null, Func<string, string, string, TimeSpan, Task>? direct = null,
    Func<long>? clock = null, Func<TimeSpan, Task>? pause = null, TimeSpan? timeout = null, Func<Task<string>>? tunnelDns = null, Func<bool>? tunnelDnsReady = null)
{
    /// `tunnel_c` (reports v4): the same kind of check on ANOTHER provider's network, so "the exit has no internet" is told from "one site is blocked" (agreed with vpnbot 2026-12-03: Google picked -> Cloudflare, Cloudflare picked -> Google).
    public static (string Name, string Path) OtherProvider(string picked) => picked.EndsWith("cloudflare.com", StringComparison.Ordinal) ? ("www.gstatic.com", "/generate_204") : ("cp.cloudflare.com", "/generate_204");
    /// `tunnel_dns`: one query through the core's own resolver (null: the session has no control API, the probe is not run).
    readonly Func<Task<string>>? _tunnelDns = tunnelDns; readonly Func<bool> _tunnelDnsReady = tunnelDnsReady ?? (() => true);
    readonly Random _rng = rng ?? Random.Shared; readonly Func<long> _clock = clock ?? (() => Environment.TickCount64); readonly Func<TimeSpan, Task> _pause = pause ?? (t => Task.Delay(t));
    readonly Func<string, Task<HashSet<string>>> _doh = dohLookup ?? (host => new BootstrapDns().ResolveDohAsync(host)); readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(8);
    readonly Func<Relay, string, string, string, TimeSpan, Task> _relay = throughRelay ?? ((r, t, n, p, to) => ReportProbes.HttpsThroughRelayAsync(r, t, n, p, to));
    readonly Func<string, string, string, TimeSpan, Task> _direct = direct ?? ((t, n, p, to) => ReportProbes.HttpsDirectAsync(t, n, p, to, CancellationToken.None));

    void Shuffle<T>(List<T> list) { for (int i = list.Count - 1; i > 0; i--) { int j = _rng.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } }

    public async Task<Dictionary<string, Check>> RunAsync(Relay relay, bool directAllowed)
    {
        var (name, _, path) = ReportProbes.HttpsEndpoints[_rng.Next(ReportProbes.HttpsEndpoints.Length)]; string? address;
        try { address = ReportProbes.Pick((await _doh(name)).Where(a => !a.Contains(':'))); } catch (Exception e) when (e is IOException or SocketException or BootstrapDnsException) { address = null; }
        Func<Task<string>> Fetch(Func<Task> work) => async () => { await work(); return ReportChecks.Answered; };
        var plan = new List<(string Probe, Func<Task<string>> Work)> { ("tunnel_b", Fetch(() => _relay(relay, name, name, path, _timeout))) }; if (address is not null) plan.Add(("tunnel_a", Fetch(() => _relay(relay, address, name, path, _timeout))));
        if (ReportChecks.V4Live)
        {
            var (other, otherPath) = OtherProvider(name); plan.Add((ReportChecks.TunnelC, Fetch(() => _relay(relay, other, other, otherPath, _timeout))));
            if (_tunnelDns is not null && _tunnelDnsReady()) plan.Add((ReportChecks.TunnelDns, _tunnelDns));
        }
        Shuffle(plan);
        if (directAllowed) { var direct = new List<(string, Func<Task<string>>)> { ("direct_b", Fetch(() => _direct(name, name, path, _timeout))) }; if (address is not null) direct.Add(("direct_a", Fetch(() => _direct(address, name, path, _timeout)))); Shuffle(direct); plan.AddRange(direct); }
        var found = new Dictionary<string, Check>();
        for (int i = 0; i < plan.Count; i++)
        {
            if (i > 0) await _pause(TimeSpan.FromSeconds(ReportProbes.Gap.Min + _rng.NextDouble() * (ReportProbes.Gap.Max - ReportProbes.Gap.Min)));
            var started = _clock(); string result;
            try { result = await plan[i].Work(); } catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException or TimeoutException) { result = ReportProbes.NoDataResult(plan[i].Probe, e, TimeSpan.FromMilliseconds(_clock() - started)); } catch (Exception) { result = ReportChecks.Unknown; }
            found[plan[i].Probe] = new Check(result, ReportChecks.ClampMs(_clock() - started));
        }
        return found;
    }
}
