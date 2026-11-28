using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
namespace Kvn.Services.Sharing;

public sealed record Gateway(string Host, int Port, string ControlPath, string ServiceType);
public sealed record Mapping(string ExternalIp, int ExternalPort, string InternalIp, int InternalPort);

/// Opening a port on the home router so that the computer is reachable from the internet (ports of `share_portmap.py` for UPnP and `share_natpmp.py` for NAT-PMP and PCP). Files are shared over the internet only if the computer
/// can be reached from outside. Most home routers open a port at the program's request (UPnP IGD): SSDP finds the router, its description is read, `AddPortMapping` is asked for. Many have UPnP off but NAT-PMP (RFC 6886) or
/// its successor PCP (RFC 6887) on: one short UDP packet to the router's port 5351, PCP first, NAT-PMP when the router did not understand.
/// Precautions against a trick from the local network: the address of the description and the control must be from the local network and equal to whoever answered SSDP; the description is read up to `MaxDescription` bytes and
/// documents with a type declaration (`<!DOCTYPE`) are dropped, so that the XML does not swell; the port is opened to this computer's address, for a lease only, renewed while sharing runs and removed at stop; an external
/// address that is not global (the provider's NAT) means no internet sharing, which is not an error.
public static class SharePortMap
{
    public static readonly (string Host, int Port) SsdpAddress = ("239.255.255.250", 1900);
    public const int LeaseSeconds = 3600, MaxDescription = 64 * 1024, MaxDescriptions = 8, PmpPort = 5351, MaxGateways = 3;
    public static readonly string[] SearchTargets = { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2", "upnp:rootdevice" };   // some routers answer only «upnp:rootdevice»
    public static readonly string[] ServiceTypes = { "urn:schemas-upnp-org:service:WANIPConnection:1", "urn:schemas-upnp-org:service:WANIPConnection:2", "urn:schemas-upnp-org:service:WANPPPConnection:1" };
    public static readonly double[] RetryDelays = { 0.25, 0.5, 1.0 };   // by the RFC: the first try, then a growing pause
    static readonly Regex Location = new(@"^location:\s*(\S+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled), RouteRow = new(@"^\s*0\.0\.0\.0\s+0\.0\.0\.0\s+(\d+\.\d+\.\d+\.\d+)\s+\S+\s+(\d+)\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

    public static readonly Dictionary<int, string> PcpResultText = new() { [1] = "роутер не поддерживает эту версию PCP", [2] = "роутер не разрешает открывать порты (NOT_AUTHORIZED)", [3] = "запрос не понят роутером", [4] = "роутер не поддерживает этот вид запроса", [8] = "у роутера не хватает места под ещё один проброс", [11] = "роутер не разрешает нужный порт", [12] = "роутер не разрешает нужный адрес" };
    public static readonly Dictionary<int, string> PmpResultText = new() { [1] = "роутер не поддерживает эту версию NAT-PMP", [2] = "роутер не разрешает открывать порты", [3] = "у роутера нет сети снаружи", [4] = "у роутера не хватает места под ещё один проброс" };

    /// (address, port, packet) -> the answer or null.
    public delegate byte[]? Send(string host, int port, byte[] packet);

    public static bool IsGlobalAddress(string text) { var a = ShareProtocol.ParseStrict(text); return a is not null && ShareProtocol.IsGlobal(a.IsIPv4MappedToIPv6 ? a : a); }

    /// What kind of address the router's external one is, without the address itself (a person's address is never written to the journal).
    public static string AddressKind(string? text)
    {
        var a = ShareProtocol.ParseStrict(text ?? ""); if (a is null) return "неизвестен";
        if (ShareProtocol.IsGlobal(a)) return "белый";
        if (a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is { } b && b[0] == 100 && (b[1] & 0xC0) == 64) return "общий адрес провайдера (CGNAT)";
        if (ShareProtocol.IsLinkLocal(a) || IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) return "служебный";
        if (ShareProtocol.IsPrivate(a)) return "частный (за другим роутером или NAT провайдера)";
        return "служебный";
    }

    // ================= UPnP =================

    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(4) }) { Timeout = TimeSpan.FromSeconds(4) };

