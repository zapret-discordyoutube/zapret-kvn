using Kvn.Domain;
namespace Kvn.Services;

/// What the smart check knows about a server of the list.
public sealed record SmartNode(string Id, string Name, string Server, double? SpeedMbps = null, int? PingMs = null, bool? IsAlive = null, int SortOrder = 0, bool Maintenance = false, bool Measurable = true, int? Weight = null, bool OnlyByHand = false);

/// The app as the smart check sees it. A "worker" is any object the host hands out when a probe starts: its identity tells the check which answer is current (an answer of an older probe is ignored).
public interface ISmartHost
{
    bool AutoSwitchEnabled { get; }
    bool AutoReconnectEnabled { get; }
    bool LowSpeedEnabled { get; }
    bool Connected { get; }
    bool Switching { get; }
    bool Reconnecting { get; }
    bool TransitionInProgress { get; }
    double WarmupUntil { get; }
    bool SpeedTestRunning { get; }
    bool PingBusy { get; }
    IReadOnlyList<SmartNode> Nodes { get; }
    string? SelectedId { get; }
    /// The server in use as a node (null when it is not in the library any more).
    SmartNode? SelectedNode { get; }
    /// The local HTTP proxy port of the running session (0 = none) and whether it is a TUN session.
    int HttpPort { get; }
    bool TunMode { get; }
    /// The members of the running pool (a switch inside it needs no restart); null = unknown.
    IReadOnlySet<string>? AvailableIds { get; }
    /// A short download through the running tunnel (null port in TUN: an ordinary connection that the TUN carries); the answer arrives through `OnCurrentProbeMeasured`.
    object StartCurrentProbe(int? httpPort);
    /// Speed of other servers one at a time; the answers arrive through `OnCandidateResult` and `OnCandidatesDone`.
    object StartCandidateProbe(IReadOnlyList<SmartNode> nodes);
    void CancelWorker(object worker);
    /// The budget of automatic checks of other servers (3 an hour): false = used up.
    bool TryCandidate(string server);
    void Log(string text);
    void Status(string level, string text);
    /// The only way the smart check changes the server (a hot switch with an honest fall-back to a reconnect).
    void Select(string nodeId);
    void MarkLastSwitch(double now);
}

/// The state of the smart check for the life of the app.
public sealed class SmartSwitchState
{
    // passive observation
    public double LowSince, DemandSeenAt, DemandDownBps, LastGrowthAt, WindowBytes, LastObservedAt; public string? ObservedNodeId; public int DemandActive; public string Suspicion = "";
    // the active check
    public string Phase = SmartSwitch.PhaseIdle; public double PhaseStartedAt, CurrentBps; public int Generation; public string? NodeId; public List<string> CandidateIds = new(); public Dictionary<string, double?> Results = new();
    public object? ProbeWorker, CandidateWorker;
    // anti-flutter
    public double CooldownUntil, HoldUntil; public Dictionary<string, double> SlowUntil = new(); public List<double> SwitchTimes = new(); public Dictionary<string, int> FalseAlarms = new();
    /// "slow" (low speed) or "dead_cluster" (a dead YouTube cluster).
    public string Reason = "slow"; public List<string> DeadClusters = new(); public double DeadNoticeAt;
}

/// "Smart check" (port of `application/smart_switch_service.py`): leave a slow server only after a control measurement. 1. Suspicion alone switches nothing: it is DEMAND at low speed (at least one proxied connection
/// whose counters grow, the download through the tunnel below the threshold, and the apps really downloaded some). No demand, no suspicion: twenty keep-alive connections with a few bytes are idle, not a slow server.
/// 2. A control measurement of the current server (a short bounded download through the running proxy). Not below the threshold: a false alarm, the pause grows with every false alarm of the same server. Not a byte came: unclear, the first pause
/// without a switch. 3. A confirmed slow server: other servers are measured by the ordinary speed test (the active connection is not touched). Switch only if the best candidate is not below the threshold and faster than the current
/// one by `BetterFactor`. Anti-flutter: a hold after a switch, the left server marked slow, no more than 3 switches an hour. A dead YouTube cluster goes past the steps 1-2: straight to the candidates with the current speed 0.
public sealed class SmartSwitch(ISmartHost host)
{
    public const double ThresholdBps = 128 * 1024, SuspicionSec = 20.0, DemandGapSec = 5.0, DemandMaxAgeSec = 6.0, DemandMinWindowBytes = 256 * 1024, FalseAlarmCooldownSec = 5 * 60.0, PostSwitchHoldSec = 10 * 60.0, SlowMarkSec = 30 * 60.0,
        BetterFactor = 2.0, ManualHoldSec = 30 * 60.0, CheckDeadlineSec = 120.0, DeadNoticeSec = 300.0, HourSec = 3600.0, Mib = 1024 * 1024;
    public static readonly double[] FalseAlarmBackoffSec = { 5 * 60.0, 15 * 60.0, 30 * 60.0 };
    public const int MaxPerHour = 3, MaxCandidates = 1; public const long ProbeMaxBytes = 3 * 1024 * 1024; public const double ProbeTimeoutSec = 6.0;
    public const string PhaseIdle = "idle", PhaseProbeCurrent = "probe_current", PhaseProbeCandidates = "probe_candidates";

