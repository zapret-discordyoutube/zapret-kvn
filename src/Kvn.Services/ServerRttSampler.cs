using System.Net;
using Kvn.Cores;
namespace Kvn.Services;

/// «До сервера»: the round trip from this computer to the connected server, read PASSIVELY from the Windows kernel's own statistics of the tunnel's live TCP connection (see `TcpRtt`). Nothing is sent: the number costs the network nothing and
/// cannot be told from the traffic that is there anyway (owner 2026-11-29: a probe right after connecting is a pattern a filter can learn). TCP protocols only; a UDP line (Hysteria, Amnezia) has no such number and the cell stays empty.
public sealed class ServerRttSampler : IDisposable
{
    public sealed record Target(string Id, string Host, int Port);
    public sealed record Sample(string Id, int? Ms, int Connections);

    /// The first read comes soon after the tunnel is up (its connection has only a few acknowledgements yet), then at an uneven pace: it is a local read, not a packet, but an even rhythm is still not worth having.
    public static readonly (double Low, double High) FirstDelaySeconds = (4, 7), PaceSeconds = (20, 40);
    /// A connection with fewer samples than this is too new to say anything.
    public const int MinSamples = 3;
    public static readonly TimeSpan SettleAfterEnable = TimeSpan.FromSeconds(2.5);

    readonly Func<Target?> _current; readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolve; readonly Action<Sample> _publish; readonly Action<string>? _note;
    readonly Func<IReadOnlyList<IPAddress>, int, IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)>> _connections;
    readonly Func<IPEndPoint, IPEndPoint, (int SmoothedMs, int MinMs, int Samples)?> _read; readonly Func<IPEndPoint, IPEndPoint, bool> _enable;
    CancellationTokenSource? _cts; bool _refusedNoted; string _addressesFor = ""; IReadOnlyList<IPAddress> _addresses = Array.Empty<IPAddress>();

    public ServerRttSampler(Func<Target?> current, Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve, Action<Sample> publish, Action<string>? note = null,
        Func<IReadOnlyList<IPAddress>, int, IReadOnlyList<(IPEndPoint, IPEndPoint)>>? connections = null, Func<IPEndPoint, IPEndPoint, (int, int, int)?>? read = null, Func<IPEndPoint, IPEndPoint, bool>? enable = null)
    {
        _current = current; _resolve = resolve; _publish = publish; _note = note;
        _connections = connections ?? ((addresses, port) => TcpRtt.ConnectionsTo(addresses, port));
        _read = read is null ? TcpRtt.Read : (l, r) => read(l, r); _enable = enable ?? TcpRtt.Enable;
    }

    /// What several live connections to one server say: the lowest smoothed round trip among those with enough samples (a busy connection carries queueing delay, an idle one the path itself). Null when none can tell yet.
    public static int? Pick(IEnumerable<(int SmoothedMs, int MinMs, int Samples)> reads)
    {
        int? best = null;
        foreach (var r in reads) if (r.Samples >= MinSamples && r.SmoothedMs >= 0 && (best is null || r.SmoothedMs < best)) best = r.SmoothedMs;
        return best;
    }

    /// A smoothed figure of 0 ms from a PUBLIC address is not an answer: the owner's real PC showed «0 мс» for a server whose connection the kernel later measured at 23 ms (min 12), the first read of a young connection taken before the estimator settled.
    /// The kernel counts whole milliseconds, so a real 0 exists only on the same machine or the home network (loopback, private ranges); there it stays, elsewhere the cell waits for the next read.
    public static bool Believable(IPAddress remote, (int SmoothedMs, int MinMs, int Samples) read)
    {
        if (read.SmoothedMs > 0) return true;
        var a = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote; if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (a.GetAddressBytes()[0] & 0xFE) == 0xFC;
        var b = a.GetAddressBytes(); return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// One read for the target: finds the tunnel's own connections to the server, switches the statistics on for the ones it has not seen (they fill from that moment), reads them.
    public async Task<Sample> SampleAsync(Target target, CancellationToken ct)
    {
        var key = target.Id + "|" + target.Host;
        if (_addressesFor != key || _addresses.Count == 0) { _addresses = IPAddress.TryParse(target.Host, out var literal) ? new[] { literal } : await _resolve(target.Host, ct); _addressesFor = key; }
        var found = _connections(_addresses, target.Port);
        if (found.Count == 0) { _addresses = Array.Empty<IPAddress>(); return new Sample(target.Id, null, 0); }   // the address may have changed (a name behind a rotating front): resolve again next time
        var reads = new List<(int, int, int)>(); var fresh = new List<(IPEndPoint Local, IPEndPoint Remote)>();
        foreach (var (local, remote) in found)
        {
            var row = _read(local, remote);
            if (row is null)
            {
                if (_enable(local, remote)) fresh.Add((local, remote));
                else if (!_refusedNoted) { _refusedNoted = true; _note?.Invoke("[rtt] «До сервера» не измерить: ядро Windows не включило статистику соединения (нужны права администратора)"); }
                continue;
            }
            if (Believable(remote.Address, row.Value)) reads.Add(row.Value);
        }
        if (reads.Count == 0 && fresh.Count > 0)
        {
            await Task.Delay(SettleAfterEnable, ct);   // the statistics fill from the moment they are on: a moment of the tunnel's own traffic, then the first figure, instead of waiting a whole pace
            foreach (var (local, remote) in fresh) if (_read(local, remote) is { } row && Believable(remote.Address, row)) reads.Add(row);
        }
        return new Sample(target.Id, Pick(reads), found.Count);
    }

    public void Start()
    {
        Stop(); var cts = _cts = new CancellationTokenSource(); _ = Task.Run(() => LoopAsync(cts.Token));
    }
    public void Stop() { try { _cts?.Cancel(); } catch (ObjectDisposedException) { } _cts = null; _addressesFor = ""; _addresses = Array.Empty<IPAddress>(); }
    public void Dispose() => Stop();

    async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Between(FirstDelaySeconds)), ct);
            while (!ct.IsCancellationRequested)
            {
                try { if (_current() is { } target) _publish(await SampleAsync(target, ct)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) { _note?.Invoke("[rtt] чтение «До сервера» не удалось: " + e.Message); }
                await Task.Delay(TimeSpan.FromSeconds(Between(PaceSeconds)), ct);
            }
        }
        catch (OperationCanceledException) { }
    }
    static double Between((double Low, double High) r) => r.Low + Random.Shared.NextDouble() * (r.High - r.Low);
}
