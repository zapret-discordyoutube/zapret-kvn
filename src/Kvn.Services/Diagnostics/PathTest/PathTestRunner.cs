namespace Kvn.Services.Diagnostics.PathTest;

public sealed record PathTestOutcomes(IReadOnlyList<PathTargetResult> Results, IReadOnlyList<PathHostVerdict> Verdicts, bool Cancelled);

/// The pass: for every host one DNS, then rounds; in a round TCP, the platform TLS and the real client run side by side.
///
/// The gate rule of the app's probes (`ProbeGate`: do not give the subscription away to the provider's equipment): by a button — ONE server; the servers of one pass go ONE BY ONE with a random pause of
/// `ProbeGate.SweepPauseSeconds` (10–20 s) between them, the pass can be cancelled, every probe is written in the gate journal and holds the app's single probe turn. Only the three steps of one round to the same server run side by side.
///
/// A plainly healthy host (the first `EarlyStopRounds` rounds all clean) ends early. An unclean host ALWAYS gets all rounds: twelve attempts tell an overloaded front («3 of 12») from a fixed rule («0 of 12»).
/// The steps are injected, so the whole pass is tested without a network; in the app they are the real clients (owner rule).
public sealed class PathTestRunner(
    Func<PathTarget, CancellationToken, Task<PathAttempt>> dns, Func<PathTarget, CancellationToken, Task<PathAttempt>> tcp,
    Func<PathTarget, CancellationToken, Task<PathAttempt>> platformTls, Func<PathTarget, CancellationToken, Task<PathAttempt>> realClient,
    ProbeGate? gate = null, int attempts = PathTestRunner.Attempts, TimeSpan? spacing = null, Func<TimeSpan>? hostPause = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const int Attempts = 12, EarlyStopRounds = 4;
    public static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1.5);
    readonly ProbeGate _gate = gate ?? new(); readonly TimeSpan _spacing = spacing ?? Spacing; readonly Func<TimeSpan> _hostPause = hostPause ?? (() => ProbeGate.SweepPause());
    readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((t, c) => Task.Delay(t, c));

    public async Task<PathTestOutcomes> RunAsync(IReadOnlyList<PathTarget> targets, Action<int, int>? progress, CancellationToken ct)
    {
        var ordered = targets.OrderBy(t => !t.Control).ToList(); int servers = ordered.Count(t => !t.Control), probed = 0; var results = new List<PathTargetResult>(); bool cancelled = false;
        try
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                ct.ThrowIfCancellationRequested(); var target = ordered[i];
                if (!target.Control)
                {
                    if (probed > 0) await _delay(_hostPause(), ct);   // between the servers of one pass: a random pause that a cancel interrupts
                    probed++;
                }
                // One probe core at a time across the app (a ping sweep or a speed test waits its turn); the journal says who knocked where: one server by a button = User, several in a row = Sweep.
                await _gate.Turn.WaitAsync(ct);
                try
                {
                    _gate.Record_(servers > 1 && !target.Control ? ProbeGate.Kind.Sweep : ProbeGate.Kind.User, target.Host);
                    var (result, stopped) = await RunHostAsync(target, ct); results.Add(result);   // a host cut off by a cancel keeps what it measured
                    if (stopped) { cancelled = true; break; }
                }
                finally { _gate.Turn.Release(); }
                progress?.Invoke(i + 1, ordered.Count);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }
        var control = results.FirstOrDefault(r => r.Target.Control);
        return new PathTestOutcomes(results, results.Select(r => PathTestVerdicts.Judge(r, ReferenceEquals(r, control) ? null : control)).ToList(), cancelled);
    }

    async Task<(PathTargetResult Result, bool Cancelled)> RunHostAsync(PathTarget target, CancellationToken ct)
    {
        var collected = new List<PathAttempt>();
        try
        {
            var lookup = await dns(target, ct); collected.Add(lookup);
            if (!lookup.Outcome.Answered()) return (new PathTargetResult(target, collected), false);
            int clean = 0;
            for (int round = 1; round <= attempts; round++)
            {
                ct.ThrowIfCancellationRequested();
                var t = tcp(target, ct); var p = platformTls(target, ct); var r = realClient(target, ct);
                await Task.WhenAll(t, p, r); var (tcpA, tlsA, realA) = (t.Result, p.Result, r.Result); collected.AddRange(new[] { tcpA, tlsA, realA });
                bool Ok(PathAttempt a) => a.Outcome.Answered() || a.Outcome == PathOutcome.NotRun;
                clean = tcpA.Outcome.Answered() && Ok(tlsA) && Ok(realA) ? clean + 1 : 0;
                if (clean >= EarlyStopRounds && round == clean) break;
                if (round < attempts) await _delay(_spacing, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (new PathTargetResult(target, collected), true); }
        return (new PathTargetResult(target, collected), false);
    }
}
