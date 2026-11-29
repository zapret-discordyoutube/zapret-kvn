namespace Kvn.Services;

/// The user's switches that govern what the app does by itself.
public sealed record SupervisorSettings(bool AutoReconnect = true, bool ReconnectOnNetworkChange = true, bool AutoSwitch = true, int CooldownSeconds = 60);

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
        _conn.Dropped += OnDropped; _conn.Traffic += t => _downBps = t.DownBps;
        _ = Task.Run(() => ProbeLoopAsync(_cts.Token)); _ = Task.Run(() => NetworkLoopAsync(_cts.Token));
    }

    public bool Desired => _desired;
    public bool Exhausted => _exhausted;

    /// The user asks for a connection. A manual choice resets the switching cycle and pins the server: automatic replacement of a dead server is off
    /// until the user switches the automatic switching off and on again (a server the user chose is not replaced behind their back).
    public async Task ConnectAsync(StoredServer server, TunnelMode mode, bool manual = true, CancellationToken ct = default)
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
    public async Task SwitchAsync(StoredServer server, TunnelMode mode, bool manual = true, CancellationToken ct = default)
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
            await _conn.DisconnectAsync(); await ConnectAsync(server, mode, false, mineCts.Token);
        }
        finally { _switchGate.Release(); lock (_switchLock) { if (ReferenceEquals(_switchCts, mineCts)) _switchCts = null; } mineCts.Dispose(); }
    }

    public async Task DisconnectAsync() { _desired = false; _retryOnNetwork = false; await _conn.DisconnectAsync(); }

    /// Restart the connection on `server` by the app's own decision (the selected server changed in a refreshed subscription): not a manual choice, nothing is pinned.
    public async Task ReconnectAsync(StoredServer server, TunnelMode mode, CancellationToken ct = default)
    {
        await _busy.WaitAsync(ct);
        try { _desired = true; _mode = mode; _lastTarget = server; await _conn.DisconnectAsync(); await _conn.ConnectAsync(server, mode, ct); BeginWarmup(server); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface); }
        finally { _busy.Release(); }
    }

    /// Re-enabling the automatic switching releases the pin of a manually chosen server.
    public void AutoSwitchToggled(bool enabled) { if (enabled) { _manualHold = false; ResetCycle(true); } else ResetCycle(false); }

    void ResetCycle(bool cooldown) { _linkDownSince = null; _attempts = 0; _exhausted = false; if (cooldown) _lastSwitch = DateTime.MinValue; }
    void BeginWarmup(StoredServer s) { _warmupUntil = DateTime.UtcNow + (IsUdp(s) ? UdpWarmup : Warmup); _linkDownSince = null; }

    /// UDP/QUIC transports: a TCP reachability check says nothing about them, so it is never a dead-link verdict.
    public static bool IsUdp(StoredServer s)
    {
        var o = s.Outbound; var type = (o["type"]?.ToString() ?? "").Trim().ToLowerInvariant(); if (UdpTypes.Contains(type)) return true;
        var protocol = (o["protocol"]?.ToString() ?? "").Trim().ToLowerInvariant(); if (UdpTypes.Contains(protocol)) return true;
        return protocol.Length > 0 && (o["streamSettings"]?["network"]?.ToString() ?? "tcp").Trim().ToLowerInvariant() is "kcp" or "quic";
    }

    /// The next server to try: a measured-alive one with the best speed, then the best ping, then simply the next in the list.
    public static StoredServer? PickNext(IReadOnlyList<StoredServer> servers, string currentId, Func<string, ServerHealth?> health)
    {
        if (servers.Count == 0) return null;
        var others = servers.Where(s => s.Id != currentId).ToList();
        var alive = others.Where(s => health(s.Id)?.Alive == true).ToList();
        var fast = alive.Where(s => health(s.Id)?.SpeedMbps is > 0).ToList();
        if (fast.Count > 0) return fast.MaxBy(s => health(s.Id)!.SpeedMbps!.Value);
        if (alive.Count > 0) return alive.MinBy(s => health(s.Id)?.PingMs ?? double.PositiveInfinity);
        int at = -1; for (int i = 0; i < servers.Count; i++) if (servers[i].Id == currentId) { at = i; break; }
        if (at < 0) return servers[0];
        var next = servers[(at + 1) % servers.Count]; return next.Id == currentId ? null : next;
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

    async Task SwitchNextLocked(string reason)
    {
        var s = _settings();
        if (!s.AutoSwitch || !s.AutoReconnect || _manualHold) { GaveUp?.Invoke("Соединение потеряно. Выбранный вручную сервер не заменяется автоматически."); _desired = false; return; }
        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList();
        if (servers.Count < 2) { GaveUp?.Invoke("Соединение потеряно, запасных серверов нет."); _desired = false; return; }
        if (_attempts >= Math.Max(1, servers.Count - 1)) { _exhausted = true; Log?.Invoke("[auto-switch] exhausted all nodes for current session"); GaveUp?.Invoke("Автопереключение остановлено: все серверы уже проверены"); _desired = false; return; }
        var next = PickNext(servers, _lastTarget?.Id ?? "", _health); if (next is null) { Log?.Invoke("[auto-switch] no eligible node for current session"); _desired = false; return; }
        _lastSwitch = DateTime.UtcNow; _attempts++;
        Log?.Invoke($"[auto-switch] {reason} → {next.Name}"); Switched?.Invoke(next, reason);
        _lib.Select(next.Id); _lastTarget = next;
        try { await _conn.DisconnectAsync(); await _conn.ConnectAsync(next, _mode, _cts.Token); BeginWarmup(next); }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается"); }
    }

    /// The smart check (a confirmed slow server, a dead YouTube cluster on the main server) moves the connection to a better one: through the running pool when the target is in it (no restart), otherwise a reconnect.
    /// Not a manual choice: nothing is pinned, the anti-flutter is shared with the dead-link detector.
    public async Task SwitchSmartAsync(StoredServer target, string reason)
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
    async Task ProbeLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_linkDownSince is null ? ProbeHealthy : ProbeFailing, ct);
                if (!_desired || _conn.State != LinkState.On || DateTime.UtcNow < _warmupUntil || _busy.CurrentCount == 0 || _lastTarget is null) { _linkDownSince = null; continue; }
                bool alive; try { await _conn.ProbeAsync(ct); alive = true; } catch (Exception e) when (e is not OperationCanceledException) { alive = false; }
                if (alive || IsUdp(_lastTarget) || _downBps >= IdleBps) { _linkDownSince = null; continue; }
                _linkDownSince ??= DateTime.UtcNow; var down = DateTime.UtcNow - _linkDownSince.Value;
                var s = _settings(); if (down < DeadLink || !s.AutoSwitch || !s.AutoReconnect || _manualHold || _exhausted) continue;
                if (DateTime.UtcNow - _lastSwitch < TimeSpan.FromSeconds(s.CooldownSeconds)) continue;
                _linkDownSince = null;
                await _busy.WaitAsync(ct);
                try { if (_desired && _conn.State == LinkState.On) await SwitchNextLocked($"активный сервер недоступен {down.TotalSeconds:0} с"); } finally { _busy.Release(); }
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