    /// The router that answered SSDP, with its control address; null otherwise. The question goes from every own address in a local network, not from one: with a VPN or a virtual adapter the common route could lead out of the router's network.
    public static async Task<Gateway?> FindGatewayAsync(double timeout = 3.0, (string, int)? target = null, IEnumerable<string>? sources = null, bool allowLoopback = false, CancellationToken ct = default)
    {
        var origins = (sources ?? ShareDiscover.LocalLanAddresses().Append("")).Distinct().ToList(); var dest = target ?? SsdpAddress; var sockets = new List<Socket>();
        try
        {
            foreach (var origin in origins)
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); sockets.Add(s);
                try
                {
                    s.Bind(new IPEndPoint(origin.Length == 0 ? IPAddress.Any : IPAddress.Parse(origin), 0)); if (origin.Length > 0) s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Parse(origin).GetAddressBytes());
                    foreach (var search in SearchTargets) s.SendTo(Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {search}\r\n\r\n"), new IPEndPoint(IPAddress.Parse(dest.Item1), dest.Item2));
                }
                catch (SocketException) { s.Dispose(); sockets.Remove(s); }   // this address is not there now or does not fit: the others work
            }
            var deadline = Environment.TickCount64 + (long)(timeout * 1000); var tried = new HashSet<string>(); var buffer = new byte[2048];
            while (Environment.TickCount64 < deadline && tried.Count < MaxDescriptions && sockets.Count > 0)
            {
                ct.ThrowIfCancellationRequested(); var ready = sockets.ToList(); try { Socket.Select(ready, null, null, (int)Math.Max(1, Math.Min(100_000, (deadline - Environment.TickCount64) * 1000))); } catch (SocketException) { return null; }
                foreach (var s in ready)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n; try { n = s.ReceiveFrom(buffer, ref from); } catch (SocketException) { continue; }
                    var sender = ((IPEndPoint)from).Address.ToString(); if (!ShareProtocol.IsLanAddress(sender, allowLoopback)) continue;
                    var match = Location.Match(Encoding.ASCII.GetString(buffer, 0, n)); if (!match.Success) continue;
                    var location = match.Groups[1].Value; if (!tried.Add(location)) continue;
                    var gateway = await ReadDescriptionAsync(location, sender, allowLoopback); if (gateway is not null) return gateway;
                }
            }
            return null;
        }
        finally { foreach (var s in sockets) s.Dispose(); }
    }

    static async Task<(int, byte[])> HttpAsync(string host, int port, HttpMethod method, string path, byte[]? body = null, string? soapAction = null, double timeout = 4.0)
    {
        using var request = new HttpRequestMessage(method, $"http://{host}:{port}{path}"); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        if (body is not null) { request.Content = new ByteArrayContent(body); request.Content.Headers.TryAddWithoutValidation("Content-Type", "text/xml; charset=\"utf-8\""); }
        if (soapAction is not null) request.Headers.TryAddWithoutValidation("SOAPAction", soapAction);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token); var all = new MemoryStream(); var buffer = new byte[8192]; int n;
        while (all.Length <= MaxDescription && (n = await stream.ReadAsync(buffer, cts.Token)) > 0) all.Write(buffer, 0, n);
        return ((int)response.StatusCode, all.ToArray());
    }

    /// The description must lie on the router itself and say where its control is.
    public static async Task<Gateway?> ReadDescriptionAsync(string location, string sender, bool allowLoopback)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || uri.Scheme != "http" || !string.Equals(uri.Host, sender, StringComparison.OrdinalIgnoreCase) || !ShareProtocol.IsLanAddress(uri.Host, allowLoopback)) return null;
        int status; byte[] body;
        try { (status, body) = await HttpAsync(uri.Host, uri.Port, HttpMethod.Get, uri.PathAndQuery.Length > 0 ? uri.PathAndQuery : "/", timeout: 2.0); } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { return null; }
        var upper = Encoding.UTF8.GetString(body).ToUpperInvariant();
        if (status != 200 || body.Length > MaxDescription || upper.Contains("<!DOCTYPE") || upper.Contains("<!ENTITY")) return null;
        XDocument doc; try { doc = XDocument.Load(XmlReader.Create(new MemoryStream(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })); } catch (XmlException) { return null; }
        foreach (var service in doc.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            string Field(string name) => service.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value.Trim() ?? "";
            if (ServiceTypes.Contains(Field("serviceType")) && Field("controlURL").Length > 0)
            {
                if (!Uri.TryCreate(new Uri(location), Field("controlURL"), out var control) || !string.Equals(control.Host, sender, StringComparison.OrdinalIgnoreCase)) continue;   // control by a foreign address is not taken
                return new Gateway(sender, control.Port, control.AbsolutePath.Length > 0 ? control.AbsolutePath : "/", Field("serviceType"));
            }
        }
        return null;
    }

    static async Task<(int Status, string Reply)> SoapAsync(Gateway g, string action, IEnumerable<(string, string)> arguments)
    {
        var inner = string.Concat(arguments.Select(a => $"<{a.Item1}>{a.Item2}</{a.Item1}>"));
        var body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{g.ServiceType}\">{inner}</u:{action}></s:Body></s:Envelope>";
        var (status, reply) = await HttpAsync(g.Host, g.Port, HttpMethod.Post, g.ControlPath, Encoding.UTF8.GetBytes(body), $"\"{g.ServiceType}#{action}\"");
        return (status, Encoding.UTF8.GetString(reply));
    }

    public static async Task<string?> ExternalIpAsync(Gateway g)
    {
        (int, string) answer; try { answer = await SoapAsync(g, "GetExternalIPAddress", Array.Empty<(string, string)>()); } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { return null; }
        var match = Regex.Match(answer.Item2, @"<NewExternalIPAddress>\s*([0-9a-fA-F:.]+)\s*</NewExternalIPAddress>"); return answer.Item1 == 200 && match.Success ? match.Groups[1].Value : null;
    }

    /// This computer's address in the router's network (a UDP connect sends nothing).
    public static string? LocalAddressTowards(Gateway g)
    {
        try { using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); probe.Connect(IPAddress.Parse(g.Host), g.Port); return ((IPEndPoint)probe.LocalEndPoint!).Address.ToString(); } catch (Exception e) when (e is SocketException or FormatException) { return null; }
    }

    /// Asks the router to forward the port; the second element is why it did not work (empty when it did).
    public static async Task<(Mapping?, string)> TryAddMappingAsync(Gateway g, string internalIp, int port, int? externalPort = null, int lease = LeaseSeconds, string description = "update sharing")
    {
        var outside = externalPort ?? port; var address = await ExternalIpAsync(g); if (address is null) return (null, "роутер не назвал внешний адрес");
        if (!IsGlobalAddress(address)) return (null, $"внешний адрес роутера не белый: {AddressKind(address)}");   // the provider's NAT or a second router: unreachable from outside anyway
        int status;
        try { (status, _) = await SoapAsync(g, "AddPortMapping", new[] { ("NewRemoteHost", ""), ("NewExternalPort", outside.ToString()), ("NewProtocol", "TCP"), ("NewInternalPort", port.ToString()), ("NewInternalClient", internalIp), ("NewEnabled", "1"), ("NewPortMappingDescription", description), ("NewLeaseDuration", lease.ToString()) }); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { return (null, "роутер не ответил на просьбу открыть порт"); }
        return status != 200 ? (null, $"роутер отказался открыть порт (ответ {status})") : (new Mapping(address, outside, internalIp, port), "");
    }

    public static async Task<bool> DeleteMappingAsync(Gateway g, Mapping m)
    {
        try { var (status, _) = await SoapAsync(g, "DeletePortMapping", new[] { ("NewRemoteHost", ""), ("NewExternalPort", m.ExternalPort.ToString()), ("NewProtocol", "TCP") }); return status == 200; }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { return false; }
    }

    // ================= NAT-PMP and PCP =================

    /// Gateways from the local network: the default route, then a guess «.1» in the subnet of each adapter.
    public static List<string> DefaultGateways(Func<string>? runRoute = null, Func<IEnumerable<string>>? lanAddresses = null, bool allowLoopback = false)
    {
        var ranked = new List<(int Metric, string Host)>();
        try { foreach (Match m in RouteRow.Matches((runRoute ?? RunRoutePrint)())) ranked.Add((int.Parse(m.Groups[2].Value), m.Groups[1].Value)); } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or FormatException or TimeoutException) { ranked.Clear(); }
        var found = ranked.OrderBy(r => r.Metric).ThenBy(r => r.Host, StringComparer.Ordinal).Select(r => r.Host).ToList();
        try { foreach (var own in (lanAddresses ?? (() => ShareDiscover.LocalLanAddresses()))()) { var parts = own.Split('.'); if (parts.Length == 4) found.Add(string.Join('.', parts[0], parts[1], parts[2], "1")); } } catch (Exception e) when (e is SocketException or ArgumentException) { }
        return found.Distinct().Where(h => ShareProtocol.IsLanAddress(h, allowLoopback)).Take(MaxGateways).ToList();
    }

    static string RunRoutePrint()
    {
        var root = Environment.GetEnvironmentVariable("SystemRoot") ?? Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows";
        var psi = new ProcessStartInfo(Path.Combine(root, "System32", "route.exe")) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }; foreach (var a in new[] { "print", "-4", "0.0.0.0" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("route не запустился"); var text = p.StandardOutput.ReadToEndAsync(); if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new TimeoutException(); } return text.Result;
    }

    /// Sends a UDP packet to the router and waits for the answer from it; none means null.
    public static byte[]? Exchange(string host, int port, byte[] payload, IEnumerable<double>? delays = null)
    {
        using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); var buffer = new byte[1100];
        foreach (var pause in delays ?? RetryDelays)
        {
            try
            {
                sock.SendTo(payload, new IPEndPoint(IPAddress.Parse(host), port)); var deadline = Environment.TickCount64 + (long)(pause * 1000);
                while (true)
                {
                    var left = deadline - Environment.TickCount64; if (left <= 0) break;
                    if (!sock.Poll((int)Math.Min(int.MaxValue / 1000, left) * 1000, SelectMode.SelectRead)) break;
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n = sock.ReceiveFrom(buffer, ref from);
                    if (((IPEndPoint)from).Address.ToString() == host && n >= 4) return buffer[..n];
                }
            }
            catch (SocketException) { return null; }
        }
        return null;
    }

    static byte[] Mapped(string text) { var b = new byte[16]; b[10] = 0xff; b[11] = 0xff; IPAddress.Parse(text).GetAddressBytes().CopyTo(b, 12); return b; }
    static void Be16(byte[] b, int at, int v) { b[at] = (byte)(v >> 8); b[at + 1] = (byte)v; }
    static void Be32(byte[] b, int at, long v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
    static int ReadBe16(byte[] b, int at) => (b[at] << 8) | b[at + 1];

    public static byte[] PcpRequest(string client, int port, int wanted, int lease, byte[] nonce)
    {
        var p = new byte[60]; p[0] = 2; p[1] = 1; Be32(p, 4, lease); Mapped(client).CopyTo(p, 8); nonce.CopyTo(p, 24); p[36] = 6; Be16(p, 40, port); Be16(p, 42, wanted); return p;   // 6 = TCP; the suggested external address stays zero
    }

    /// PCP MAP for a TCP port: (the mapping, the reason of failure); the reason `silent` means the router did not answer.
    public static (Mapping?, string) PcpMap(string host, string internalAddress, int port, int lease = LeaseSeconds, Send? send = null, int udpPort = PmpPort, byte[]? nonce = null)
    {
        nonce ??= System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
        var reply = (send ?? ((h, p, b) => Exchange(h, p, b)))(host, udpPort, PcpRequest(internalAddress, port, port, lease, nonce)); if (reply is null) return (null, "silent");
        if (reply.Length < 24 || reply[0] != 2 || (reply[1] & 0x80) == 0) return (null, "unsupported");   // a NAT-PMP router answers version 2 with its own «version not supported»
        int result = reply[3]; if (result != 0) return (null, PcpResultText.TryGetValue(result, out var text) ? text : $"код ответа {result}");
        if (reply.Length < 60 || !reply[24..36].SequenceEqual(nonce)) return (null, "ответ роутера не к нашему запросу");
        int assigned = ReadBe16(reply, 42); var raw = new IPAddress(reply[44..60]);
        return (new Mapping(raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4().ToString() : raw.ToString().ToLowerInvariant(), assigned, internalAddress, port), "");
    }

    public static (string?, string) NatPmpExternalIp(string host, Send? send = null, int udpPort = PmpPort)
    {
        var reply = (send ?? ((h, p, b) => Exchange(h, p, b)))(host, udpPort, new byte[] { 0, 0 }); if (reply is null) return (null, "silent");
        if (reply.Length < 12 || reply[0] != 0 || reply[1] != 128) return (null, "unsupported");
        int result = ReadBe16(reply, 2); if (result != 0) return (null, PmpResultText.TryGetValue(result, out var text) ? text : $"код ответа {result}");
        return (new IPAddress(reply[8..12]).ToString(), "");
    }

    static byte[] PmpMapRequest(int internalPort, int externalPort, int lease) { var p = new byte[12]; p[1] = 2; Be16(p, 4, internalPort); Be16(p, 6, externalPort); Be32(p, 8, lease); return p; }

    /// NAT-PMP: first the router's external address, then the forwarding of a TCP port.
    public static (Mapping?, string) NatPmpMap(string host, string internalAddress, int port, int lease = LeaseSeconds, Send? send = null, int udpPort = PmpPort)
    {
        var (address, why) = NatPmpExternalIp(host, send, udpPort); if (address is null) return (null, why);
        var reply = (send ?? ((h, p, b) => Exchange(h, p, b)))(host, udpPort, PmpMapRequest(port, port, lease)); if (reply is null) return (null, "silent");
        if (reply.Length < 16 || reply[1] != 130) return (null, "unsupported");
        int result = ReadBe16(reply, 2); if (result != 0) return (null, PmpResultText.TryGetValue(result, out var text) ? text : $"код ответа {result}");
        return (new Mapping(address, ReadBe16(reply, 10), internalAddress, port), "");
    }

    /// Removes the forwarding: lease 0 (PCP the same request, NAT-PMP a request with external port 0).
    public static bool Unmap(string host, Mapping m, string protocol, Send? send = null, int udpPort = PmpPort, byte[]? nonce = null)
    {
        send ??= (h, p, b) => Exchange(h, p, b);
        if (protocol == "pcp") { var r = send(host, udpPort, PcpRequest(m.InternalIp, m.InternalPort, m.ExternalPort, 0, nonce ?? System.Security.Cryptography.RandomNumberGenerator.GetBytes(12))); return r is not null && r.Length >= 4 && r[3] == 0; }
        var reply = send(host, udpPort, PmpMapRequest(m.InternalPort, 0, 0)); return reply is not null && reply.Length >= 4 && ReadBe16(reply, 2) == 0;
    }

    /// Tries PCP, then NAT-PMP on every gateway: (the mapping, the way, the gateway, the reason). The way is `pcp` or `natpmp`; the reason is empty on success, `silent` means nobody answered.
    public static (Mapping?, string Way, string Gateway, string Reason, byte[]? Nonce) TryOpen(IEnumerable<string> hosts, int port, int lease = LeaseSeconds, Send? send = null, int udpPort = PmpPort, Func<Gateway, string?>? localAddress = null, byte[]? nonce = null)
    {
        var reasons = new List<string>(); localAddress ??= LocalAddressTowards; nonce ??= System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);   // one nonce for the mapping: a renewal and the removal must carry the nonce of the request that made it (RFC 6887)
        foreach (var host in hosts)
        {
            var internalAddress = localAddress(new Gateway(host, udpPort, "", "")); if (internalAddress is null) continue;
            foreach (var name in new[] { "pcp", "natpmp" })
            {
                var (mapping, why) = name == "pcp" ? PcpMap(host, internalAddress, port, lease, send, udpPort, nonce) : NatPmpMap(host, internalAddress, port, lease, send, udpPort);
                if (mapping is not null)
                {
                    if (!IsGlobalAddress(mapping.ExternalIp)) { Unmap(host, mapping, name, send, udpPort, nonce); return (null, name, host, $"внешний адрес роутера не белый: {AddressKind(mapping.ExternalIp)}", null); }   // opened, but unreachable from outside: the provider's NAT or a second router
                    return (mapping, name, host, "", nonce);
                }
                reasons.Add(why);
            }
        }
        var meaningful = reasons.Where(r => r is not ("silent" or "unsupported")).ToList();
        return (null, "", "", meaningful.Count > 0 ? meaningful[0] : reasons.Contains("unsupported") ? "unsupported" : "silent", null);
    }
}

