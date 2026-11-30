using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
namespace Kvn.Cores;

/// `State`: ok (the server answered, `PingMs` is the RTT) | no_answer (the core did not reach the target through the server) | unmeasured (nothing to measure it
/// with, or the address cannot be learned: never taken for "dead").
public sealed record ProbeResult(string State, int? PingMs = null, string Reason = "", double? Mbps = null, IReadOnlyDictionary<string, ServiceVerdict>? Services = null, bool ViaTunnel = false)
{
    public const string Ok = "ok", NoAnswer = "no_answer", Unmeasured = "unmeasured";
    public bool Measured => State != Unmeasured;
}

/// Port of `network/latency_probe.py`: a server's latency by a REAL connection through the same core that connects the VPN (Xray for VLESS/VMess/Trojan,
/// sing-box for Shadowsocks and the like, the official client for Hysteria2), through a temporary local HTTP proxy. On the wire it is an ordinary client
/// connection: the core's handshake with a browser fingerprint, an encrypted request inside the tunnel, no empty connections. The server name comes from the
/// trusted DoH or the remembered address and is handed to the core directly, so the provider's DNS never sees it; with no address the server is "not measured",
/// not "dead". The number is a WARM request: the first opens the connection (handshakes with the server and TLS to the target), the next ones reuse it,
/// and their time is a circle client → server → target → back, that is the RTT to the server (a cold time with all handshakes is 800-1000 ms instead of the real 40-120).
public sealed class LatencyProbe(CoreBundle bundle, string speedTestDirectory, BootstrapDns dns)
{
    /// With the WARP entry hop on, every connection to our server must enter through WARP so the provider never sees the server address. A probe starts its own temporary core that dials the server directly, outside the live tunnel,
    /// so it would show that address: until it can enter through the hop it is not made, and this is said instead (owner decision 2026-11-25; port of `network/entry_hop.py`). The probe of the ACTIVE proxy runs inside the live core and is unaffected.
    public static bool WarpEntryActive { get; set; }
    /// «IPv6 first» for the temporary cores of the checks: the setting is on and the network has IPv6. The answer is kept for 30 s (the network is looked at no more often).
    public Func<bool> Ipv6First { get; set; } = () => false;
    /// «Только IPv4» (4) / «Только IPv6» (6) from the settings, or null: the temporary core of a check dials ONLY that family, so a check says whether THAT path works (no second attempt that lets the core pick another family).
    public Func<int?> StrictFamily { get; set; } = () => null;
    public const string WarpRefusal = "Замер сервера идёт мимо входа через WARP и показал бы адрес сервера провайдеру. Выключите вход через WARP, чтобы замерить";
    public const string ProbeHost = "www.gstatic.com", ProbePath = "/generate_204";
    public const int WarmRequests = 2;
    public static readonly TimeSpan CoreStartTimeout = TimeSpan.FromSeconds(10), RequestTimeout = TimeSpan.FromSeconds(8);

    /// Why this server cannot be checked through a core; empty = it can.
    public static string UnmeasurableReason(PlanNode node)
    {
        switch (node.Core)
        {
            case ProtocolCore.Amnezia: return "AmneziaWG проверяется только подключением";
            case ProtocolCore.Naive: return "NaiveProxy проверяется только подключением";
            case ProtocolCore.Xray:
                var tls = NodeValidation.Problem(new ImportedNode(node.Name, node.Scheme, node.Server, node.Port, node.Link, node.Outbound));
                return tls is not null && node.Outbound["streamSettings"]?["tlsSettings"] is not null ? $"Тест для {node.Name} пропущен: Xray 26.x не поддерживает allowInsecure без pcs." : "";
            case ProtocolCore.Hysteria: return IsHysteriaLink(node) ? "" : "Hysteria2 проверяется по исходной ссылке hy2://";
            case ProtocolCore.SingBox: return SingboxOutbound.IsEndpoint(node.Outbound) ? "Конечные точки WireGuard проверяются только подключением" : "";
        }
        return "";
    }

