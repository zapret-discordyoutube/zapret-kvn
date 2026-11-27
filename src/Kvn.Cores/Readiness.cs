using System.Diagnostics;
using System.Net.Sockets;
namespace Kvn.Cores;

public sealed class CoreExitedException(string what, int exitCode) : Exception($"{what}: процесс завершился (код {exitCode}) до готовности") { public int ExitCode { get; } = exitCode; }
public sealed class ReadinessTimeoutException(string what, TimeSpan after) : Exception($"{what}: не подтвердил готовность за {after.TotalSeconds:0} с");

/// Readiness probes. Every probe races the owning process's exit, so a core that crashes while starting reports its real exit at once
/// instead of a timeout 15 seconds later; every wait honours the caller's cancellation token.
public static class Readiness
{
    public static async Task WaitTcpAsync(string host, int port, Task<int> exited, TimeSpan timeout, string what, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (exited.IsCompleted) throw new CoreExitedException(what, exited.Result);
            using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                attempt.CancelAfter(300);
                try { using var c = new TcpClient(); await c.ConnectAsync(host, port, attempt.Token); return; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (SocketException) { }
            }
            if (clock.Elapsed > timeout) throw new ReadinessTimeoutException(what, timeout);
            await Task.WhenAny(Task.Delay(60, ct), exited);
        }
    }

    /// The TUN adapter exists, is up and has an IPv4 address (sing-box reports "started" before Windows finishes configuring Wintun).
    public static async Task WaitTunUpAsync(string interfaceName, Task<int> exited, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (exited.IsCompleted) throw new CoreExitedException("sing-box (TUN)", exited.Result);
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == interfaceName);
            if (nic is { OperationalStatus: System.Net.NetworkInformation.OperationalStatus.Up } && nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork)) return;
            if (clock.Elapsed > timeout) throw new ReadinessTimeoutException($"TUN-адаптер {interfaceName}", timeout);
            await Task.WhenAny(Task.Delay(100, ct), exited);
        }
    }

    /// Released = absent or not Up. A killed sing-box leaves a down ghost of its Wintun adapter in the list for a long time (Python measured: waiting
    /// for it to vanish made every disconnect take the full timeout); the name is new for every start, so the ghost is harmless.
    public static bool TunIsUp(string interfaceName) => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == interfaceName && n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up);

    public static async Task<(bool Gone, long Ms)> WaitTunGoneAsync(string interfaceName, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (TunIsUp(interfaceName))
        {
            if (clock.Elapsed >= timeout) return (false, clock.ElapsedMilliseconds);
            await Task.Delay(150);
        }
        return (true, clock.ElapsedMilliseconds);
    }

    public static async Task WaitHttpOkAsync(string url, Task<int> exited, TimeSpan timeout, string what, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew(); using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (exited.IsCompleted) throw new CoreExitedException(what, exited.Result);
            try { using var r = await http.GetAsync(url, ct); if ((int)r.StatusCode is >= 200 and < 300) return; }
            catch (HttpRequestException) { } catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            if (clock.Elapsed > timeout) throw new ReadinessTimeoutException(what, timeout);
            await Task.WhenAny(Task.Delay(100, ct), exited);
        }
    }
}
