namespace Kvn.Services;

/// The user's switches that govern what the app does by itself.
/// What the person switched on and how he tuned it (Settings → «Автоматика»): the main switches, and for each automatic way of leaving a server its own switch and numbers. The defaults are the values the app always had.
/// `FastLeave`: a line that was just connected (within `FreshWindowSeconds`) and gives no answer through the tunnel within `FreshAnswerSeconds` is left at once, at most `MaxLinesPerClick` lines per click. `DeadLinkSeconds`: how long a settled line must be silent. `StartFallback`: a line that does not come up is left for the next one (the naive and amnezia waits are `NaiveStartSeconds` and `AmneziaStartSeconds`).
public sealed record SupervisorSettings(bool AutoReconnect = true, bool ReconnectOnNetworkChange = true, bool AutoSwitch = true, int CooldownSeconds = 60,
    bool FastLeave = true, int FreshAnswerSeconds = 5, int FreshWindowSeconds = 60, int MaxLinesPerClick = 3, int DeadLinkSeconds = 15, bool StartFallback = true, int NaiveStartSeconds = 5, int AmneziaStartSeconds = 8);

/// What is known about a server's health (filled by the ping service; null = not measured).
public sealed record ServerHealth(double? PingMs, bool? Alive, double? SpeedMbps);

/// Everything the app does BY ITSELF with a connection once the user asked for one: a core that died is started again, a network change restarts
/// the tunnel, a server that is dead (not slow) is replaced by the next one. Port of the policy of `auto_switch_service.py` and
/// `controller._on_network_changed`. All connects of the app go through here, so "the user wants a connection" is known in one place.
public sealed class ConnectionSupervisor : IDisposable
{
    /// Traffic below this rate counts as "no payload flowing" for the dead-link check.
    public const double IdleBps = 1024.0;
    public static readonly TimeSpan Warmup = TimeSpan.FromSeconds(20), UdpWarmup = TimeSpan.FromSeconds(45), DeadLink = TimeSpan.FromSeconds(15);
    static readonly HashSet<string> UdpTypes = new() { "hysteria", "hysteria2", "tuic", "wireguard" };