/// Holds the port forwarding: renews the lease, removes it at stop. UPnP first, then NAT-PMP/PCP (many routers have only that on). `Reason` is why the port did not open (for the journal and the page), `Code` the same in one word
/// without details, `Via` the way that worked (`upnp`/`pcp`/`natpmp`).
public sealed class PortMapper(int port, double renewEvery = SharePortMap.LeaseSeconds / 2.0, Func<Task<Gateway?>>? gatewayFinder = null, Func<IEnumerable<string>, int, byte[]?, (Mapping?, string, string, string, byte[]?)>? pmpOpen = null, Func<IEnumerable<string>>? pmpHosts = null)
{
    Gateway? _gateway; string _pmpGateway = ""; byte[]? _pcpNonce; readonly CancellationTokenSource _stop = new(); Task? _renewal;
    public Mapping? Mapping { get; private set; }
    public string Reason { get; private set; } = ""; public string Code { get; private set; } = ""; public string Via { get; private set; } = "";

    public static string CodeOf(string reason)
    {
        if (reason.Contains("CGNAT")) return "cgnat"; if (reason.Contains("частный")) return "double_nat"; if (reason.Contains("не белый") || reason.Contains("служебный")) return "not_public";
        if (reason.Contains("отказал") || reason.Contains("не разрешает")) return "refused"; if (reason.Contains("не назвал внешний")) return "no_external_ip"; if (reason.Contains("не ответил")) return "no_answer"; return "other";
    }