    public SmartSwitchState State { get; } = new();

    static string Kbps(double? bps) => bps is null ? "—" : $"{Kvn.Domain.PyNumber.Fixed(bps.Value / 1024, 0)} KB/s";

    // ---- the pure policy ----

    /// Takes one reading of the metrics; true = the suspicion is ripe.
    public static bool Observe(SmartSwitchState state, double now, double downBps, bool trafficValid, (int Active, double DownBps, int Growing)? demand)
    {
        if (demand is { } d) { state.DemandSeenAt = now; state.DemandActive = d.Active; state.DemandDownBps = d.DownBps; if (d.Growing > 0) state.LastGrowthAt = now; }
        bool fresh = state.DemandSeenAt > 0 && now - state.DemandSeenAt <= DemandMaxAgeSec;
        bool hasDemand = fresh && state.DemandActive > 0 && state.LastGrowthAt > 0 && now - state.LastGrowthAt <= DemandGapSec;
        // The speed is by the proxied connections; the core's total counter (closed short connections too) also lifts the suspicion when it is high.
        bool fast = state.DemandDownBps >= ThresholdBps || downBps >= ThresholdBps;
        var previous = state.LastObservedAt; state.LastObservedAt = now;
        if (!trafficValid || !hasDemand || fast) { state.LowSince = 0.0; return false; }
        if (state.LowSince == 0.0) { state.LowSince = now; state.WindowBytes = 0.0; return false; }
        state.WindowBytes += state.DemandDownBps * Math.Max(0.0, now - previous);
        if (now - state.LowSince < SuspicionSec) return false;
        if (state.WindowBytes < DemandMinWindowBytes) { state.LowSince = now; state.WindowBytes = 0.0; return false; }   // the window passed and only kilobytes came: not a download, start again
        return true;
    }

    /// Counts a false alarm of a server and returns the pause until the next check.
    public static double FalseAlarmPause(SmartSwitchState state, string? nodeId)
    {
        var key = nodeId ?? ""; int count = state.FalseAlarms.GetValueOrDefault(key) + 1; state.FalseAlarms[key] = count;
        return FalseAlarmBackoffSec[Math.Min(count, FalseAlarmBackoffSec.Length) - 1];
    }

    public static int SwitchesLastHour(SmartSwitchState state, double now) { state.SwitchTimes = state.SwitchTimes.Where(t => now - t < HourSec).ToList(); return state.SwitchTimes.Count; }

    public static bool IsSlowMarked(SmartSwitchState state, string nodeId, double now)
    {
        if (!state.SlowUntil.TryGetValue(nodeId, out var until)) return false;
        if (now >= until) { state.SlowUntil.Remove(nodeId); return false; }
        return true;
    }

    /// The best candidates by recent speed and ping that can be measured. Skipped: the current one, the dead (is_alive false), the marked slow, maintenance and what the ordinary speed test cannot measure. When the core holds a pool for the
    /// hot switch, the nodes of the pool are taken; an empty pool of candidates means all.
    public static List<SmartNode> SelectCandidates(IEnumerable<SmartNode> nodes, string? currentId, SmartSwitchState state, double now, IReadOnlySet<string>? availableIds = null, int limit = MaxCandidates)
    {
        var eligible = new List<SmartNode>();
        foreach (var n in nodes)
        {
            if (n.Id == currentId || n.IsAlive == false || n.OnlyByHand) continue;
            if (IsSlowMarked(state, n.Id, now)) continue;
            if (n.Maintenance || !n.Measurable) continue;
            eligible.Add(n);
        }
        if (availableIds is { Count: > 0 }) { var pooled = eligible.Where(n => availableIds.Contains(n.Id)).ToList(); if (pooled.Count > 0) eligible = pooled; }
        // A full line (`LineWeights`) is the last; with weights the order of the rest is drawn, otherwise (no speed yet, -speed, ping, sort order): a stable sort, so equal ranks keep the list's order
        if (eligible.Any(n => n.Weight > 0)) return LineWeights.Draw(eligible, n => n.Weight).Take(Math.Max(0, limit)).ToList();
        return eligible.Select((n, i) => (n, i)).OrderBy(x => x.n.Weight == 0 ? 1 : 0).ThenBy(x => x.n.SpeedMbps is > 0 ? 0 : 1).ThenBy(x => -(x.n.SpeedMbps is > 0 ? x.n.SpeedMbps!.Value : 0.0)).ThenBy(x => x.n.PingMs is { } p ? (double)p : double.PositiveInfinity).ThenBy(x => x.n.SortOrder).ThenBy(x => x.i).Select(x => x.n).Take(Math.Max(0, limit)).ToList();
    }

