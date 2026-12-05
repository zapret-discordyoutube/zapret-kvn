using System.Diagnostics;
using Kvn.Cores;
using Kvn.Import;
using Xunit;
namespace Kvn.Tests;

/// The start check tells a slow line from a dead one (vpnbot/owner 2026-12-05 «everything should open»): the stock naive client answers the SOCKS CONNECT only after its server took the stream, so «accepted» proves the line alive even when the
/// site behind it is slow. Real naive.exe, real test key; the dead case is the same real key's config pointed at an address that answers nothing (nothing else changed).
public class NaiveStartStageTests
{
    static int FreePort() { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    static async Task<Socks5Probe.Staged> ProbeThrough(Func<NaiveKey, int, string, string, System.Text.Json.Nodes.JsonObject> config, TimeSpan timeout)
    {
        var key = NaiveKey.Parse(RealNaiveSlotFactAttribute.KeyText(0)); int port = FreePort(); string user = "u" + Guid.NewGuid().ToString("N")[..8], pass = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(Path.GetTempPath(), "kvn-naive-stage-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var cfg = Path.Combine(dir, "naive.json");
        File.WriteAllText(cfg, config(key, port, user, pass).ToJsonString());
        var exe = Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe");
        using var proc = Process.Start(new ProcessStartInfo(exe, $"\"{cfg}\"") { WorkingDirectory = RealCoreFactAttribute.CoreDir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
        try
        {
            var exited = proc.WaitForExitAsync().ContinueWith(_ => proc.ExitCode, TaskScheduler.Default); await Readiness.WaitTcpAsync("127.0.0.1", port, exited, TimeSpan.FromSeconds(15), "naive", CancellationToken.None);
            File.Delete(cfg);   // the key's secret lives on disk only while naive starts
            return await Socks5Probe.HttpsStagedAsync(port, user, pass, "www.google.com", "/generate_204", TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), CancellationToken.None);
        }
        finally { try { proc.Kill(true); } catch (InvalidOperationException) { } try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [RealNaiveSlotFact(needCore: true)]
    public async Task A_live_line_is_accepted_and_answers()
    {
        var staged = await ProbeThrough((k, port, u, p) => k.HelperConfig(port, u, p), TimeSpan.FromSeconds(6));
        Assert.True(staged.Error is null, staged.Error);
        Assert.True(staged.Accepted); Assert.InRange(staged.AcceptedMs, 0, 6000);
    }

    [RealNaiveSlotFact(needCore: true)]
    public async Task A_server_that_answers_nothing_is_never_accepted_so_the_short_window_still_applies()
    {
        var staged = await ProbeThrough((k, port, u, p) => { var c = k.HelperConfig(port, u, p); var proxy = new Uri(c["proxy"]!.ToString()); c["proxy"] = new UriBuilder(proxy) { Host = "10.255.255.1" }.Uri.ToString().TrimEnd('/'); return c; }, TimeSpan.FromSeconds(6));
        Assert.False(staged.Accepted); Assert.NotNull(staged.Error); Assert.Contains("no answer", staged.Error);
    }
}