    public async Task<Mapping?> StartAsync()
    {
        Reason = Code = Via = ""; var gateway = await (gatewayFinder ?? (() => SharePortMap.FindGatewayAsync()))(); string upnpReason, code;
        if (gateway is null) { upnpReason = "роутер с UPnP не нашёлся (UPnP выключен или его нет)"; code = "no_router"; }
        else
        {
            var internalAddress = SharePortMap.LocalAddressTowards(gateway); if (internalAddress is null) { Reason = "не удалось определить адрес компьютера в сети роутера"; Code = "no_local_ip"; return null; }
            var (mapping, why) = await SharePortMap.TryAddMappingAsync(gateway, internalAddress, port); upnpReason = why;
            if (mapping is not null) { _gateway = gateway; Mapping = mapping; Via = "upnp"; Code = "via_upnp"; StartRenewal(); return mapping; }
            code = CodeOf(upnpReason);
        }
        // UPnP did not help: many routers have it off but NAT-PMP or PCP on
        var (pm, via, host, pmpReason, nonce) = TryPmp(gateway?.Host ?? "", null);
        if (pm is not null) { _pmpGateway = host; _pcpNonce = nonce; Mapping = pm; Via = via; Code = "via_" + via; StartRenewal(); return pm; }
        bool meaningful = pmpReason is not ("silent" or "unsupported" or "");
        if (gateway is null && meaningful) { Reason = pmpReason; Code = CodeOf(pmpReason); }
        else if (gateway is null) { Reason = upnpReason + ", NAT-PMP и PCP тоже не ответили"; Code = "no_router"; }
        else { Reason = upnpReason; Code = code; }
        return null;
    }

