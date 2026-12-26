using System.Diagnostics;
using System.Text.Json;
using Kvn.Cores;
using Kvn.Runtime;
namespace Kvn.Services;

/// The smart check at work (the host of `SmartSwitch`): every poll of the Clash API gives it the demand on the tunnel and the dead YouTube clusters; its measurements are real downloads (through the running tunnel for the
/// current server, through a temporary core for a candidate, one core at a time with the other probes); a decision to leave a server goes through the supervisor (a hot switch when the target is in the running pool).
public sealed class SmartSwitchService : ISmartHost, IDisposable
{
    sealed class Worker { public CancellationTokenSource Cts { get; } = new(); }

    readonly ConnectionService _conn; readonly Func<IReadOnlyList<SmartNode>> _nodes; readonly Func<string?> _selectedId; readonly Func<(bool Auto, bool Reconnect)> _flags; readonly Func<bool> _speedBusy, _pingBusy; readonly Func<string, StoredServer?> _server;
    readonly ConnectionSupervisor _sup; readonly ProbeGate _gate; readonly LatencyProbe _probe; readonly Action<Action> _post; readonly Func<IReadOnlySet<string>?> _available; readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Dictionary<string, (long Up, long Down)> _previous = new(); readonly object _lock = new(); double _lastTick, _warmupUntil; bool _alive; double _downBps; DateTime _lastSwitchAt;

    public SmartSwitch Smart { get; }
    public event Action<string, string>? Message;   // (log level, text)
    public event Action<string>? Warning;

    public SmartSwitchService(ConnectionService conn, ConnectionSupervisor sup, LatencyProbe probe, ProbeGate gate, Func<IReadOnlyList<SmartNode>> nodes, Func<string?> selectedId, Func<string, StoredServer?> server, Func<(bool Auto, bool Reconnect)> flags, Func<bool> speedBusy, Func<bool> pingBusy, Action<Action> post, Func<IReadOnlySet<string>?>? available = null)
    {
        _conn = conn; _sup = sup; _probe = probe; _gate = gate; _nodes = nodes; _selectedId = selectedId; _server = server; _flags = flags; _speedBusy = speedBusy; _pingBusy = pingBusy; _post = post; _available = available ?? (() => null);
        Smart = new SmartSwitch(this); _conn.StateChanged += OnState; _conn.Traffic += s => _downBps = s.DownBps;
    }

    double Now => _clock.Elapsed.TotalSeconds;

    void OnState(LinkState state)
    {
        if (state == LinkState.On) { lock (_lock) { _previous.Clear(); } _warmupUntil = Now + ConnectionSupervisor.Warmup.TotalSeconds; }
        else _post(() => Smart.Cancel("отключение"));
    }

    /// The reading of the Clash API connections (every 2 s): the demand and the dead clusters go to the smart check. `deadClusters` already went past the YouTube slot, which takes the event when it is ticked.
    /// `root` is the already parsed answer of the Clash API (the reading is shared, see `ProcessTrafficMonitor`); it is used only during this call.
    public void OnConnections(JsonElement root, double seconds, IReadOnlyList<string>? deadClusters)
    {
        (int, double, int)? demand = null;
        double elapsed = Math.Max(0.001, seconds - _lastTick); _lastTick = seconds;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var list)) { var d = ProxyDemand.Clash(list, _previous, elapsed); demand = (d.Active, d.DownBps, d.Growing); }
        var down = _downBps; var now = Now;
        _post(() => Smart.Check(down, now, trafficValid: true, demand, deadClusters is { Count: > 0 } ? deadClusters : null));
    }

    // ---- ISmartHost ----
    public bool AutoSwitchEnabled => _flags().Auto;
    public bool AutoReconnectEnabled => _flags().Reconnect;
    public bool LowSpeedEnabled => SelectedNode is not { OnlyByHand: true };   // the app has one switch for automatic switching; a line only the person may choose (`LineNote.ByHand`: YouTube does not open there at all) is not left for speed
    public bool Connected => _conn.State == LinkState.On;
    public bool Switching => false;
    public bool Reconnecting => false;
    public bool TransitionInProgress => _conn.State is LinkState.Connecting or LinkState.Stopping;
    public double WarmupUntil => _warmupUntil;
    public bool SpeedTestRunning => _speedBusy();
    public bool PingBusy => _pingBusy();
    public IReadOnlyList<SmartNode> Nodes => _nodes();
    public string? SelectedId => _selectedId();
    public SmartNode? SelectedNode { get { var id = _selectedId(); return id is null ? null : _nodes().FirstOrDefault(n => n.Id == id); } }
    public int HttpPort => _conn.HttpPort;
    public bool TunMode => _conn.Mode == TunnelMode.Tun;
    public IReadOnlySet<string>? AvailableIds => _available();

    public object StartCurrentProbe(int? httpPort)
    {
        var w = new Worker(); var port = httpPort ?? 0;
        _ = Task.Run(async () =>
        {
            double? bps = null;
            try { await _gate.Turn.WaitAsync(w.Cts.Token); try { _gate.Record_(ProbeGate.Kind.Current, _conn.Current?.Server ?? ""); bps = await LatencyProbe.ControlSpeedAsync(port, w.Cts.Token); } finally { _gate.Turn.Release(); } }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException) { }
            if (!w.Cts.IsCancellationRequested) { var now = Now; _post(() => Smart.OnCurrentProbeMeasured(w, bps is > 0 ? bps : null, now)); }
        });
        return w;
    }

    public object StartCandidateProbe(IReadOnlyList<SmartNode> nodes)
    {
        var w = new Worker();
        _ = Task.Run(async () =>
        {
            foreach (var n in nodes)
            {
                if (w.Cts.IsCancellationRequested) return;
                var stored = _server(n.Id); if (stored is null) { _post(() => Smart.OnCandidateResult(w, n.Id, null)); continue; }
                double? bps = null;
                try { await _gate.Turn.WaitAsync(w.Cts.Token); try { bps = await _probe.CandidateSpeedAsync(PlanNode.From(stored.ToImported(), stored.Id), w.Cts.Token); } finally { _gate.Turn.Release(); } }
                catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException or InvalidOperationException) { }
                if (w.Cts.IsCancellationRequested) return;
                _post(() => Smart.OnCandidateResult(w, n.Id, bps is > 0 ? bps / (1024.0 * 1024) : null));
            }
            if (!w.Cts.IsCancellationRequested) { var now = Now; _post(() => Smart.OnCandidatesDone(w, now)); }
        });
        return w;
    }

    public void CancelWorker(object worker) { try { ((Worker)worker).Cts.Cancel(); } catch (ObjectDisposedException) { } }
    public bool TryCandidate(string server) => _gate.TryCandidate(server, Now);
    public void Log(string text) => Message?.Invoke("INFO", text);
    public void Status(string level, string text) => Warning?.Invoke(text);
    public void Select(string nodeId) { if (_server(nodeId) is { } target) _ = _sup.SwitchSmartAsync(target, "умная проверка скорости"); }
    public void MarkLastSwitch(double now) => _lastSwitchAt = DateTime.UtcNow;

    /// The person chose a server: the smart check leaves it alone for half an hour.
    public void NoteManualSelection() => Smart.NoteManualSelection(Now);

    public void Dispose() { _conn.StateChanged -= OnState; Smart.Cancel("выход"); }
}
