using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Runtime;
namespace Kvn.Services;

/// The gate of the app's own probes: WHEN and WHERE it may knock. The requirement is not to give the VPN servers away to the provider's equipment: a user works with one
/// server; a batch of simultaneous handshakes to different addresses, or an even rhythm of background requests, gives away the whole subscription. So: the connected
/// server is measured through its own connection; another server only on a button: a latency pass runs a few at once (random order, staggered starts, never two at once
/// to one host), a speed pass one at a time with a random pause between servers; every probe is journaled.
public sealed class ProbeGate
{
    public enum Kind { Sweep, User, Current, Candidate, Return }
    public sealed record Record(Kind Kind, string Target, DateTime At);
    /// The pause between servers of a speed pass or a path test: separate connections on the wire, not a fan.
    public static readonly (double Low, double High) SweepPauseSeconds = (10.0, 20.0);
    /// The pause between STARTS of a latency pass (owner 2026-12-19: «сделай пинг серверов параллельным», «быстрее»): up to `Parallel` checks run at once, but they
    /// never start in one instant; together with the random order and «never two at once to one host» the provider sees a few connections, not a volley.
    public static readonly (double Low, double High) StaggerSeconds = (0.15, 0.45);
    public static TimeSpan Stagger(Random? rng = null) { var (lo, hi) = StaggerSeconds; return TimeSpan.FromSeconds(lo + (rng ?? Random.Shared).NextDouble() * (hi - lo)); }
    readonly object _gate = new(); readonly Queue<Record> _journal = new(); const int JournalLimit = 512;
    /// One probe core at a time across the whole app (latency and speed): two measurements side by side are a volley on the wire and spoil each other's numbers.
    public SemaphoreSlim Turn { get; } = new(1, 1);

    /// Latency checks of one pass run side by side (`Parallel`). They share the turn: the first takes it, the last gives it back, and a
    /// speed test or a candidate check (which need the line to themselves) wait for all of them, exactly as they wait for a single probe.
    readonly SemaphoreSlim _sharedEntry = new(1, 1); readonly object _sharedLock = new(); int _shared;
    public async Task EnterSharedAsync(CancellationToken ct)
    {
        await _sharedEntry.WaitAsync(ct);
        try
        {
            lock (_sharedLock) { if (_shared > 0) { _shared++; return; } }
            await Turn.WaitAsync(ct);
            lock (_sharedLock) _shared++;
        }
        finally { _sharedEntry.Release(); }
    }
    public void LeaveShared() { lock (_sharedLock) { if (_shared > 0 && --_shared == 0) Turn.Release(); } }
    /// How many latency checks run at the same time (inside a tunnel and, since 0.9.55, outside it too): a temporary core is a process, and eight make a pass
    /// of a hundred servers a matter of a minute. Android runs the same number (ParallelProbePlan: measured on the Pixel, 4 gave about one server a second, 8 roughly doubles it).
    public const int Parallel = 8;
    /// Of those, how many may be NaiveProxy temporary cores: each is a whole Chromium process (naive.exe) plus a sing-box, and through a live tunnel all of them start
    /// at once (no stagger inside the tunnel). Owner's PC 2026-12-20 (0.9.56, 8 at once through a NaiveProxy tunnel): the first wave of 8 read 357-3070 ms (median 1572)
    /// and took 7.5-8.3 s each, the next two checks of the same pass read 175-180 ms in 2.8 s, the tunnel itself 164-176 ms all along: the client's own volley, not the servers.
    public const int HeavyParallel = 3;
    public static TimeSpan SweepPause(Random? rng = null) { var (lo, hi) = SweepPauseSeconds; return TimeSpan.FromSeconds(lo + (rng ?? Random.Shared).NextDouble() * (hi - lo)); }
    public void Record_(Kind kind, string target) { lock (_gate) { _journal.Enqueue(new Record(kind, target, DateTime.UtcNow)); while (_journal.Count > JournalLimit) _journal.Dequeue(); } }
    public IReadOnlyList<Record> Journal() { lock (_gate) return _journal.ToList(); }

    /// Automatic checks of OTHER servers (the smart replacement) are budgeted: no more than this many per sliding hour, on top of the cooldowns of the replacement itself.
    public const int CandidateProbesPerHour = 3;
    readonly Queue<double> _candidates = new();
    /// May another server be checked automatically now? Yes: recorded. `nowSeconds` is a monotonic clock.
    public bool TryCandidate(string target, double nowSeconds)
    {
        lock (_gate)
        {
            while (_candidates.Count > 0 && nowSeconds - _candidates.Peek() >= 3600.0) _candidates.Dequeue();
            if (_candidates.Count >= CandidateProbesPerHour) return false;
            _candidates.Enqueue(nowSeconds); _journal.Enqueue(new Record(Kind.Candidate, target ?? "", DateTime.UtcNow)); while (_journal.Count > JournalLimit) _journal.Dequeue(); return true;
        }
    }
}