    (Mapping?, string, string, string, byte[]?) TryPmp(string upnpHost, byte[]? nonce)
    {
        try
        {
            var hosts = (pmpHosts?.Invoke() ?? SharePortMap.DefaultGateways()).ToList(); if (upnpHost.Length > 0 && !hosts.Contains(upnpHost)) hosts.Insert(0, upnpHost);
            var list = hosts.Take(SharePortMap.MaxGateways + 1).ToList(); return pmpOpen is not null ? pmpOpen(list, port, nonce) : SharePortMap.TryOpen(list, port, nonce: nonce);
        }
        catch (Exception) { return (null, "", "", "silent", null); }   // the second way must not break the first
    }

    void StartRenewal() => _renewal = Task.Run(async () =>
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(renewEvery), _stop.Token); if (Mapping is null) continue;
                if (Via == "upnp" && _gateway is not null) await SharePortMap.TryAddMappingAsync(_gateway, Mapping.InternalIp, port); else if (_pmpGateway.Length > 0) TryPmp(_pmpGateway, _pcpNonce);
            }
        }
        catch (OperationCanceledException) { }
    });

    public async Task StopAsync()
    {
        _stop.Cancel();
        if (Mapping is not null)
        {
            if (Via == "upnp" && _gateway is not null) await SharePortMap.DeleteMappingAsync(_gateway, Mapping);
            else if (_pmpGateway.Length > 0) { try { SharePortMap.Unmap(_pmpGateway, Mapping, Via, nonce: _pcpNonce); } catch (Exception) { } }
        }
        _gateway = null; Mapping = null; _pmpGateway = "";
    }
}
