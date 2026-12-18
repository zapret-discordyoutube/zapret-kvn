using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Cores;
namespace Kvn.Services.Measurements;

public sealed record DiscoveryOptions(int Wanted = 3, int Parallel = 3, double JitterLowSeconds = 0.3, double JitterHighSeconds = 1.2)
{
    /// How long a FAILED check is trusted (a good answer is trusted for an hour): owner 2026-12-03, after a search that skipped every server for an hour found nothing while a manual try worked.
    public TimeSpan FailureRecheck { get; init; } = TimeSpan.FromMinutes(10);
}
public sealed record DiscoveryProgress(int Done, int Total, int Good, int Reused);
/// A server the search found working: its ping, whether the number is from the last hour (reused, nothing was sent) or measured now, and how steadily it has held connections.
public sealed record DiscoveryResult(StoredServer Server, int PingMs, bool Reused, MeasurementBook.StabilityInfo Stability);

/// «Найти рабочий»: a quiet search for servers that work FROM THIS PC (owner decisions 2026-11-30: direct from the PC and only on the button; one check per address; random order with pauses; at most three at once; stop after three good ones; a server measured within the hour is not asked again).
/// A check is a real request through the server's own core (`LatencyProbe`), so «works» means a page really came back, not that a port answered. Servers that held connections before and answered last time go first; the ones that failed last time go last.
public static class Discovery
{
    static string EndpointKey(StoredServer s)
    {
        var meaningful = new JsonObject(); foreach (var (k, v) in s.Outbound) if (k is not ("tag" or "remarks")) meaningful[k] = v?.DeepClone();
        return $"{s.Server.Trim().ToLowerInvariant()}|{s.Port}|{JsonSerializer.Serialize(new object[] { s.Link ?? "", meaningful })}";
    }

    public static async Task<IReadOnlyList<DiscoveryResult>> FindAsync(IReadOnlyList<StoredServer> servers, Func<StoredServer, CancellationToken, Task<ProbeResult>> probe, MeasurementBook book, DiscoveryOptions? options = null,
        IProgress<DiscoveryProgress>? progress = null, CancellationToken ct = default, Func<TimeSpan, CancellationToken, Task>? delay = null, Random? rng = null, Action<DiscoveryResult>? onFound = null)
    {
        var opt = options ?? new(); rng ??= Random.Shared; delay ??= (t, c) => Task.Delay(t, c);
        // one check per address: servers that are the same endpoint share the answer of the first of them
        var leaders = new List<StoredServer>(); var waiters = new Dictionary<string, List<StoredServer>>(); var keyOf = new Dictionary<string, string>();
        foreach (var s in servers) { var key = EndpointKey(s); keyOf[s.Id] = key; if (waiters.TryGetValue(key, out var list)) list.Add(s); else { waiters[key] = new() { s }; leaders.Add(s); } }
        var found = new List<DiscoveryResult>(); int done = 0, good = 0, reused = 0; object gate = new();
        // an hour limit: what was measured less than an hour ago is used as it is
        var toProbe = new List<StoredServer>();
        foreach (var s in leaders)
        {
            if (!book.DueAfter(s.Id, MeasureKind.Ping, opt.FailureRecheck) && book.Last(s.Id, MeasureKind.Ping) is { } last) { reused++; done++; if (last.Ok) { good++; var hit = new DiscoveryResult(s, (int)last.Value, true, book.Stability(s.Id)); found.Add(hit); onFound?.Invoke(hit); } }
            else toProbe.Add(s);
        }
        int total = leaders.Count; progress?.Report(new DiscoveryProgress(done, total, good, reused));
        // order: answered before (and held connections) first, never measured next, failed last time at the end; inside a tier random, and two servers of one entry never in a row
        int Tier(StoredServer s) { var hist = book.History(s.Id, MeasureKind.Ping); if (hist.Count == 0) return 1; return hist[^1].Ok ? 0 : 2; }
        var ordered = new List<StoredServer>(); foreach (var tier in toProbe.GroupBy(Tier).OrderBy(g => g.Key)) ordered.AddRange(ProbeOrder.Spread(tier, s => s.Server, rng));
        var running = new List<Task>(); int next = 0;
        bool Enough() { lock (gate) return good >= opt.Wanted; }
        async Task One(StoredServer s)
        {
            ProbeResult r; try { r = await probe(s, ct); } catch (OperationCanceledException) { throw; } catch (Exception e) { r = new ProbeResult(ProbeResult.NoAnswer, Reason: e.Message); }
            if (r.State == ProbeResult.Unmeasured) { lock (gate) done++; progress?.Report(new DiscoveryProgress(done, total, good, reused)); return; }   // not measurable (no core for it): not a verdict
            bool ok = r.State == ProbeResult.Ok && r.PingMs is > 0;
            foreach (var w in waiters[keyOf[s.Id]]) if (w.Id == s.Id || book.DueAfter(w.Id, MeasureKind.Ping, opt.FailureRecheck)) book.Add(w.Id, MeasureKind.Ping, ok ? r.PingMs!.Value : 0, ok, "direct", ok ? "" : r.Reason);
            DiscoveryResult? hit = null; lock (gate) { done++; if (ok) { good++; hit = new DiscoveryResult(s, r.PingMs!.Value, false, book.Stability(s.Id)); found.Add(hit); } }
            if (hit is not null) onFound?.Invoke(hit);   // shown at once: a search stopped half-way still shows what it found (field report 2026-12-18: «останавливаешь поиск — никакого списка»)
            progress?.Report(new DiscoveryProgress(done, total, good, reused));
        }
        try
        {
            while ((next < ordered.Count && !Enough()) || running.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                while (next < ordered.Count && running.Count < opt.Parallel && !Enough())
                {
                    var s = ordered[next++]; await delay(TimeSpan.FromSeconds(opt.JitterLowSeconds + rng.NextDouble() * (opt.JitterHighSeconds - opt.JitterLowSeconds)), ct);   // not a volley: a pause before every start
                    if (Enough()) break; running.Add(One(s));
                }
                if (running.Count == 0) break;
                var finished = await Task.WhenAny(running); running.Remove(finished); await finished;
            }
        }
        finally { try { await Task.WhenAll(running.Select(async t => { try { await t; } catch (Exception) { } })); } catch (Exception) { } }   // awaiting each one OBSERVES its failure: a ContinueWith that ignores the task left it for the finalizer, which the app reports as a crash
        // the best first: a server that dies within minutes goes last, then by ping
        lock (gate) return found.OrderBy(f => f.Stability.Kind == "bad" ? 1 : 0).ThenBy(f => f.PingMs).ToList();
    }
}