public sealed record PingOutcome(string ServerId, ProbeResult Result);

/// Port of `network/ping_service.py`: a queue of measurements with deduplication. Identical servers (same address, port and connection settings) are measured by ONE
/// connection and all get the result (a subscription often repeats a server under different names); the order is random, not the list's; up to `ProbeGate.Parallel` at a
/// time, starts spread by a random stagger, never two at once to one host; a pass can be cancelled, the servers still in the queue are not touched.
public sealed class PingService(LatencyProbe probe, Func<(string Id, int Port)?> currentRoute, ProbeGate? gate = null, Func<TimeSpan>? pause = null, Func<int>? viaTunnelPort = null, Func<int>? viaSocksPort = null) : IDisposable
{
    sealed record Target(string Id, string Endpoint, PlanNode Node, int SessionPort);
    readonly ProbeGate _gate = gate ?? new(); readonly Func<TimeSpan> _pause = pause ?? (() => ProbeGate.Stagger());
    readonly Channel<Target> _queue = Channel.CreateUnbounded<Target>(); readonly object _lock = new(); readonly CancellationTokenSource _cts = new();
    readonly HashSet<string> _pending = new(); readonly Dictionary<string, List<string>> _waiters = new(); int _done, _total; Task? _worker;
    public ProbeGate Gate => _gate;
    public event Action<PingOutcome>? Measured;
    public event Action<int, int, bool>? Progress;   // done, total, finished
    public bool Busy { get { lock (_lock) return _pending.Count > 0; } }

    static string SettingsKey(StoredServer s)
    {
        var meaningful = new JsonObject(); foreach (var (k, v) in s.Outbound) if (k is not ("tag" or "remarks")) meaningful[k] = v?.DeepClone();
        return JsonSerializer.Serialize(new object[] { s.Link ?? "", meaningful });
    }

    /// Queue servers; returns how many were new.
    public int Request(IEnumerable<StoredServer> servers)
    {
        var fresh = new List<Target>(); var route = currentRoute();
        lock (_lock)
            foreach (var s in servers)
            {
                if (!_pending.Add(s.Id)) continue;
                fresh.Add(new Target(s.Id, $"{s.Server.Trim().ToLowerInvariant()}|{s.Port}|{SettingsKey(s)}", PlanNode.From(s.ToImported(), s.Id), route is { } r && r.Id == s.Id ? r.Port : 0));
            }
        if (fresh.Count == 0) return 0;
        var leaders = new List<Target>();
        lock (_lock)
            foreach (var t in fresh)
            {
                if (_waiters.TryGetValue(t.Endpoint, out var list)) list.Add(t.Id); else { _waiters[t.Endpoint] = new() { t.Id }; leaders.Add(t); }
            }
        foreach (var t in ProbeOrder.Spread(leaders, t => t.Endpoint.Split('|')[0])) _queue.Writer.TryWrite(t);   // random, and two servers of one entry never in a row
        lock (_lock) { _total += fresh.Count; }
        Progress?.Invoke(_done, _total, false);
        lock (_lock) _worker ??= Task.Run(() => RunAsync(_cts.Token));
        return fresh.Count;
    }

    /// Stop the pass: servers still in the queue are not measured. The one in progress finishes (not longer than its timeout) and reports as usual.
    public int Cancel()
    {
        int removed = 0;
        lock (_lock)
        {
            while (_queue.Reader.TryRead(out var leader)) if (_waiters.Remove(leader.Endpoint, out var ids)) foreach (var id in ids) { _pending.Remove(id); removed++; }
            _total -= removed;
        }
        if (removed > 0) { bool finished; lock (_lock) { finished = _pending.Count == 0; } Progress?.Invoke(_done, Math.Max(_total, _done), finished); if (finished) lock (_lock) _done = _total = 0; }
        return removed;
    }