    /// The best candidate, if it is not below the threshold and twice as fast as the current server.
    public static (string NodeId, double Bps)? Decide(double currentBps, IReadOnlyDictionary<string, double?> results)
    {
        var measured = results.Where(kv => kv.Value is > 0).Select(kv => (kv.Key, Bps: kv.Value!.Value)).ToList(); if (measured.Count == 0) return null;
        var best = measured[0]; foreach (var m in measured.Skip(1)) if (m.Bps > best.Bps) best = m;
        if (best.Bps < ThresholdBps || best.Bps < BetterFactor * Math.Max(0.0, currentBps)) return null;
        return (best.Key, best.Bps);
    }

    // ---- the flow ----

    /// The person chose a server by hand: the smart check leaves it alone for `ManualHoldSec`.
    public double ManualAt { get; set; }
    public void NoteManualSelection(double now) => ManualAt = now;

    string? GateReason(double now)
    {
        if (!host.AutoSwitchEnabled || !host.AutoReconnectEnabled) return "авто-переключение выключено";
        if (!host.LowSpeedEnabled) return "переключение при низкой скорости выключено";
        if (!host.Connected || host.Switching || host.Reconnecting) return "нет устойчивого подключения";
        if (host.TransitionInProgress) return "идёт переход подключения";
        if (ManualAt != 0 && now - ManualAt < ManualHoldSec) return "сервер выбран вручную";
        if (host.Nodes.Count < 2) return "нет других серверов";
        if (now < host.WarmupUntil) return "прогрев после смены сервера";
        if (host.SpeedTestRunning) return "идёт тест скорости";
        if (host.PingBusy) return "идёт пинг серверов";
        return null;
    }

    /// One reading of the metrics: gather the suspicion and start a check. `deadClusters`: dead YouTube cache clusters (a separate reason: it goes past the demand and the control measurement).
    public void Check(double downBps, double now, bool trafficValid = true, (int Active, double DownBps, int Growing)? demand = null, IReadOnlyList<string>? deadClusters = null)
    {
        var state = State;
        if (state.Phase != PhaseIdle)
        {
            if (now - state.PhaseStartedAt < CheckDeadlineSec) return;
            Cancel("замер не завершился вовремя"); state.CooldownUntil = now + FalseAlarmCooldownSec; return;
        }
        var blocked = GateReason(now);
        if (blocked is not null) { state.LowSince = 0.0; if (deadClusters is { Count: > 0 }) NoteDeadClusterBlocked(now, deadClusters, blocked); return; }
        if (now < state.CooldownUntil || now < state.HoldUntil) { state.LowSince = 0.0; return; }
        if (SwitchesLastHour(state, now) >= MaxPerHour) { state.LowSince = 0.0; return; }
        if (deadClusters is { Count: > 0 }) { state.LowSince = 0.0; StartDeadClusterCheck(now, deadClusters); return; }
        var currentId = host.SelectedId;
        if (state.ObservedNodeId != currentId) { state.ObservedNodeId = currentId; state.LowSince = 0.0; }
        if (!Observe(state, now, downBps, trafficValid, demand)) return;
        StartCurrentProbe(now);
    }

    SmartNode? Selected => host.SelectedNode;

    /// A dead cluster and the gate closed: one line in the log, so it can be seen why the server does not change.
    void NoteDeadClusterBlocked(double now, IReadOnlyList<string> clusters, string blocked)
    {
        if (now - State.DeadNoticeAt < DeadNoticeSec) return;
        State.DeadNoticeAt = now; host.Log($"[auto-switch] кластер YouTube {string.Join(", ", clusters)} не отвечает, но сервер не меняется: {blocked}");
    }

