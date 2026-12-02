using System.Net;
using System.Net.Sockets;

namespace Kvn.Cores;

/// Local ports of the temporary cores of a check. Two defects of the old code showed on the owner's PC on 2026-12-02, when checks through a tunnel began to run four at a time:
/// 1. «find a free port, close it, start the core on it later» gave the SAME port to two checks started together (the second core could not bind, and its readiness test «something listens there» then saw the FIRST check's core and called itself ready);
/// 2. the readiness test connected with `ConnectAsync(...).Wait(500)`: Windows needs about two seconds to refuse a connection to a closed loopback port, so every poll abandoned a connect task that later failed with nobody watching
///    (a pile of «забытая задача завершилась ошибкой: SocketException» and the same number of automatic crash reports in one second, and 0.5 s lost on each poll).
public static class ProbePorts
{
    static readonly object Gate = new(); static readonly Dictionary<int, DateTime> Leased = new();
    /// How long a port stays reserved for the check that got it (a check lasts well under this: the core start and the measurement have their own limits).
    static readonly TimeSpan Hold = TimeSpan.FromMinutes(3);

    /// A free loopback port that no other check of this process holds right now.
    public static int Lease()
    {
        lock (Gate)
        {
            var now = DateTime.UtcNow; foreach (var old in Leased.Where(x => now - x.Value > Hold).Select(x => x.Key).ToList()) Leased.Remove(old);
            for (int attempt = 0; attempt < 200; attempt++)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
                if (Leased.TryAdd(port, now)) return port;
            }
        }
        throw new InvalidOperationException("не нашёл свободный локальный порт для временного ядра");
    }

    /// Does something accept connections on this loopback port? Never leaves a connect running after it answers.
    public static async Task<bool> IsOpenAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        using var client = new TcpClient(); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeout);
        try { await client.ConnectAsync(IPAddress.Loopback, port, limit.Token).ConfigureAwait(false); return true; }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { return false; }
    }
}
