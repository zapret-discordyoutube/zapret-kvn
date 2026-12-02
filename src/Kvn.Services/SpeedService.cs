using Kvn.Cores;
using Kvn.Runtime;
namespace Kvn.Services;

public sealed record SpeedOutcome(string ServerId, ProbeResult Result);

/// The speed test of the servers (port of the manual run of `SpeedTestWorker`): one server at a time through ITS OWN temporary core, in random order, with the gate's pause (10-20 s) between servers: a series of bulk
/// downloads, one per address of the list and without a break, is the most visible trace a test can leave. A server that cannot be measured through a core (Naive, AmneziaWG, WireGuard endpoints) is skipped with the reason.
/// In TUN mode the temporary core is a copy of the binary under its own name, which the plan of the tunnel routes directly, so the test measures the server and not the tunnel's own loop.
public sealed class SpeedService(LatencyProbe probe, ProbeGate? gate = null, Func<TimeSpan>? pause = null, bool checkServices = true) : IDisposable
{
    readonly ProbeGate _gate = gate ?? new(); readonly Func<TimeSpan> _pause = pause ?? (() => ProbeGate.SweepPause());
    CancellationTokenSource? _cts; readonly object _lock = new();
    public event Action<SpeedOutcome>? Measured;
    /// A server could not be measured by a core: the reason (shown once at the end of the pass, not one popup per server).
    public event Action<string, string>? Skipped;
    /// Progress of one server, 0..100.
    public event Action<string, int>? Percent;
    public event Action<int, int, bool>? Progress;   // done, total, finished
    public bool Busy { get { lock (_lock) return _cts is not null; } }

    /// Start a pass over `servers` (id, node, country code). Returns false when a pass already runs.
    public bool Start(IEnumerable<(string Id, PlanNode Node, string Country)> servers)
    {
        var list = servers.OrderBy(_ => Random.Shared.Next()).ToList(); if (list.Count == 0) return false;
        CancellationTokenSource cts; lock (_lock) { if (_cts is not null) return false; cts = _cts = new CancellationTokenSource(); }
        _ = Task.Run(() => RunAsync(list, cts.Token));
        return true;
    }

    public void Cancel() { lock (_lock) _cts?.Cancel(); }

    async Task RunAsync(List<(string Id, PlanNode Node, string Country)> list, CancellationToken ct)
    {
        int done = 0, total = list.Count; bool measuredAny = false; Progress?.Invoke(0, total, false);
        try
        {
            foreach (var (id, node, country) in list)
            {
                if (ct.IsCancellationRequested) break;
                var reason = LatencyProbe.UnmeasurableReason(node);
                if (reason.Length > 0) { done++; Skipped?.Invoke(id, reason); Progress?.Invoke(done, total, false); continue; }
                if (measuredAny) await Task.Delay(_pause(), ct);   // a pause between servers: separate connections on the wire, not a volley
                measuredAny = true; _gate.Record_(ProbeGate.Kind.Sweep, node.Server); Percent?.Invoke(id, 0);
                ProbeResult result;
                await _gate.Turn.WaitAsync(ct);
                try { result = await probe.SpeedNodeAsync(node, country, p => Percent?.Invoke(id, p), checkServices, ct); }
                catch (Exception e) when (e is not OperationCanceledException) { result = new ProbeResult(ProbeResult.Unmeasured, Reason: "сбой замера: " + e.Message); }
                finally { _gate.Turn.Release(); }
                if (ct.IsCancellationRequested) break;
                done++; Percent?.Invoke(id, 100); Measured?.Invoke(new SpeedOutcome(id, result)); Progress?.Invoke(done, total, false);
            }
        }
        catch (OperationCanceledException) { }
        finally { lock (_lock) { _cts?.Dispose(); _cts = null; } Progress?.Invoke(done, total, true); }
    }

    public void Dispose() { Cancel(); }
}