    void StartDeadClusterCheck(double now, IReadOnlyList<string> clusters)
    {
        var node = Selected; if (node is null) return; var state = State;
        state.Reason = "dead_cluster"; state.DeadClusters = clusters.ToList(); state.Suspicion = $"кластер YouTube {string.Join(", ", clusters)} не отвечает (соединения без единого байта)";
        state.Generation++; state.PhaseStartedAt = now; state.NodeId = node.Id; state.CurrentBps = 0.0; state.Results = new(); state.CandidateIds = new();
        host.Log($"[auto-switch] {node.Name}: {state.Suspicion} — проверяем другие серверы");
        StartCandidateProbe(now);
    }

    void StartCurrentProbe(double now)
    {
        var state = State; var node = Selected; if (node is null) { state.LowSince = 0.0; return; }
        double duration = Math.Max(1.0, now - state.LowSince); state.LowSince = 0.0;
        state.Suspicion = $"{Kbps(state.WindowBytes / duration)} за {Kvn.Domain.PyNumber.Fixed(duration, 0)} с загрузки ({state.DemandActive} соедин.)";
        int http = host.HttpPort; bool tun = host.TunMode;
        if (http <= 0 && !tun) { host.Log($"[auto-switch] {node.Name}: {state.Suspicion}; замер невозможен — нет локального HTTP-прокси, проверка отложена"); state.CooldownUntil = now + FalseAlarmCooldownSec; return; }
        // In TUN an ordinary connection that the TUN carries: an HTTP inbound is not guaranteed in a TUN session.
        int? probePort = tun ? null : http;
        state.Generation++; state.Phase = PhaseProbeCurrent; state.PhaseStartedAt = now; state.NodeId = node.Id; state.CurrentBps = 0.0; state.Results = new(); state.CandidateIds = new();
        state.ProbeWorker = host.StartCurrentProbe(probePort);
    }

    string? AbortReason(double now)
    {
        var reason = GateReason(now); if (reason is not null) return reason;
        return host.SelectedId != State.NodeId ? "сервер сменился во время проверки" : null;
    }

    void Finish(double now, bool cooldown)
    {
        var s = State; s.Phase = PhaseIdle; s.ProbeWorker = null; s.CandidateWorker = null; s.LowSince = 0.0; s.Reason = "slow"; s.DeadClusters = new();
        if (cooldown) s.CooldownUntil = now + FalseAlarmCooldownSec;
    }

    /// The control measurement of the current server arrived (bytes per second, null = nothing came).
    public void OnCurrentProbeMeasured(object? worker, double? bps, double now)
    {
        var state = State;
        if (worker is null || !ReferenceEquals(worker, state.ProbeWorker) || state.Phase != PhaseProbeCurrent) return;
        state.ProbeWorker = null;
        var reason = AbortReason(now);
        if (reason is not null) { host.Log($"[auto-switch] проверка прервана: {reason}"); Finish(now, cooldown: false); return; }
        var node = Selected; var name = node?.Name ?? (state.NodeId ?? "None");
        if (bps is null)
        {
            // Not a byte: most likely the measurement itself did not arrive (inbound, a block, the route to the test file), not a slow server. A failure at one destination is never a reason to leave a server.
            host.Log($"[auto-switch] {name}: {state.Suspicion}; замер не удался (данные не пришли) — результат неясен, остаёмся; повтор не раньше чем через {Kvn.Domain.PyNumber.Fixed(FalseAlarmCooldownSec / 60, 0)} мин");
            Finish(now, cooldown: true); return;
        }
        if (bps >= ThresholdBps)
        {
            var pause = FalseAlarmPause(state, state.NodeId);
            host.Log($"[auto-switch] {name}: {state.Suspicion}; замер {Kbps(bps)} ≥ порога {Kbps(ThresholdBps)} — ложная тревога, повтор не раньше чем через {Kvn.Domain.PyNumber.Fixed(pause / 60, 0)} мин");
            Finish(now, cooldown: false); state.CooldownUntil = now + pause; return;
        }
        state.CurrentBps = bps.Value; state.FalseAlarms.Remove(state.NodeId ?? "");
        host.Log($"[auto-switch] {name}: {state.Suspicion}; замер {Kbps(bps)} — сервер подтверждённо медленный");
        StartCandidateProbe(now);
    }

    /// Choice of candidates and the start of their measurement; common to «slow» and «dead cluster».
    void StartCandidateProbe(double now)
    {
        var state = State; var candidates = SelectCandidates(host.Nodes, state.NodeId, state, now, host.AvailableIds);
        if (candidates.Count == 0) { host.Log("[auto-switch] кандидатов для замера нет — остаёмся на текущем сервере"); Finish(now, cooldown: true); return; }
        if (!host.TryCandidate(candidates[0].Server)) { host.Log("[auto-switch] лимит проверок других серверов за час исчерпан — остаёмся на текущем"); Finish(now, cooldown: true); return; }
        host.Log("[auto-switch] кандидаты: " + string.Join(", ", candidates.Select(c => c.Name)));
        state.Phase = PhaseProbeCandidates; state.CandidateIds = candidates.Select(c => c.Id).ToList(); state.Results = new();
        state.CandidateWorker = host.StartCandidateProbe(candidates);
    }

