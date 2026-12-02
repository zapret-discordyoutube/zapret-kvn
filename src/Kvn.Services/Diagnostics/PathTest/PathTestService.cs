using Kvn.Cores;
namespace Kvn.Services.Diagnostics.PathTest;

public sealed record PathTestResult(string Text, string Jsonl, string TextPath, bool Cancelled, int Servers, IReadOnlyList<PathHostVerdict> Verdicts);

/// «Проверить соединение» for the app: saved servers -> the pass -> ONE log on disk (and in the diagnostics archive). The same log text goes to the person who helps (text and JSONL, `path-test` folder of the data).
///
/// Uses the app's real client code only: `naive.exe` of the core bundle for the real-client step, the platform stacks for DNS, TCP and the TLS control. See `.memory/path-test-module-design.md`.
public sealed class PathTestService(string directory, string? naiveExecutable, string appVersion, ProbeGate gate, JobObject job, Func<bool> vpnActive, Func<string> networkType, Func<TimeSpan>? hostPause = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const string LastText = "last.txt", LastJsonl = "last.jsonl", ArchiveFolder = "path-test";
    static readonly string[] Notes =
    {
        "tcp leg: the running client may pin the server address (trusted DoH, host-resolver-rules); here naive resolves the name itself. TLS, and with it the fingerprint, is naive's in both.",
        "only naive servers have the real-client step in this release; other protocols get DNS and TCP only.",
    };
    /// The physical network the PC uses now (not a tunnel): wifi, ethernet, cellular (a mobile modem) or other. The first working adapter with a gateway.
    public static string DetectNetworkType()
    {
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || n.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                if (!n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any))) continue;
                return n.NetworkInterfaceType switch
                {
                    System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 => "wifi", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet or System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet => "ethernet",
                    System.Net.NetworkInformation.NetworkInterfaceType.Wwanpp or System.Net.NetworkInformation.NetworkInterfaceType.Wwanpp2 => "cellular", _ => "other",
                };
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        return "none";
    }

    readonly SemaphoreSlim _one = new(1, 1);
    public string Directory { get; } = directory;
    public bool Busy => _one.CurrentCount == 0;

    /// The last full log as entries of the diagnostics archive (empty when no pass has run yet).
    public IReadOnlyList<(string Name, byte[] Bytes)> LastEntries()
    {
        var entries = new List<(string, byte[])>();
        foreach (var name in new[] { LastText, LastJsonl }) { var path = Path.Combine(Directory, name); if (File.Exists(path)) entries.Add(($"{ArchiveFolder}/{name}", File.ReadAllBytes(path))); }
        return entries;
    }

    /// `includeHostNames`: the owner's explicit tick for THIS run (real names instead of masks). `allServers`: the explicit tick for all saved servers (one at a time, a 10–20 s pause). `progress`: finished hosts over all hosts.
    public async Task<PathTestResult> RunAsync(IEnumerable<StoredServer> servers, string? selectedId, bool includeHostNames, bool allServers, Action<int, int>? progress, CancellationToken ct)
    {
        if (!await _one.WaitAsync(0, CancellationToken.None)) throw new InvalidOperationException("Проверка уже идёт.");
        try
        {
            var targets = PathTestTargets.From(servers, selectedId, allServers);
            var probe = new NaiveClientProbe(naiveExecutable, job, runtimeDirectory: Path.Combine(Directory, "run"));
            bool InScope(PathTarget t) => t.Kind is "naive" or "control";
            PathAttempt Skipped(PathStep step) => new(step, PathOutcome.NotRun, 0, "protocol_not_covered", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
            double started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            var runner = new PathTestRunner(
                dns: (t, c) => PathTestSteps.DnsAsync(t.Host, c),
                tcp: (t, c) => PathTestSteps.TcpAsync(t.Host, t.Port, c),
                // For other protocols a TLS handshake with the server's own name proves nothing (REALITY and others answer differently): honestly «not run».
                platformTls: (t, c) => InScope(t) ? PathTestSteps.PlatformTlsAsync(t.Host, t.Port, c) : Task.FromResult(Skipped(PathStep.PlatformTls)),
                // The control host is judged by the platform stack: it is not a naive server.
                realClient: async (t, c) => t.Control ? (await PathTestSteps.PlatformTlsAsync(t.Host, t.Port, c)) with { Step = PathStep.RealClient } : !InScope(t) ? Skipped(PathStep.RealClient) : await probe.AttemptAsync(t, c),
                gate: gate, hostPause: hostPause, delay: delay);
            var outcome = await runner.RunAsync(targets, progress, ct);
            bool vpn = vpnActive();
            var env = new PathEnvironment("Zapret KVN", appVersion, started, TimeZoneInfo.Local.Id, networkType(), vpn, naiveExecutable is not null && File.Exists(naiveExecutable) ? "naive.exe" : "missing",
                Notes.Concat(new[] { allServers ? "all saved servers, one at a time with a 10-20 s pause between them" : "one server: the selected server" })
                    .Concat(vpn ? new[] { "the VPN was active: the test traffic may have taken the VPN path; switch it off for a clean network measurement." } : Array.Empty<string>()).ToList());
            var text = PathTestLog.RenderText(env, outcome.Results, outcome.Verdicts, includeHostNames, outcome.Cancelled);
            var jsonl = string.Join("\n", PathTestLog.RenderJsonLines(env, outcome.Results, outcome.Verdicts, includeHostNames));
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(Path.Combine(Directory, LastText), text, new System.Text.UTF8Encoding(false)); File.WriteAllText(Path.Combine(Directory, LastJsonl), jsonl, new System.Text.UTF8Encoding(false));
            return new PathTestResult(text, jsonl, Path.Combine(Directory, LastText), outcome.Cancelled, targets.Count(t => !t.Control), outcome.Verdicts);
        }
        finally { _one.Release(); }
    }
}
