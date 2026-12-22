using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Kvn.Runtime;
namespace Kvn.Cores;

/// The production environment of the planner: real free-port probing, real randomness. Tests use `DeterministicEnvironment` instead.
public sealed class SystemPlanEnvironment(CoreBundle bundle, string dataDirectory, BootstrapDns? dns = null) : IPlanEnvironment
{
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    /// Set by the connection service from the settings; the planner asks for these two ports first.
    /// Ports a core could not bind at an earlier try (see `LocalPortFailure`): never offered again by this service.
    public ISet<int> AvoidPorts { get; set; } = new HashSet<int>();
    public (string User, string Password)? LocalProxyAuth { get; set; }
    public bool LocalProxyBlocksUdp { get; set; }
    public IReadOnlyList<(string User, string Password)> PhoneLogins { get; set; } = Array.Empty<(string, string)>();
    public int RequestedPhonesPort { get; set; } = 1392;
    public (string User, string Password)? DeviceLogin { get; set; }
    public int RequestedDevicesPort { get; set; } = 1393;
    public bool GuardOpenPorts => true;
    public (int Socks, int Http) RequestedProxyPorts { get; set; } = (Kvn.Runtime.SingboxContracts.DefaultSocksPort, Kvn.Runtime.SingboxContracts.DefaultHttpPort);
    public SpeedTestPaths SpeedTest { get; } = new(System.IO.Path.Combine(dataDirectory, "speedtest", "xray-speedtest.exe"), System.IO.Path.Combine(dataDirectory, "speedtest", "hysteria-speedtest.exe"), System.IO.Path.Combine(dataDirectory, "speedtest", "sing-box-speedtest.exe"));

    static bool TryBind(IPAddress address, int port)
    {
        if (port is <= 0 or > 65535) return false;
        try { var l = new TcpListener(address, port) { ExclusiveAddressUse = true }; l.Start(); l.Stop(); return true; } catch (SocketException) { return false; }
    }

    public bool IsLocalPortFree(string listen, int port) => !AvoidPorts.Contains(port) && TryBind(IPAddress.TryParse(listen, out var a) ? a : IPAddress.Loopback, port);

    public int FindFreePort(int preferred, IEnumerable<int>? portRange = null, ISet<int>? excluded = null, bool allowEphemeralFallback = false)
    {
        excluded = excluded is null ? new HashSet<int>(AvoidPorts) : new HashSet<int>(excluded.Concat(AvoidPorts)); var candidates = new List<int>(); if (preferred > 0) candidates.Add(preferred);
        foreach (var p in portRange ?? Enumerable.Range(preferred, 100)) if (p != preferred) candidates.Add(p);
        foreach (var p in candidates) if (p > 0 && !excluded.Contains(p) && TryBind(IPAddress.Loopback, p)) return p;
        if (allowEphemeralFallback)   // Hyper-V/WinNAT may reserve a whole range: ask Windows for a usable dynamic port instead
            for (int i = 0; i < 32; i++) { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); if (!excluded.Contains(port)) return port; }
        throw new InvalidOperationException($"No free TCP port available near {preferred}");
    }

    public int FreeUdpPort() { using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); return ((IPEndPoint)u.Client.LocalEndPoint!).Port; }

    public (string User, string Password) LoopbackCredentials(string prefix, int passwordLength)
        => ($"{prefix}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}", new string(Enumerable.Range(0, passwordLength).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray()));

    public string NextTunInterfaceName() => "xftun" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
    public string Path(string constantName) => constantName switch { "HYSTERIA_PATH_DEFAULT" => bundle.Hysteria, "NAIVE_PATH_DEFAULT" => bundle.Naive, "SINGBOX_PROVIDER_FILE" => System.IO.Path.Combine(dataDirectory, "runtime", "singbox_nodes.json"), _ => throw new KeyNotFoundException(constantName) };
    /// Addresses remembered from a trusted answer, unchanged until the app restarts (a config that is already built must not change under a running session).
    public IReadOnlyList<string> CachedAddresses(string host) => dns?.CachedAddresses(host) ?? Array.Empty<string>();
}