    /// Why this server cannot be checked THROUGH the live tunnel (its transport is UDP, which a TCP-only local proxy cannot carry); empty = it can.
    public static string ViaTunnelReason(PlanNode node)
    {
        switch (node.Core)
        {
            case ProtocolCore.Hysteria: return "Hysteria2 идёт по UDP: через туннель его не проверить";
            case ProtocolCore.Xray:
                if (node.Outbound["streamSettings"] is JsonObject stream && (XrayOutbound.TlsOverQuic(stream) || (stream["network"]?.ToString() ?? "").Trim().ToLowerInvariant() is "kcp" or "mkcp")) return "Этот транспорт идёт по UDP: через туннель его не проверить";
                return "";
            case ProtocolCore.SingBox:
                var type = (node.Outbound["type"]?.ToString() ?? "").Trim().ToLowerInvariant();
                return type is "tuic" or "hysteria" or "hysteria2" or "wireguard" ? "Этот протокол идёт по UDP: через туннель его не проверить" : "";
        }
        return "";
    }

    /// The loopback HTTP proxy of the live tunnel as a dialer: the temporary core connects to the server THROUGH it, so the provider sees the tunnel only and never a connection to the server being checked.
    const string ViaTag = "via-tunnel";
    static JsonObject ViaXrayOutbound(int viaPort) => new() { ["tag"] = ViaTag, ["protocol"] = "http", ["settings"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["address"] = "127.0.0.1", ["port"] = viaPort }) } };
    static JsonObject ViaSingboxOutbound(int viaPort) => new() { ["type"] = "http", ["tag"] = ViaTag, ["server"] = "127.0.0.1", ["server_port"] = viaPort };

    public static bool IsHysteriaLink(PlanNode node) => (node.Outbound["type"]?.ToString() ?? "").Trim().ToLowerInvariant() == "hysteria2" && (node.Link ?? "").Trim().Split(':')[0].ToLowerInvariant() is "hy2" or "hysteria2" && HysteriaUri.Invalid(node.Link) is null;

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    // ---- a core's own config for one server ----
    public static JsonObject XrayConfig(PlanNode node, int port, string host, IReadOnlyList<string> addresses, bool ipv6First = false, int viaPort = 0)
    {
        var outbound = XrayOutbound.ApplyBrowserFingerprint(XrayOutbound.Normalize((JsonObject)node.Outbound.DeepClone())); outbound["tag"] = "proxy";
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none" },
            ["inbounds"] = new JsonArray(new JsonObject { ["tag"] = "http-in", ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "http", ["settings"] = new JsonObject() }),
            ["outbounds"] = new JsonArray(outbound),
        };
        if (viaPort > 0)
        {
            ((JsonArray)config["outbounds"]!).Add(ViaXrayOutbound(viaPort));
            var viaStream = outbound["streamSettings"] as JsonObject ?? new JsonObject(); outbound["streamSettings"] = viaStream;
            var viaSockopt = viaStream["sockopt"] as JsonObject ?? new JsonObject(); viaStream["sockopt"] = viaSockopt; viaSockopt["dialerProxy"] = ViaTag;
        }
        if (!addresses.Contains(host))
        {
            // The server's address comes from Xray's built-in DNS hosts, not from the system.
            // Without a race `UseIP` picks an address at random from both families: on a network without IPv6 half of the checks of a server with an AAAA went nowhere.
            // So one family, and with «IPv6 first» Xray's own race (happyEyeballs).
            bool dual = addresses.Select(a => a.Contains(':')).Distinct().Count() > 1, race = ipv6First && dual;
            config["dns"] = new JsonObject { ["hosts"] = new JsonObject { [host] = new JsonArray((race ? addresses.ToList() : FirstFamily(addresses)).Select(a => (JsonNode?)a).ToArray()) } };
            var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject(); outbound["streamSettings"] = stream;
            var sockopt = stream["sockopt"] as JsonObject ?? new JsonObject(); stream["sockopt"] = sockopt; sockopt["domainStrategy"] = "UseIP";
            if (race) sockopt["happyEyeballs"] = new JsonObject { ["prioritizeIPv6"] = addresses[0].Contains(':'), ["tryDelayMs"] = 250, ["interleave"] = 1, ["maxConcurrentTry"] = 2 };
        }
        return config;
    }

    static List<string> FirstFamily(IReadOnlyList<string> addresses) { var f = addresses.Count > 0 && addresses[0].Contains(':'); var same = addresses.Where(a => a.Contains(':') == f).ToList(); return same.Count > 0 ? same : addresses.ToList(); }

    public static JsonObject SingboxConfig(PlanNode node, int port, string host, IReadOnlyList<string> addresses, bool ipv6First = false, int viaPort = 0)
    {
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "panic" },
            ["inbounds"] = new JsonArray(new JsonObject { ["type"] = "http", ["tag"] = "probe-in", ["listen"] = "127.0.0.1", ["listen_port"] = port }),
            ["route"] = new JsonObject { ["final"] = "proxy" },
            ["outbounds"] = new JsonArray(SingboxOutbound.Build(node, "proxy")),
        };
        if (viaPort > 0) { var outs = (JsonArray)config["outbounds"]!; ((JsonObject)outs[0]!)["detour"] = ViaTag; outs.Add(ViaSingboxOutbound(viaPort)); }
        if (!addresses.Contains(host))
        {
            config["dns"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["type"] = "hosts", ["tag"] = "probe-hosts", ["predefined"] = new JsonObject { [host] = new JsonArray(addresses.Select(a => (JsonNode?)a).ToArray()) } }) };
            // The same sing-box race as the connection's: IPv6, 300 ms later IPv4.
            ((JsonObject)config["route"]!)["default_domain_resolver"] = ipv6First && addresses.Count > 0 && addresses[0].Contains(':') ? new JsonObject { ["server"] = "probe-hosts", ["strategy"] = "prefer_ipv6" } : "probe-hosts";
        }
        return config;
    }

    public static JsonObject HysteriaConfig(PlanNode node, int port, string host, IReadOnlyList<string> addresses, bool ipv6First = false)
    {
        var config = Kvn.Runtime.HysteriaConfig.BuildUriClientConfig(node.Link.Trim(), node.Outbound, "127.0.0.1", port, "", "");
        config.Remove("socks5"); config["http"] = new JsonObject { ["listen"] = $"127.0.0.1:{port}" };
        if (!addresses.Contains(host))
        {
            // One pinned address, no fallback: IPv6 only if it already worked with this name.
            var address = ServerFamily.OrderAddresses(host, addresses, ipv6First, ServerFamily.Memory, provenOnly: true).First();
            var tls = config["tls"] as JsonObject ?? new JsonObject(); config["tls"] = tls; tls.TryAdd("sni", host); config["server"] = ServerFamily.ReplaceServerHost(config["server"]!.ToString(), address);
        }
        return config;
    }

    // ---- the temporary core ----
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr reserved);

    /// The same binary under its own name (a hard link, else a copy): the plan of a TUN session routes that process directly, so the probe's own sockets
    /// do not enter the tunnel, and the main helper (`xray.exe`) is not touched. Any failure means: run from the original path (measuring matters more than bypassing TUN).
    public static string PrepareCopy(string source, string target)
    {
        try
        {
            if (!File.Exists(source)) return source; if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return source;
            bool Same() { var a = new FileInfo(source); var b = new FileInfo(target); return b.Exists && a.Length == b.Length && Math.Abs((a.LastWriteTimeUtc - b.LastWriteTimeUtc).TotalSeconds) < 2; }
            if (Same()) return target;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); var tmp = target + ".tmp"; File.Delete(tmp);
            if (!CreateHardLinkW(tmp, source, IntPtr.Zero)) File.Copy(source, tmp, true);
            File.Move(tmp, target, true); return Same() ? target : source;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return source; }
    }

    /// Latency of one server. A first attempt goes to the address from the trusted DNS; if it did not get through, one more attempt where the core resolves the name itself
    /// (in TUN mode through the DNS of sing-box): a one-time failure of the pinned address is not taken for a dead server.
    public async Task<ProbeResult> ProbeNodeAsync(PlanNode node, bool ipv6First = false, CancellationToken ct = default, int viaPort = 0)
    {
        var first = await ProbeOnceAsync(node, useTrustedAddress: true, ct, viaPort);
        if (StrictFamily() is not null) return first;   // a strict family has no «second attempt where the core resolves the name itself»
        if (first.State != ProbeResult.NoAnswer || first.Reason == NameMissing || ct.IsCancellationRequested || IPAddress.TryParse(node.Server.Trim('[', ']'), out _)) return first;
        var second = await ProbeOnceAsync(node, useTrustedAddress: false, ct, viaPort);
        return second.State == ProbeResult.Ok ? second : new ProbeResult(ProbeResult.NoAnswer, Reason: $"{first.Reason}; без закреплённого адреса: {second.Reason}");
    }

    // ---- speed: the same temporary core, a download through it measured by `SpeedMeter` (port of `SpeedTestWorker`) ----
    /// Foreign targets only: traffic through a VPN goes abroad, and a server whose address is Russian (an entry bridge, a CDN) would otherwise be measured to a Russian site, there and back across the border.
    public static readonly IReadOnlyDictionary<string, string> SpeedUrlsByCountry = new Dictionary<string, string>
    {
        ["nl"] = "https://ams.download.datapacket.com/100mb.bin", ["de"] = "https://fra.download.datapacket.com/100mb.bin", ["gb"] = "https://lon.download.datapacket.com/100mb.bin", ["uk"] = "https://lon.download.datapacket.com/100mb.bin",
        ["fr"] = "https://par.download.datapacket.com/100mb.bin", ["se"] = "https://sto.download.datapacket.com/100mb.bin", ["no"] = "https://osl.download.datapacket.com/100mb.bin", ["dk"] = "https://sto.download.datapacket.com/100mb.bin",
        ["fi"] = "https://sto.download.datapacket.com/100mb.bin", ["at"] = "https://fra.download.datapacket.com/100mb.bin", ["ch"] = "https://fra.download.datapacket.com/100mb.bin", ["be"] = "https://ams.download.datapacket.com/100mb.bin",
        ["lu"] = "https://fra.download.datapacket.com/100mb.bin", ["pl"] = "https://ber.download.datapacket.com/100mb.bin", ["cz"] = "https://ber.download.datapacket.com/100mb.bin", ["ie"] = "https://lon.download.datapacket.com/100mb.bin",
        ["us"] = "https://ams.download.datapacket.com/100mb.bin",
    };
    public const string DefaultSpeedUrl = "https://fra.download.datapacket.com/100mb.bin";
    public const string SpeedUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    public const double SpeedTimeoutSec = 6, SpeedWarmupSec = 1.0, SpeedWindowSec = 2.0, SpeedSettleMaxSec = 8.0;
    public const int SpeedRounds = 1, SpeedRetries = 1;
    public const long SpeedMaxBytes = 96L * 1024 * 1024;
    public static string SpeedUrl(string? countryCode) => SpeedUrlsByCountry.TryGetValue((countryCode ?? "").ToLowerInvariant(), out var u) ? u : DefaultSpeedUrl;

    /// The speed of one server in MB/s (the manual test: windowed adaptive measure, one retry), or a "no answer" when nothing came. Same two-step name handling as the latency check.
    public async Task<ProbeResult> SpeedNodeAsync(PlanNode node, string? countryCode, Action<int>? percent = null, bool checkServices = false, CancellationToken ct = default)
    {
        var first = await SpeedOnceAsync(node, countryCode, true, percent, checkServices, ct);
        if (first.State != ProbeResult.NoAnswer || first.Reason == NameMissing || ct.IsCancellationRequested || IPAddress.TryParse(node.Server.Trim('[', ']'), out _)) return first;
        var second = await SpeedOnceAsync(node, countryCode, false, percent, checkServices, ct);
        return second.State == ProbeResult.Ok ? second : new ProbeResult(ProbeResult.NoAnswer, Reason: $"{first.Reason}; без закреплённого адреса: {second.Reason}");
    }

    Task<ProbeResult> SpeedOnceAsync(PlanNode node, string? countryCode, bool trusted, Action<int>? percent, bool checkServices, CancellationToken ct) => WarpEntryActive ? Task.FromResult(new ProbeResult(ProbeResult.Unmeasured, Reason: WarpRefusal)) : WithCoreAsync(node, trusted, async port =>
    {
        var url = SpeedUrl(countryCode); var results = new List<double>(); int attempts = SpeedRounds + SpeedRetries;
        for (int attempt = 0; attempt < attempts && !ct.IsCancellationRequested; attempt++)
        {
            int from = 20 + 70 * attempt / attempts, to = 20 + 70 * (attempt + 1) / attempts;
            var bps = await DownloadSpeedAsync(port, url, new SpeedOptions(SpeedTimeoutSec, SpeedMaxBytes, true, SpeedWarmupSec, SpeedWindowSec, SpeedSettleMaxSec), f => percent?.Invoke(from + (int)((to - from) * f)), ct);
            if (bps is > 0) { results.Add(Math.Round(bps.Value / (1024 * 1024), 2)); if (results.Count >= SpeedRounds) break; }
        }
        if (results.Count == 0) return new ProbeResult(ProbeResult.NoAnswer, Reason: "загрузка тестового файла не удалась");
        if (results.Count > 1) { results.Sort(); results.RemoveAt(0); }   // several rounds: the worst is dropped, the rest averaged
        // What opens through this server, over the same temporary proxy; a failure of the check never spoils the speed.
        IReadOnlyDictionary<string, ServiceVerdict>? services = null;
        if (checkServices && !ct.IsCancellationRequested) { try { services = await ServiceCheck.CheckAllAsync(port, ct); } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { } }
        return new ProbeResult(ProbeResult.Ok, Mbps: Math.Round(results.Average(), 2), Services: services);
    }, ct);

    /// One download through the HTTP proxy on `port`, in bytes per second (null: nothing came). The read of every chunk has its own time limit, like a socket timeout.
    public static async Task<double?> DownloadSpeedAsync(int port, string url, SpeedOptions options, Action<double>? onFraction = null, CancellationToken ct = default)
    {
        // `port` <= 0: no proxy, an ordinary connection (in TUN the tunnel itself carries it).
        using var handler = new SocketsHttpHandler { Proxy = port > 0 ? new WebProxy($"http://127.0.0.1:{port}") : null, UseProxy = port > 0, ConnectTimeout = TimeSpan.FromSeconds(options.Timeout), PooledConnectionLifetime = TimeSpan.Zero };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; var clock = Stopwatch.StartNew(); var buffer = new byte[SpeedMeter.Chunk];
        return await SpeedMeter.MeasureAsync(async token =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.TryAddWithoutValidation("User-Agent", SpeedUserAgent);
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token); opening.CancelAfter(TimeSpan.FromSeconds(options.Timeout));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, opening.Token); response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(token);
            return new SpeedSource(response.Content.Headers.ContentLength ?? 0, async t => { using var read = CancellationTokenSource.CreateLinkedTokenSource(t); read.CancelAfter(TimeSpan.FromSeconds(options.Timeout)); return await stream.ReadAsync(buffer.AsMemory(), read.Token); });
        }, options, () => clock.Elapsed.TotalSeconds, onFraction, ct);
    }

    /// The control measurement of the smart check: a short bounded download (3 MiB, 6 s) of the common test file, through the running tunnel (`port` > 0: its HTTP proxy; <= 0: an ordinary connection that the TUN carries).
    /// Bytes per second, null when nothing came (the first answer of a hanging server counts as what came before it broke).
    public static Task<double?> ControlSpeedAsync(int port, CancellationToken ct = default) => DownloadSpeedAsync(port, DefaultSpeedUrl, new SpeedOptions(SmartProbeTimeoutSec, SmartProbeMaxBytes, true), null, ct);
    public const double SmartProbeTimeoutSec = 6.0; public const long SmartProbeMaxBytes = 3L * 1024 * 1024;

    /// A candidate of the smart check: the same short measurement through a temporary core that carries ONLY this server (the active connection is not touched), bytes per second or null.
    public async Task<double?> CandidateSpeedAsync(PlanNode node, CancellationToken ct = default)
    {
        if (WarpEntryActive) return null;
        async Task<double?> Once(bool trusted) { var r = await WithCoreAsync(node, trusted, async port => { var bps = await ControlSpeedAsync(port, ct); return bps is > 0 ? new ProbeResult(ProbeResult.Ok, Mbps: bps.Value / (1024.0 * 1024)) : new ProbeResult(ProbeResult.NoAnswer, Reason: "загрузка не удалась"); }, ct); return r.State == ProbeResult.Ok ? r.Mbps * 1024 * 1024 : null; }
        var first = await Once(true); if (first is > 0 || ct.IsCancellationRequested || IPAddress.TryParse(node.Server.Trim('[', ']'), out _)) return first;
        return await Once(false);
    }

    public const string NameMissing = "имя сервера не существует";

    Task<ProbeResult> ProbeOnceAsync(PlanNode node, bool useTrustedAddress, CancellationToken ct, int viaPort = 0) => WarpEntryActive && viaPort <= 0 ? Task.FromResult(new ProbeResult(ProbeResult.Unmeasured, Reason: WarpRefusal)) : WithCoreAsync(node, useTrustedAddress, async port => new ProbeResult(ProbeResult.Ok, await WarmRttAsync(port, ct: ct), ViaTunnel: viaPort > 0), ct, viaPort);

    /// Runs `measure` against the HTTP proxy of a temporary core that carries ONLY this server (the same core that connects the VPN). The core is stopped and its config deleted afterwards.
    async Task<ProbeResult> WithCoreAsync(PlanNode node, bool useTrustedAddress, Func<int, Task<ProbeResult>> measure, CancellationToken ct, int viaPort = 0)
    {
        var reason = UnmeasurableReason(node); if (reason.Length > 0) return new ProbeResult(ProbeResult.Unmeasured, Reason: reason);
        if (viaPort > 0 && ViaTunnelReason(node) is { Length: > 0 } viaReason) return new ProbeResult(ProbeResult.Unmeasured, Reason: viaReason);
        var host = (node.Server ?? "").Trim().Trim('[', ']'); if (host.Length == 0 || node.Port <= 0) return new ProbeResult(ProbeResult.Unmeasured, Reason: "у сервера нет адреса");
        List<string> addresses; bool v6 = Ipv6First(); int? strict = StrictFamily();
        if (!useTrustedAddress) addresses = new() { host };   // the core resolves the name itself
        else if (IPAddress.TryParse(host, out var literal)) addresses = new() { literal.ToString() };
        else
        {
            try
            {
                var r = await dns.ResolveAsync(host, ct: ct, allowSystem: false);   // the system resolver is never asked for the name of a server
                addresses = ServerFamily.OrderAddresses(host, r.Addresses.OrderBy(a => a.Contains(':')).ThenBy(a => a, StringComparer.Ordinal), v6, ServerFamily.Memory).ToList();
                if (addresses.Count == 0) return new ProbeResult(ProbeResult.Unmeasured, Reason: "адрес сервера не узнать без открытого DNS");
            }
            catch (BootstrapNameNotFoundException) { return new ProbeResult(ProbeResult.NoAnswer, Reason: NameMissing); }
            catch (IOException) { return new ProbeResult(ProbeResult.Unmeasured, Reason: "адрес сервера не узнать без открытого DNS"); }
        }
        if (strict is { } sf)
        {
            if (!useTrustedAddress) return new ProbeResult(ProbeResult.Unmeasured, Reason: $"Только IPv{sf}: без закреплённого адреса семейство не удержать");
            addresses = addresses.Where(a => IPAddress.TryParse(a, out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 ? 6 : 4) == sf).ToList();
            if (addresses.Count == 0) return new ProbeResult(ProbeResult.Unmeasured, Reason: $"Только IPv{sf}: у сервера нет адреса IPv{sf}");
        }
        int port = FreePort(); string exe; string[] args; JsonObject config; string cwd = bundle.Directory; Dictionary<string, string>? env = null;
        try
        {
            switch (node.Core)
            {
                case ProtocolCore.Xray:
                    exe = PrepareCopy(bundle.Xray, Path.Combine(speedTestDirectory, "xray-speedtest.exe")); config = XrayConfig(node, port, host, addresses, v6, viaPort); args = new[] { "run", "-c" }; env = new() { ["XRAY_LOCATION_ASSET"] = bundle.Directory }; break;
                case ProtocolCore.Hysteria:
                    exe = PrepareCopy(bundle.Hysteria, Path.Combine(speedTestDirectory, "hysteria-speedtest.exe")); config = HysteriaConfig(node, port, host, addresses, v6); args = new[] { "--disable-update-check", "--log-level", "error", "client", "--config" }; break;
                default:
                    exe = PrepareCopy(bundle.SingBox, Path.Combine(speedTestDirectory, "sing-box-speedtest.exe")); config = SingboxConfig(node, port, host, addresses, v6, viaPort); args = new[] { "run", "--disable-color", "-c" }; break;
            }
        }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or InvalidCastException or NotPortedException) { return new ProbeResult(ProbeResult.Unmeasured, Reason: "конфиг ядра не собрать: " + e.Message); }
        catch (CoreMissingException) { return new ProbeResult(ProbeResult.Unmeasured, Reason: "нет ядра для этого протокола"); }

        var configFile = Path.Combine(Path.GetTempPath(), "probe_" + Guid.NewGuid().ToString("N")[..10] + ".json");
        using var job = new JobObject(); ManagedProcess? proc = null;
        try
        {
            await File.WriteAllTextAsync(configFile, config.ToJsonString(), ct);
            var psi = new ProcessStartInfo(exe) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args.Append(configFile)) psi.ArgumentList.Add(a); if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true }; process.Start(); job.Assign(process); process.BeginOutputReadLine(); process.BeginErrorReadLine();
            try
            {
                var deadline = DateTime.UtcNow + CoreStartTimeout; bool ready = false;
                while (!ct.IsCancellationRequested && DateTime.UtcNow < deadline) { if (process.HasExited) break; if (PortOpen(port)) { ready = !process.HasExited; break; } await Task.Delay(50, ct); }
                try { File.Delete(configFile); } catch (IOException) { }   // the config holds the server's keys; the core has read it
                if (ct.IsCancellationRequested) return new ProbeResult(ProbeResult.Unmeasured, Reason: "отменено");
                if (!ready) return new ProbeResult(ProbeResult.Unmeasured, Reason: "временное ядро не запустилось");
                try { return await measure(port); }
                catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested) { var why = e.InnerException?.Message ?? e.Message; return viaPort > 0 ? new ProbeResult(ProbeResult.Unmeasured, Reason: "не ответил через туннель (мог быть недоступен с выхода туннеля, а не мёртв): " + why, ViaTunnel: true) : new ProbeResult(ProbeResult.NoAnswer, Reason: why); }
            }
            finally { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return new ProbeResult(ProbeResult.Unmeasured, Reason: "временное ядро: " + e.Message); }
        finally { try { File.Delete(configFile); } catch (IOException) { } if (proc is not null) await proc.DisposeAsync(); }
    }

    static bool PortOpen(int port) { try { using var c = new TcpClient(); return c.ConnectAsync("127.0.0.1", port).Wait(500); } catch (Exception e) when (e is AggregateException or SocketException) { return false; } }

    /// RTT through the proxy on `port`: the best of the warm requests, ms. The first request opens the connection and is the fallback value.
    public static async Task<int> WarmRttAsync(int port, int warm = WarmRequests, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{port}"), UseProxy = true, ConnectTimeout = timeout ?? RequestTimeout }) { Timeout = timeout ?? RequestTimeout };
        async Task<double> Request()
        {
            var clock = Stopwatch.StartNew();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{ProbeHost}{ProbePath}") { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36"); req.Headers.TryAddWithoutValidation("Accept", "*/*"); req.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
            using var reply = await http.SendAsync(req, ct); await reply.Content.ReadAsByteArrayAsync(ct);
            if ((int)reply.StatusCode >= 500) throw new IOException($"HTTP {(int)reply.StatusCode}");
            return clock.Elapsed.TotalMilliseconds;
        }
        var best = await Request(); double? warmBest = null; var samples = new List<double> { best };   // cold: the handshakes with the server and TLS to the target
        // A warm request that failed (the tunnel closed the idle connection, a stream was reset) must not leave the COLD time on the screen as «the ping»: it is tried again on a fresh connection (up to three more times),
        // and the number is the lowest warm time; the cold one is the answer only when no warm request got through at all.
        for (int attempt = 0, got = 0; attempt < Math.Max(1, warm) + 3 && got < Math.Max(1, warm); attempt++)
        {
            try { var t = await Request(); samples.Add(t); got++; warmBest = warmBest is null ? t : Math.Min(warmBest.Value, t); }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested) { samples.Add(-1); try { await Task.Delay(150, ct); } catch (OperationCanceledException) { break; } }
        }
        Kvn.Domain.Tracing.Detail("пинг", () => $"замер через соединение: холодный {best:0} мс, тёплые {string.Join(", ", samples.Skip(1).Select(x => x < 0 ? "сбой" : x.ToString("0") + " мс"))} → {(warmBest ?? best):0} мс");
        return Math.Max(1, (int)Math.Round(warmBest ?? best));
    }
}