    /// One candidate measured (speed in MiB/s, null = none).
    public void OnCandidateResult(object? worker, string nodeId, double? speedMbps)
    {
        var state = State; if (worker is null || !ReferenceEquals(worker, state.CandidateWorker) || !state.CandidateIds.Contains(nodeId)) return;
        state.Results[nodeId] = speedMbps is > 0 ? speedMbps * Mib : null;
    }

    /// Every candidate is measured: decide.
    public void OnCandidatesDone(object? worker, double now)
    {
        var state = State; if (worker is null || !ReferenceEquals(worker, state.CandidateWorker) || state.Phase != PhaseProbeCandidates) return;
        state.CandidateWorker = null;
        var deadClusters = state.Reason == "dead_cluster" ? state.DeadClusters.ToList() : new List<string>();   // Finish() resets the reason: remembered before
        var reason = AbortReason(now);
        if (reason is not null) { host.Log($"[auto-switch] проверка прервана: {reason}"); Finish(now, cooldown: false); return; }
        var names = host.Nodes.ToDictionary(n => n.Id, n => n.Name); string NameOf(string id) => names.GetValueOrDefault(id, id);
        host.Log("[auto-switch] замер кандидатов: " + string.Join(", ", state.CandidateIds.Select(id => $"{NameOf(id)} {Kbps(state.Results.GetValueOrDefault(id))}")));
        var choice = Decide(state.CurrentBps, state.Results);
        if (choice is null)
        {
            if (deadClusters.Count > 0) host.Log($"[auto-switch] решение: остаёмся — нет кандидата ≥ {Kbps(ThresholdBps)} (кластер YouTube {string.Join(", ", deadClusters)} не отвечает)");
            else host.Log($"[auto-switch] решение: остаёмся — нет кандидата ≥ {Kbps(ThresholdBps)} и в {BetterFactor:0.#} раза быстрее текущего ({Kbps(state.CurrentBps)})");
            Finish(now, cooldown: true); return;
        }
        if (SwitchesLastHour(state, now) >= MaxPerHour) { host.Log("[auto-switch] решение: остаёмся — исчерпан лимит переключений в час"); Finish(now, cooldown: true); return; }
        var (targetId, targetBps) = choice.Value; var oldId = state.NodeId ?? ""; var oldName = NameOf(oldId); var targetName = NameOf(targetId); var currentBps = state.CurrentBps;
        state.SlowUntil[oldId] = now + SlowMarkSec; state.HoldUntil = now + PostSwitchHoldSec; state.SwitchTimes.Add(now); state.FalseAlarms.Clear();
        Finish(now, cooldown: false);
        // The anti-flutter is shared with the dead-server detector; the counter of the «all servers tried» cycle belongs to failures only and is not touched.
        host.MarkLastSwitch(now);
        if (deadClusters.Count > 0)
        {
            host.Log($"[auto-switch] решение: переключение {oldName} (кластер YouTube {string.Join(", ", deadClusters)} не отвечает) → {targetName} ({Kbps(targetBps)})");
            host.Status("warning", $"Видео YouTube не идёт через сервер {oldName} (кластер {string.Join(", ", deadClusters)} не отвечает) — переключено на {targetName}. Перезапустите видео: плеер держит ссылки мёртвого кластера");
        }
        else
        {
            host.Log($"[auto-switch] решение: переключение {oldName} ({Kbps(currentBps)}) → {targetName} ({Kbps(targetBps)})");
            host.Status("warning", $"Сервер {oldName} медленный ({Kbps(currentBps)}) — переключено на {targetName} ({Kbps(targetBps)})");
        }
        host.Select(targetId);
    }

    /// Stops a check without waiting for its threads (a disconnect, a speed test...).
    public void Cancel(string reason)
    {
        var state = State; state.LowSince = 0.0; if (state.Phase == PhaseIdle) return;
        foreach (var w in new[] { state.ProbeWorker, state.CandidateWorker }) if (w is not null) host.CancelWorker(w);
        state.Generation++; state.Phase = PhaseIdle; state.ProbeWorker = null; state.CandidateWorker = null;
        host.Log($"[auto-switch] проверка скорости отменена: {reason}");
    }
}
