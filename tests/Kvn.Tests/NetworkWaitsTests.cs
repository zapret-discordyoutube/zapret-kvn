using System.Net; using System.Net.Sockets; using System.Text.RegularExpressions;
using Kvn.Cores; using Xunit;
namespace Kvn.Tests;

/// A Stop press must never wait for a network step of the start (field journal 2026-12-04: «стоп: замок взят (6833 мс)» while a NaiveProxy start probed a server that stalled the TLS handshake, because the
/// handshake was the one step of the probe that ignored its token). The rule: every wait on the network in the app's code carries the caller's cancellation; this test keeps it so.
[Collection("Timed")]
public class NetworkWaitsTests
{
    static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "tests"))) return d.FullName;
        throw new DirectoryNotFoundException("the source tree is not above the test output");
    }

    [Fact]
    public void Every_tls_handshake_in_the_sources_can_be_cancelled()
    {
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(Path.Combine(Root(), "app"), "*.cs", SearchOption.AllDirectories)))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                foreach (Match m in Regex.Matches(lines[i], @"AuthenticateAsClientAsync\(([^;]*)\);"))
                    if (!m.Groups[1].Value.Contains("SslClientAuthenticationOptions") || !Regex.IsMatch(m.Groups[1].Value, @"\},\s*[\w.]+$")) bad.Add($"{Path.GetFileName(file)}:{i + 1}");
        }
        Assert.True(bad.Count == 0, "a TLS handshake without a cancellation token (use the options + token overload): " + string.Join(", ", bad));
    }

    /// A real loopback SOCKS5 relay that accepts the probe (method, credentials, CONNECT) and then never says a word of TLS: the probe must end in its own time limit, and at once on cancellation.
    [Fact]
    public async Task The_relay_probe_ends_on_time_and_on_cancel_when_the_tls_handshake_stalls()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var held = new List<TcpClient>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c; try { c = await listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                lock (held) held.Add(c);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var s = c.GetStream(); var buf = new byte[512];
                        await s.ReadAsync(buf.AsMemory(0, 3)); await s.WriteAsync(new byte[] { 5, 2 });
                        int n = await s.ReadAsync(buf); await s.WriteAsync(new byte[] { 1, 0 });
                        n = await s.ReadAsync(buf); await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
                        await s.ReadAsync(buf);   // the ClientHello arrives and is never answered
                    }
                    catch (Exception) { }
                });
            }
        });
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var timedOut = await Socks5Probe.HttpsAsync(port, "u", "p", "www.google.com", "/generate_204", TimeSpan.FromSeconds(2), CancellationToken.None);
            Assert.NotNull(timedOut); Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"the probe held {clock.Elapsed.TotalSeconds:0.0} s past its 2 s limit");

            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)); clock.Restart();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Socks5Probe.HttpsAsync(port, "u", "p", "www.google.com", "/generate_204", TimeSpan.FromSeconds(30), stop.Token));
            // cancelled at 0.4 s with a limit of its own of 30 s: the check tells the two apart, a loaded test PC once needed 2.2 s to get its turn (gate of 1.0.7)
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"a cancelled probe still took {clock.Elapsed.TotalSeconds:0.0} s");
        }
        finally { listener.Stop(); lock (held) foreach (var c in held) c.Dispose(); }
    }
}