    readonly ConnectionService _conn; readonly Library _lib; readonly Func<SupervisorSettings> _settings; readonly Func<string, ServerHealth?> _health;
    readonly SemaphoreSlim _busy = new(1, 1); readonly CancellationTokenSource _cts = new();
    bool _desired, _manualHold, _exhausted, _retryOnNetwork; int _attempts; DateTime _lastSwitch = DateTime.MinValue, _warmupUntil = DateTime.MinValue; DateTime? _linkDownSince; double _downBps;
    string _fingerprint = ""; TunnelMode _mode; StoredServer? _lastTarget;
    /// What failed lately (out of the candidate list for 1, 5, then 10 minutes) and the fresh window of the line just connected (owner 2026-11-29, a port of the Python 0.8.143/0.8.144 fast failover).
    readonly LineBook _book = new(); DateTime _freshFrom = DateTime.MinValue, _freshUntil = DateTime.MinValue; int _freshLeaves;
    public LineBook Book => _book;
    /// The probe period of a fresh line (the check is looked at often during its first minute); tests shorten it.
    public TimeSpan FreshProbeEvery { get; set; } = TimeSpan.FromSeconds(1.5);
    /// Timings of the loops; tests shorten them.
    public TimeSpan NetworkPoll { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan ProbeHealthy { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ProbeFailing { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan SameServerDelay { get; set; } = TimeSpan.FromSeconds(2);

    public event Action<string>? Log;
    /// The app switched to another server by itself: (the new server, why).
    public event Action<StoredServer, string>? Switched;
    /// The app gave up (nothing left to try): tell the user.
    public event Action<string>? GaveUp;

    public ConnectionSupervisor(ConnectionService conn, Library lib, Func<SupervisorSettings> settings, Func<string, ServerHealth?>? health = null)
    {
        _conn = conn; _lib = lib; _settings = settings; _health = health ?? (_ => null);
        _conn.Dropped += OnDropped; _conn.Traffic += t => _downBps = t.DownBps; _conn.ShortStart = ShortStartWanted; _conn.ShortWaits = () => { var w = _settings(); return (TimeSpan.FromSeconds(Math.Clamp(w.NaiveStartSeconds, 2, 30)), TimeSpan.FromSeconds(Math.Clamp(w.AmneziaStartSeconds, 3, 40))); };
        _ = Task.Run(() => ProbeLoopAsync(_cts.Token)); _ = Task.Run(() => NetworkLoopAsync(_cts.Token));
    }

    public bool Desired => _desired;
    public bool Exhausted => _exhausted;

    /// The user asks for a connection. A manual choice resets the switching cycle and pins the server: automatic replacement of a dead server is off
    /// until the user switches the automatic switching off and on again (a server the user chose is not replaced behind their back).
    /// A connect that fails because of THE LINE (a core that does not come up, a name that does not resolve) goes on with another line of another entry, at most three lines for one click (the same limit as Android):
    /// the failed line is out for 1, 5, then 10 minutes. A failure that is not the line's (no cores found, the strict family unavailable, Zapret missing) is not retried.
    // Every entrance runs on the thread pool (owner 2026-12-05, «move everything out of the GUI into a separate thread»): the window thread only starts the work. Before, the continuation after the connect ran on
    // the window thread and read the network adapters there (`NetworkFingerprint.Current`): 270-430 ms on the owner's PC with 14 adapters, a 0.4-0.7 s freeze right after every «Подключено».
    public Task ConnectAsync(StoredServer server, TunnelMode mode, bool manual = true, CancellationToken ct = default) => Task.Run(() => ConnectCoreAsync(server, mode, manual, ct));
    async Task ConnectCoreAsync(StoredServer server, TunnelMode mode, bool manual, CancellationToken ct)
    {
        try
        {
            for (int lines = 1; ; lines++)
            {
                _startLine = lines;
                for (int local = 0; ; local++)
                {
                    try { await ConnectOnceAsync(server, mode, manual, ct); return; }
                    // a core that could not bind a LOCAL port (the Clash API, a proxy port) is not the line's failure: the same line is tried again with that port avoided, the server is neither shelved nor left (tester 2026-12-02)
                    catch (Kvn.Cores.SessionException busy) when (busy.Kind == Kvn.Cores.LocalPortFailure.Kind && local < LocalPortRetries && !ct.IsCancellationRequested)
                    {
                        if (busy.Data["port"] is int port) _conn.AvoidPort(port);
                        Log?.Invoke($"[local-port] {busy.Message}: повторяю с другим портом ({local + 1} из {LocalPortRetries}), сервер «{server.Name}» тут ни при чём");
                        await Task.Delay(700, ct); continue;
                    }
                    catch (Exception e) when (e is not OperationCanceledException && StartFallbackPossible(e, lines))
                    {
                        await RefreshAfterFailureAsync(server, ct);
                        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList();
                        var next = PickNext(servers, server.Id, _health, _book); if (next is null) throw;
                        var pause = _book.NoteFailure(server.Id, DateTime.UtcNow);
                        Log?.Invoke($"[start-fallback] {server.Name}: {e.Message} — вне очереди на {pause.TotalMinutes:0} мин, подключаюсь к {next.Name} (линия {lines + 1} из {LineFailover.StartFallbackLines})");
                        Switched?.Invoke(next, "сервер не поднимается"); _lib.Select(next.Id); server = next; manual = false;
                        break;
                    }
                }
            }
        }
        finally { _startLine = LineFailover.StartFallbackLines; }   // any other connect (a restart of the same line, a network change) keeps the full wait
    }

    /// A failed line's subscription is fetched again before the next line is picked (vpnbot coordinator 2026-12-03: apps kept dialling lines the service had deleted since their last fetch, 11 fails and 0 successes): lines the fresh
    /// fetch no longer lists leave the list at once (the library's reconcile removes them), so they are never dialled again. At most once per subscription per `RefreshOnFailureEvery`, and skipped when it was fetched that recently anyway.
    /// The switch waits for it at most `RefreshOnFailureWait` (fast failover stays fast; owner 2026-11-29): the fetch goes on in the background and its removals still apply.
    public static readonly TimeSpan RefreshOnFailureEvery = TimeSpan.FromMinutes(10), RefreshOnFailureWait = TimeSpan.FromSeconds(3);
    readonly Dictionary<string, DateTime> _refreshedOnFailure = new();

    async Task RefreshAfterFailureAsync(StoredServer failed, CancellationToken ct)
    {
        var subId = failed.SubscriptionId; if (subId.Length == 0) return;
        StoredSubscription? sub; lock (_lib.State) sub = _lib.State.Subscriptions.FirstOrDefault(x => x.Id == subId); if (sub is null) return;
        if (sub.UpdatedAt is { } fetched && DateTime.Now - fetched < RefreshOnFailureEvery) return;
        lock (_refreshedOnFailure) { if (_refreshedOnFailure.TryGetValue(subId, out var at) && DateTime.UtcNow - at < RefreshOnFailureEvery) return; _refreshedOnFailure[subId] = DateTime.UtcNow; }
        int proxyPort = _conn.State == LinkState.On ? _conn.HttpPort : 0; var name = sub.Name;
        var refresh = Task.Run(async () =>
        {
            try { var r = await _lib.UpdateSubscriptionAsync(subId, proxyPort, FetchMode.Auto, false, CancellationToken.None); Log?.Invoke($"[refresh-on-failure] «{name}»: {(r.Success ? $"обновлена после сбоя «{failed.Name}», убрано серверов: {r.Removed}" : "не обновилась: " + r.Message)}"); }
            catch (Exception e) { Log?.Invoke($"[refresh-on-failure] «{name}»: не обновилась: {e.GetType().Name}"); }
        });
        try { await refresh.WaitAsync(RefreshOnFailureWait, ct); } catch (TimeoutException) { Log?.Invoke($"[refresh-on-failure] «{name}»: обновление идёт дольше {RefreshOnFailureWait.TotalSeconds:0} с, переключаюсь, не дожидаясь"); }
    }

    /// How often the same line is started again when a core could not bind a local port.
    public const int LocalPortRetries = 3;
    int _startLine = 1;
    /// Whether the start waits of THIS connect are short: while another line can be tried (the failed one goes on to the next); the full waits on the last line of the click or when there is no other line.
    bool ShortStartWanted(StoredServer server)
    {
        var s = _settings(); if (!s.AutoSwitch || !s.AutoReconnect || !s.StartFallback || _startLine >= Math.Clamp(s.MaxLinesPerClick, 1, 5)) return false;
        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList(); if (servers.Count < 2) return false;
        return PickNext(servers, server.Id, _health, _book) is not null;
    }

    bool StartFallbackPossible(Exception e, int lines)
    {
        var s = _settings(); if (!s.AutoSwitch || !s.AutoReconnect || !s.StartFallback || lines >= Math.Clamp(s.MaxLinesPerClick, 1, 5)) return false;
        if (!(e is Kvn.Cores.SessionException { Kind: not ("FamilyUnavailable" or Kvn.Cores.LocalPortFailure.Kind) } || e is Kvn.Cores.BootstrapDnsException)) return false;
        lock (_lib.State) return _lib.State.Servers.Count >= 2;
    }

    async Task ConnectOnceAsync(StoredServer server, TunnelMode mode, bool manual, CancellationToken ct)
    {
        if (manual) { ResetCycle(true); _manualHold = true; }
        _desired = true; _mode = mode; _lastTarget = server;
        try { await _conn.ConnectAsync(server, mode, ct); BeginWarmup(server); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface); }
        catch { if (NetworkFingerprint.Current().Length == 0) _retryOnNetwork = true; throw; }   // no network at all: try again when it returns
    }

    /// Move a running tunnel to another server: through the running front when both are servers of its pool (no restart, nothing else is touched), otherwise a full reconnect.
    // Only the LAST pick of the person is carried out, and only one switch works at a time. Two quick clicks used to run two switches side by side: the second one reached `ConnectAsync` while the first had already
    // brought a connection up, and the person got «Не удалось подключиться: Уже подключено» although the server was connected. Now a new pick cancels the running one (its connect stops and the cores are cleaned up) and waits its turn.
    readonly SemaphoreSlim _switchGate = new(1, 1); readonly object _switchLock = new(); CancellationTokenSource? _switchCts; int _switchSeq;
    public Task SwitchAsync(StoredServer server, TunnelMode mode, bool manual = true, CancellationToken ct = default) => Task.Run(() => SwitchCoreAsync(server, mode, manual, ct));
    async Task SwitchCoreAsync(StoredServer server, TunnelMode mode, bool manual, CancellationToken ct)
    {
        int mine = Interlocked.Increment(ref _switchSeq); CancellationTokenSource mineCts;
        lock (_switchLock) { _switchCts?.Cancel(); mineCts = _switchCts = CancellationTokenSource.CreateLinkedTokenSource(ct); }
        await _switchGate.WaitAsync(CancellationToken.None);
        try
        {
            if (mine != Volatile.Read(ref _switchSeq) || mineCts.IsCancellationRequested) throw new OperationCanceledException("выбран другой сервер");   // a later pick took over before this one started
            using var _ = Kvn.Domain.Tracing.Timed("подключение", $"переключение на «{server.Name}»", detailMs: 0, slowMs: 20000);
            if (manual) { ResetCycle(true); _manualHold = true; }
            _desired = true; _mode = mode; _lastTarget = server;
            if (await _conn.TrySwitchAsync(server, mineCts.Token)) { BeginWarmup(server); Log?.Invoke($"переключено без перезапуска: {server.Name}"); return; }
            await _conn.DisconnectAsync(); await ConnectCoreAsync(server, mode, false, mineCts.Token);
        }
        finally { _switchGate.Release(); lock (_switchLock) { if (ReferenceEquals(_switchCts, mineCts)) _switchCts = null; } mineCts.Dispose(); }
    }

    public Task DisconnectAsync() { _desired = false; _retryOnNetwork = false; return _conn.DisconnectAsync(); }

    /// Restart the connection on `server` by the app's own decision (the selected server changed in a refreshed subscription): not a manual choice, nothing is pinned.
    public Task ReconnectAsync(StoredServer server, TunnelMode mode, CancellationToken ct = default) => Task.Run(() => ReconnectCoreAsync(server, mode, ct));
    async Task ReconnectCoreAsync(StoredServer server, TunnelMode mode, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try { _desired = true; _mode = mode; _lastTarget = server; await _conn.DisconnectAsync(); await _conn.ConnectAsync(server, mode, ct); BeginWarmup(server); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface); }
        finally { _busy.Release(); }
    }

    /// Re-enabling the automatic switching releases the pin of a manually chosen server.
    public void AutoSwitchToggled(bool enabled) { if (enabled) { _manualHold = false; ResetCycle(true); } else ResetCycle(false); }

    void ResetCycle(bool cooldown) { _linkDownSince = null; _attempts = 0; _freshLeaves = 0; _exhausted = false; if (cooldown) _lastSwitch = DateTime.MinValue; }
    void BeginWarmup(StoredServer s) { var now = DateTime.UtcNow; _warmupUntil = now + (IsUdp(s) ? UdpWarmup : Warmup); _freshFrom = now + LineFailover.FreshFrom; _freshUntil = now + TimeSpan.FromSeconds(Math.Clamp(_settings().FreshWindowSeconds, 15, 300)); _linkDownSince = null; }
    bool InFresh(DateTime now) => now >= _freshFrom && now < _freshUntil;

    /// UDP/QUIC transports: a TCP reachability check says nothing about them, so it is never a dead-link verdict.
    public static bool IsUdp(StoredServer s)
    {
        var o = s.Outbound; var type = (o["type"]?.ToString() ?? "").Trim().ToLowerInvariant(); if (UdpTypes.Contains(type)) return true;
        var protocol = (o["protocol"]?.ToString() ?? "").Trim().ToLowerInvariant(); if (UdpTypes.Contains(protocol)) return true;
        return protocol.Length > 0 && (o["streamSettings"]?["network"]?.ToString() ?? "tcp").Trim().ToLowerInvariant() is "kcp" or "quic";
    }

    /// The next server to try: a measured-alive one with the best speed, then the best ping, then simply the next in the list.
    /// With a `book` (the supervisor's own): a line that failed lately is not offered, and lines of ANOTHER entry than the current one come first (lines of one entry fail together); the same entry only when nothing else is left.
    public static StoredServer? PickNext(IReadOnlyList<StoredServer> servers, string currentId, Func<string, ServerHealth?> health, LineBook? book = null, DateTime? now = null)
    {
        if (servers.Count == 0) return null;
        var t = now ?? DateTime.UtcNow; var currentEntry = book is null ? null : LineFailover.EntryKey(servers.FirstOrDefault(s => s.Id == currentId)?.Server);
        IEnumerable<StoredServer> OtherEntryFirst(IEnumerable<StoredServer> items) => currentEntry is null ? items : items.OrderBy(s => LineFailover.EntryKey(s.Server) == currentEntry);   // a stable sort: the order inside each group stays
        var others = servers.Where(s => s.Id != currentId && book?.InBackoff(s.Id, t) != true).ToList();
        var alive = others.Where(s => health(s.Id)?.Alive == true).ToList();
        var fast = alive.Where(s => health(s.Id)?.SpeedMbps is > 0).OrderByDescending(s => health(s.Id)!.SpeedMbps!.Value).ToList();
        if (fast.Count > 0) return OtherEntryFirst(fast).First();
        if (alive.Count > 0) return OtherEntryFirst(alive.OrderBy(s => health(s.Id)?.PingMs ?? double.PositiveInfinity)).First();
        int at = -1; for (int i = 0; i < servers.Count; i++) if (servers[i].Id == currentId) { at = i; break; }
        if (book is null)
        {
            if (at < 0) return servers[0];
            var next = servers[(at + 1) % servers.Count]; return next.Id == currentId ? null : next;
        }
        var ordered = at < 0 ? servers.ToList() : servers.Skip(at + 1).Concat(servers.Take(at)).ToList();
        return OtherEntryFirst(ordered.Where(s => s.Id != currentId && !book.InBackoff(s.Id, t))).FirstOrDefault();
    }

    // ---- a core died: the connection was torn down by ConnectionService, the user still wants one ----
    void OnDropped(string why) => _ = Task.Run(async () =>
    {
        if (!_desired || !_settings().AutoReconnect || _lastTarget is null) return;
        await _busy.WaitAsync();
        try
        {
            Log?.Invoke($"[supervisor] соединение оборвалось ({why}): запускаю заново");
            foreach (var delay in new[] { SameServerDelay, TimeSpan.FromTicks(SameServerDelay.Ticks * 2) })
            {
                if (!_desired) return; await Task.Delay(delay, _cts.Token);
                try { await _conn.ConnectAsync(_lastTarget, _mode, _cts.Token); BeginWarmup(_lastTarget); return; }
                catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[supervisor] повторный запуск не удался: " + e.Message); }
            }
            if (_desired) await SwitchNextLocked("сервер не поднимается");
        }
        catch (OperationCanceledException) { }
        finally { _busy.Release(); }
    });

    async Task SwitchNextLocked(string reason, bool ignoreHold = false)
    {
        var s = _settings();
        if (s.AutoSwitch && s.AutoReconnect && !(_manualHold && !ignoreHold) && _lastTarget is { } failed) await RefreshAfterFailureAsync(failed, _cts.Token);
        if (!s.AutoSwitch || !s.AutoReconnect || (_manualHold && !ignoreHold)) { GaveUp?.Invoke("Соединение потеряно. Выбранный вручную сервер не заменяется автоматически."); _desired = false; return; }
        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList();
        if (servers.Count < 2) { GaveUp?.Invoke("Соединение потеряно, запасных серверов нет."); _desired = false; return; }
        if (_attempts >= Math.Max(1, servers.Count - 1)) { _exhausted = true; Log?.Invoke("[auto-switch] exhausted all nodes for current session"); GaveUp?.Invoke("Автопереключение остановлено: все серверы уже проверены"); _desired = false; return; }
        if (_lastTarget is { } leaving) { var pause = _book.NoteFailure(leaving.Id, DateTime.UtcNow); Log?.Invoke($"[auto-switch] {leaving.Name}: вне очереди на {pause.TotalMinutes:0} мин"); }
        var next = PickNext(servers, _lastTarget?.Id ?? "", _health, _book); if (next is null) { Log?.Invoke("[auto-switch] no eligible node for current session"); _desired = false; return; }
        _lastSwitch = DateTime.UtcNow; _attempts++;
        Log?.Invoke($"[auto-switch] {reason} → {next.Name}"); Switched?.Invoke(next, reason);
        _lib.Select(next.Id); _lastTarget = next;
        try { await _conn.DisconnectAsync(); await _conn.ConnectAsync(next, _mode, _cts.Token); BeginWarmup(next); }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается"); }
    }

    /// The smart check (a confirmed slow server, a dead YouTube cluster on the main server) moves the connection to a better one: through the running pool when the target is in it (no restart), otherwise a reconnect.
    /// Not a manual choice: nothing is pinned, the anti-flutter is shared with the dead-link detector.
    public Task SwitchSmartAsync(StoredServer target, string reason) => Task.Run(() => SwitchSmartCoreAsync(target, reason));
    async Task SwitchSmartCoreAsync(StoredServer target, string reason)
    {
        try { await _busy.WaitAsync(_cts.Token); } catch (OperationCanceledException) { return; }
        try
        {
            if (!_desired || _conn.State != LinkState.On) return;
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {reason} → {target.Name}"); Switched?.Invoke(target, reason); _lib.Select(target.Id); _lastTarget = target;
            if (await _conn.TrySwitchAsync(target, _cts.Token)) { BeginWarmup(target); Log?.Invoke($"[auto-switch] переключено без перезапуска: {target.Name}"); return; }
            await _conn.DisconnectAsync(); await _conn.ConnectAsync(target, _mode, _cts.Token); BeginWarmup(target);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается"); }
        finally { _busy.Release(); }
    }

    // ---- the link is alive but dead: probes through the tunnel fail and no payload flows ----
    // A FRESH line (connected or switched to in the last minute, from its 5th second) that gives no answer to a request through the tunnel within 5 s and carries no payload is left at once: no 20 s warm-up, no 15 s of failing
    // probes (owner 2026-11-29). It is left even when the person chose it (a line that answers nothing is not a choice worth keeping), to another entry, at most three lines per click. A settled line keeps the old rules.
    DateTime _lastKeptNote = DateTime.MinValue;
    /// A probe through the tunnel failed and the line was KEPT anyway: say why, with the numbers, at most once in 10 s. Two opposite reports of 2026-12-02 (a dead line never left, a live line called dead) could not be settled from the logs,
    /// because nothing said which rule protected or condemned the line; the next archive will.
    void NoteKept(string why, bool fresh) { var now = DateTime.UtcNow; if (now - _lastKeptNote < TimeSpan.FromSeconds(10)) return; _lastKeptNote = now; Log?.Invoke($"[supervisor] проверка через туннель не прошла ({_probeWhy}), линия оставлена: {why}{(fresh ? " (новая линия)" : "")}"); }
    /// Which half of the probe failed (owner PC 2026-12-05: the probe failed while 6.3 MB/s flowed, and the journal could not say whether the request or the DNS query was the one): the session's own words, else the exception kind.
    string _probeWhy = "";
    DateTime _lastProbe = DateTime.MinValue; public static readonly TimeSpan BusyProbeEvery = TimeSpan.FromSeconds(60);
    static string ProbeFailure(Exception e) => e is Kvn.Cores.SessionException se ? se.Message : e is TaskCanceledException or TimeoutException ? "запрос через туннель не получил ответа" : $"{e.GetType().Name}: {e.Message}";

    async Task ProbeLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var asleep = DateTime.UtcNow; await Task.Delay(_linkDownSince is null ? (asleep < _freshUntil ? FreshProbeEvery : ProbeHealthy) : ProbeFailing, ct);
                var now = DateTime.UtcNow; bool fresh = InFresh(now);
                if (!_desired || _conn.State != LinkState.On || (now < _warmupUntil && !fresh) || _busy.CurrentCount == 0 || _lastTarget is null) { _linkDownSince = null; continue; }
                // Traffic proves the line: a probe that fails while data flows keeps the line anyway (the rule below), so while it flows the probe only feeds the journal, once a minute instead of every
                // ten seconds (owner 2026-12-07: less useless background work). An idle line and a fresh one keep their cadence: that is where a probe decides.
                if (!fresh && _linkDownSince is null && _downBps >= IdleBps && now - _lastProbe < BusyProbeEvery) continue;
                _lastProbe = now;
                bool alive; var probeClock = System.Diagnostics.Stopwatch.StartNew(); try { await _conn.ProbeAsync(ct, fresh ? TimeSpan.FromSeconds(Math.Clamp(_settings().FreshAnswerSeconds, 2, 30)) : null); alive = true; _probeWhy = ""; } catch (Exception e) when (!ct.IsCancellationRequested) { alive = false; _probeWhy = $"{ProbeFailure(e)} за {probeClock.ElapsedMilliseconds} мс"; }   // a probe that times out is a dead line (it raises TaskCanceledException): only the supervisor's own cancellation ends the loop
                if (alive || (IsUdp(_lastTarget) && !fresh) || _downBps >= IdleBps)
                {
                    if (!alive) NoteKept(IsUdp(_lastTarget) && !fresh ? $"линия UDP, окно новой линии прошло" : $"идёт трафик {_downBps / 1024.0:0.0} КБ/с (порог {IdleBps / 1024.0:0.0} КБ/с)", fresh);
                    _linkDownSince = null; continue;
                }
                now = DateTime.UtcNow; _linkDownSince ??= now; var down = now - _linkDownSince.Value;
                var s = _settings(); bool fast = s.FastLeave && fresh && _freshLeaves < Math.Clamp(s.MaxLinesPerClick, 1, 5) - 1;
                var needDown = fast ? LineFailover.FreshDeadLink : TimeSpan.FromSeconds(Math.Clamp(s.DeadLinkSeconds, 5, 120));
                string? staying = !s.AutoSwitch ? "автозамена выключена" : !s.AutoReconnect ? "автопереподключение выключено" : (_manualHold && !fast) ? "сервер выбран вручную" : _exhausted ? "все линии цикла уже пробовались" : down < needDown ? $"молчит {down.TotalSeconds:0} с из {needDown.TotalSeconds:0}" : null;
                if (staying is not null) { NoteKept(staying, fresh); continue; }
                if (!fast && now - _lastSwitch < TimeSpan.FromSeconds(s.CooldownSeconds)) continue;
                _linkDownSince = null; Log?.Invoke($"[supervisor] проверка через туннель: {_probeWhy}");
                await _busy.WaitAsync(ct);
                try { if (_desired && _conn.State == LinkState.On) { if (fast) _freshLeaves++; await SwitchNextLocked(fast ? "линия молчит: нет ответа через туннель" : $"активный сервер недоступен {down.TotalSeconds:0} с", ignoreHold: fast); } } finally { _busy.Release(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---- the network changed under a running tunnel ----
    async Task NetworkLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(NetworkPoll, ct);
                // disconnected with nothing to retry: no adapter walk every five seconds (audit 2026-12-07); the baseline is dropped, so the first reading after a connect is not taken for a change
                if (_conn.State == LinkState.Off && !_retryOnNetwork) { _fingerprint = ""; continue; }
                var current = NetworkFingerprint.Current(_conn.TunInterface); if (current.Length == 0) continue;   // a failed read is not "the network is gone"
                var previous = _fingerprint; _fingerprint = current; var s = _settings(); if (previous.Length > 0 && previous != current) _conn.NetworkChanged();
                if (_retryOnNetwork && _conn.State == LinkState.Off && _lastTarget is not null && s.ReconnectOnNetworkChange && s.AutoReconnect)
                {
                    _retryOnNetwork = false; Log?.Invoke("[network] сеть появилась после неудачного подключения — повторная попытка");
                    await _busy.WaitAsync(ct); try { _desired = true; await _conn.ConnectAsync(_lastTarget, _mode, ct); BeginWarmup(_lastTarget); } catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[network] " + e.Message); } finally { _busy.Release(); }
                    continue;
                }
                if (previous.Length == 0 || previous == current || !_desired || _conn.State != LinkState.On || _lastTarget is null || !s.ReconnectOnNetworkChange || !s.AutoReconnect) continue;
                Log?.Invoke($"[network] изменилась: перезапускаю соединение");
                await _busy.WaitAsync(ct);
                try { await _conn.DisconnectAsync(); await _conn.ConnectAsync(_lastTarget, _mode, ct); BeginWarmup(_lastTarget); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface); }
                catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[network] не удалось переподключиться: " + e.Message); }
                finally { _busy.Release(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose() { _cts.Cancel(); }
}
