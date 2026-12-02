using System.Net;
using System.Net.Sockets;

namespace Kvn.Cores;

/// Local ports of the temporary cores of a check. HARDENING, not a proven fix: on 2026-12-02 the owner's PC showed «временное ядро не запустилось» for two lines of one entry while checks through a tunnel ran four at a time, and a burst of
/// «забытая задача завершилась ошибкой: SocketException». Two explanations were tried and BOTH were measured on win10 and NOT confirmed: the old «bind port 0, close, use later» gave no duplicate port (0 of 30 rounds of four, 0 of 400 at once), and the old
/// `ConnectAsync(...).Wait(500)` poll left no unobserved failure there either. What is kept is cheap and harmless: a port is reserved for the check that got it, and a connect that times out is cancelled instead of abandoned. The real cause is still open.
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