    async Task RunAsync(CancellationToken ct)
    {
        var slots = new SemaphoreSlim(ProbeGate.Parallel); var running = new List<Task>(); var busyHosts = new Dictionary<string, Task>();
        try
        {
            bool first = true; var lastStart = DateTime.MinValue;   // when the last probe that really touches the provider's wire started
            while (await _queue.Reader.WaitToReadAsync(ct))
            {
                await slots.WaitAsync(ct);
                try
                {
                    // Outside a live tunnel the starts are spread by the stagger, counted from the last REAL start, so the operator never sees a volley; a server that a rule
                    // turns down without any connection, or a probe inside the tunnel (the provider sees only the tunnel), does not wait for it.
                    if (_queue.Reader.TryPeek(out var upcoming))
                    {
                        if (!first && !InsideTunnel(upcoming) && TouchesNetwork(upcoming)) { var wait = _pause() - (DateTime.UtcNow - lastStart); if (wait > TimeSpan.Zero) await Task.Delay(wait, ct); }
                        // Never two probes to one host at a time: a subscription repeats an entry under many names, and an entry limits connections per source address.
                        Task? sameHost; lock (busyHosts) busyHosts.TryGetValue(HostOf(upcoming), out sameHost);
                        if (sameHost is { IsCompleted: false }) await sameHost.WaitAsync(ct);
                    }
                }
                catch { slots.Release(); throw; }
                // The queue is read only after the waits: a cancel in between takes it back.
                if (!_queue.Reader.TryRead(out var target)) { slots.Release(); first = true; continue; }
                bool sweeping = !first || _queue.Reader.Count > 0; var inTunnel = InsideTunnel(target);
                _gate.Record_(target.SessionPort > 0 ? ProbeGate.Kind.Current : sweeping ? ProbeGate.Kind.Sweep : ProbeGate.Kind.User, target.Node.Server);
                if (!inTunnel && TouchesNetwork(target)) lastStart = DateTime.UtcNow;
                var host = HostOf(target);
                var task = Task.Run(async () => { try { await ProbeAndReportAsync(target, ct); } catch (OperationCanceledException) { } finally { slots.Release(); } }, CancellationToken.None);
                lock (busyHosts) busyHosts[host] = task;
                running.RemoveAll(t => t.IsCompleted); running.Add(task);
                first = _queue.Reader.Count == 0;   // a pass ended: the next request starts fresh, with no stagger
            }
        }
        catch (OperationCanceledException) { }
        finally { try { await Task.WhenAll(running); } catch { } }
    }

    static string HostOf(Target target) => target.Endpoint.Split('|')[0];

    readonly SemaphoreSlim _heavy = new(ProbeGate.HeavyParallel, ProbeGate.HeavyParallel);

    async Task ProbeAndReportAsync(Target target, CancellationToken ct)
    {
        ProbeResult result;
        var heavy = target.SessionPort <= 0 && target.Node.Core == ProtocolCore.Naive;   // a temporary naive.exe: at most `HeavyParallel` of them at a time
        if (heavy) await _heavy.WaitAsync(ct);
        try {
        await _gate.EnterSharedAsync(ct);   // latency checks share the turn; a speed test or a candidate check waits for the whole pass
        try
        {
            using var span = Kvn.Domain.Tracing.Timed("пинг", $"замер «{target.Node.Name}» ({(target.SessionPort > 0 ? "через соединение" : (viaTunnelPort?.Invoke() ?? 0) > 0 ? "временное ядро через туннель" : "своё временное ядро")})", detailMs: 100, slowMs: 8000);
            result = target.SessionPort > 0
                ? await TrySession(target.SessionPort, ct) ?? await probe.ProbeNodeAsync(target.Node, ct: ct)
                : await probe.ProbeNodeAsync(target.Node, ct: ct, viaPort: viaTunnelPort?.Invoke() ?? 0, viaSocksPort: viaSocksPort?.Invoke() ?? 0);   // another server while a tunnel is up: THROUGH the tunnel, when the person has that on
        }
        catch (Exception e) when (e is not OperationCanceledException) { result = new ProbeResult(ProbeResult.Unmeasured, Reason: "сбой замера: " + e.Message); }
        finally { _gate.LeaveShared(); }
        } finally { if (heavy) _heavy.Release(); }
        List<string> ids; lock (_lock) { _waiters.Remove(target.Endpoint, out var list); ids = list ?? new(); }
        foreach (var id in ids)
        {
            bool finished; lock (_lock) { if (!_pending.Remove(id)) continue; _done++; finished = _pending.Count == 0; }
            Measured?.Invoke(new PingOutcome(id, result)); Progress?.Invoke(_done, _total, finished);
            if (finished) lock (_lock) _done = _total = 0;
        }
    }

    /// The probe of this target is made from inside a live tunnel (the connected server's own connection, or a temporary core that dials THROUGH the tunnel): nothing of it reaches the provider's wire, so no pause is owed.
    /// A target that a rule turns down while the tunnel is up is answered at once without a connection, so it is simply counted as inside too.
    bool InsideTunnel(Target target) => target.SessionPort > 0 || (viaTunnelPort?.Invoke() ?? 0) > 0;

    /// Whether probing this target opens a connection (and so needs the pause before it): false when the probe is turned down by a rule first.
    bool TouchesNetwork(Target target) => target.SessionPort > 0 || ProbePolicy.Judge(target.Node, (viaTunnelPort?.Invoke() ?? 0) > 0, (viaSocksPort?.Invoke() ?? 0) > 0).Measurable;

    /// The connected server is measured through its own tunnel: the path is already proven, and a second core next to a running TUN could give a false "dead".
    static async Task<ProbeResult?> TrySession(int port, CancellationToken ct)
    {
        try { return new ProbeResult(ProbeResult.Ok, await LatencyProbe.WarmRttAsync(port, ct: ct)); }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException) { return null; }
    }

    public void Dispose() { _cts.Cancel(); lock (_lock) { _pending.Clear(); _waiters.Clear(); } }
}
