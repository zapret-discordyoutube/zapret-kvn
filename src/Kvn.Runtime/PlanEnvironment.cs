namespace Kvn.Runtime;

/// Everything the planner takes from the machine: free ports, loopback credentials, the TUN adapter name, helper paths. Injected so that the planner
/// is a pure function of its inputs: production binds real sockets and uses real randomness, tests use the deterministic environment that
/// the Python golden run used (same calls in the same order give the same values).
public interface IPlanEnvironment
{
    /// First candidate (preferred, then the range) that is not excluded and is free; throws InvalidOperationException when none is.
    int FindFreePort(int preferred, IEnumerable<int>? portRange = null, ISet<int>? excluded = null, bool allowEphemeralFallback = false);
    bool IsLocalPortFree(string listen, int port);
    int FreeUdpPort();
    (string User, string Password) LoopbackCredentials(string prefix, int passwordLength);
    string NextTunInterfaceName();
    SpeedTestPaths SpeedTest { get; }
    /// The local SOCKS5 (mixed) and HTTP ports the person wants (Settings); the defaults are the historic 1390 and 1391. If one is busy the planner moves both on by 2.
    (int Socks, int Http) RequestedProxyPorts => (Kvn.Runtime.SingboxContracts.DefaultSocksPort, Kvn.Runtime.SingboxContracts.DefaultHttpPort);
    /// Optional login and password of the user-facing local proxy ports (Settings; owner 2026-12-02). None (the default) leaves the plan exactly as before. With one, the SOCKS5/HTTP inbounds of those ports require it and the
    /// planner adds two loopback inbounds of its own (no login, ephemeral ports) for the app's own checks, so no internal consumer needs the password.
    (string User, string Password)? LocalProxyAuth => null;
    /// With a password on the local ports: refuse UDP on the SOCKS5 port of the Settings unless the person allowed it (owner 2026-12-02). Ignored without a password.
    bool LocalProxyBlocksUdp => false;
    /// Phones that use this PC's VPN (owner 2026-12-17): the logins of a SOCKS5 inbound of their own on all addresses (`lan-phones-in`). Empty (the default) leaves the plan exactly as before.
    IReadOnlyList<(string User, string Password)> PhoneLogins => Array.Empty<(string, string)>();
    /// The port the phones were given in their QR codes; the planner keeps it while it is free.
    int RequestedPhonesPort => 1392;
    /// The one login of every other device that uses this PC's VPN (owner 2026-12-21, the page «Устройства»: iPhone, another computer): an inbound of its own on all addresses that speaks HTTP and SOCKS5 on one port (`lan-devices-in`). None (the default) leaves the plan as before.
    (string User, string Password)? DeviceLogin => null;
    int RequestedDevicesPort => 1393;
    /// The ports without a password that listen on all addresses answer only private source addresses (a rule of the core, first in the route), whatever the Windows firewall was told. The recorded plans of the old app have no such rule, so the default is off.
    bool GuardOpenPorts => false;
    /// A resolved path of an app-owned file by its constant name in the Python app (`HYSTERIA_PATH_DEFAULT`, ...).
    string Path(string constantName);
    /// Addresses remembered after a trusted DoH answer for a server name (`network/bootstrap_dns.cached_addresses`).
    IReadOnlyList<string> CachedAddresses(string host);
}

public sealed record SpeedTestPaths(string Xray, string Hysteria, string SingBox);
public sealed record ProxyPortSelection(int RequestedSocksPort, int RequestedHttpPort, int SocksPort, int HttpPort, int InternalSocksPort = 0, int InternalHttpPort = 0, int PhonesPort = 0, int DevicesPort = 0);

/// The call-order-based environment of the golden run (tools/golden_plans.py `Det`); also records the allocation calls so a test can
/// prove that the C# planner asks for the same things in the same order.
public sealed class DeterministicEnvironment(SpeedTestPaths speedTest, IReadOnlyDictionary<string, string>? paths = null) : IPlanEnvironment
{
    public List<(int Preferred, int Chosen)> TcpCalls { get; } = new();
    public int UdpCount { get; private set; }
    public int CredentialCount { get; private set; }
    public int TunCount { get; private set; }
    public SpeedTestPaths SpeedTest { get; } = speedTest;
    public (int Socks, int Http) RequestedProxyPorts { get; set; } = (SingboxContracts.DefaultSocksPort, SingboxContracts.DefaultHttpPort);
    public string Path(string constantName) => paths != null && paths.TryGetValue(constantName, out var p) ? p : throw new KeyNotFoundException(constantName);

    public int FindFreePort(int preferred, IEnumerable<int>? portRange = null, ISet<int>? excluded = null, bool allowEphemeralFallback = false)
    {
        excluded ??= new HashSet<int>();
        var candidates = new List<int>(); if (preferred > 0) candidates.Add(preferred);
        foreach (var p in portRange ?? Enumerable.Range(preferred, 100)) if (p != preferred) candidates.Add(p);
        foreach (var p in candidates) if (p > 0 && !excluded.Contains(p)) { TcpCalls.Add((preferred, p)); return p; }
        throw new InvalidOperationException("no port");
    }
    public IReadOnlyList<string> CachedAddresses(string host) => Array.Empty<string>();
    public bool IsLocalPortFree(string listen, int port) => true;
    public int FreeUdpPort() => 40000 + ++UdpCount;
    public (string User, string Password) LoopbackCredentials(string prefix, int passwordLength)
    {
        CredentialCount++; var pw = ($"{prefix}-pass-{CredentialCount}" + new string('x', passwordLength));
        return ($"{prefix}-user-{CredentialCount}", pw[..Math.Min(passwordLength, pw.Length)]);
    }
    public string NextTunInterfaceName() { TunCount++; return $"xftun{TunCount:x6}"; }
}
