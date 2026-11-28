using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Masking;
using Kvn.Runtime;
using Kvn.Zapret;
namespace Kvn.Services;

public enum TunnelMode { Tun, Proxy }
public enum LinkState { Off, Connecting, On, Stopping }

/// The connection as the app sees it: pick a server and a mode, get a running tunnel, traffic readings, and a clean stop.
/// Planning (template, ports, native core choice) is the runtime layer; processes are the cores layer; this class only sequences them.
public sealed class ConnectionService(AppPaths paths) : IAsyncDisposable
{
    /// The trusted name resolution of the app (DoH by IP, remembered addresses): one per app, its cache lives in the data folder.
    public BootstrapDns Dns { get; } = new(Path.Combine(paths.DataDirectory, "bootstrap-dns.json"));
    readonly SemaphoreSlim _gate = new(1, 1); readonly SystemProxy _proxy = new(Path.Combine(paths.DataDirectory, "system-proxy-backup.json"));
    ConnectionSession? _session; CancellationTokenSource? _connectCts, _trafficCts; Task? _traffic, _processes;
    public LinkState State { get; private set; } = LinkState.Off;
    public StoredServer? Current { get; private set; }
    public TunnelMode Mode { get; private set; }
    public int HttpPort => _session?.HttpPort ?? 0;
    public int SocksPort => _session?.SocksPort ?? 0;
    /// The name of our TUN adapter while a TUN session runs (the network watcher must not take its appearance for a network change).
    public string? TunInterface => _session?.TunInterface;
    public DateTime? ConnectedAt { get; private set; }
    /// The local SOCKS/HTTP ports of a TUN session listen on all addresses (devices of the home network use them); proxy mode always does.
    public bool ShareLan { get; set; }
    /// "IPv6 to the VPN server first": used only when the setting is on AND the network itself has IPv6 (else an attempt would only lose time).
    public bool ServerIpv6First { get; set; } = true;
    /// Set false for tests and machines where the system proxy must stay untouched.
    public bool ApplySystemProxy { get; set; } = true;
    public event Action<LinkState>? StateChanged;
    public event Action<SessionEvent>? Log;
    public event Action<TrafficSample>? Traffic;
    /// The tunnel ended by itself (a core died): the reason, already cleaned up.
    public event Action<string>? Dropped;
    /// Zapret (winws2 + the rule for the selected server), if the app has one: brought to the rule of the server BEFORE any core starts, and stopped with the session.
    public ZapretService? Zapret { get; private set; }
    /// Something the person should read (a foreign Zapret next to ours, a conflict between Zapret and the tunnel).
    public event Action<string>? Notice;
    /// Our Zapret was in the way of the tunnel: its autostart must be switched off.
    public event Action? ZapretConflict;
    /// Masking ("Маскировка"): a connect runs a masked COPY of the server, built from the current settings (and the trial of "Подбор"). Null: no masking.
    public MaskingRuntime? Masking { get; set; }
    /// The WARP entry hop (owner decision 2026-11-25, default off): the folder with the account files (`warp-entry-profile.json` and its `.masque`); null = the hop is off. With it on the connection enters through Cloudflare WARP and the
    /// provider never sees the server address.
    public string? WarpDirectory { get; set; }
    public const string WarpNoAccount = "Вход через WARP включён, но аккаунта WARP нет: он приходит вместе с подпиской сервиса. Обновите подписку или выключите вход через WARP.";
    WarpHopHealth? _hop; readonly System.Diagnostics.Stopwatch _hopClock = new();
    /// The servers sing-box itself owns that may share one running front: they go to its provider file, and a switch between them is one Clash API call, no restart. Null: no pool (every switch restarts).
    public Func<IReadOnlyList<StoredServer>>? PoolProvider { get; set; }
    JsonObject? _plan;
    /// The history of traffic: a session is opened when the tunnel comes up and closed when it ends; the traffic of each program is written into it every two seconds.
    public TrafficHistory? History { get; set; }
    /// The programs' traffic of the running session, every two seconds (the list is the whole session so far).
    public event Action<IReadOnlyList<ProcessTrafficSnapshot>>? ProcessStats;
    public void AttachZapret(ZapretService zapret)
    {
        Zapret = zapret;
        zapret.RuleLost += why => { if (State == LinkState.On) _ = Task.Run(async () => { await DisconnectAsync(); Dropped?.Invoke(why); }); };   // fail closed: no tunnel without the rule it depends on
        zapret.Notice += text => Notice?.Invoke(text);
    }
    /// Does the control site open by the ordinary path? In TUN mode that path is the tunnel.
    static async Task<bool> TunnelOpensAsync()
    {
        try { using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(6) }; using var r = await http.GetAsync("https://www.gstatic.com/generate_204", HttpCompletionOption.ResponseHeadersRead); return (int)r.StatusCode < 500; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
    /// Timing of the stop, written straight from the worker thread (the UI queue may be blocked while the app exits).
    public Action<string>? Trace { get; set; }

    void Set(LinkState s) { State = s; StateChanged?.Invoke(s); }

    /// A previous run may have died with the system proxy on: put it back before anything else.
    public void RecoverFromCrash() => _proxy.Restore();

    public async Task ConnectAsync(StoredServer server, TunnelMode mode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != LinkState.Off) throw new InvalidOperationException("Уже подключено");
            Set(LinkState.Connecting); Current = server; Mode = mode; _connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ConnectionSession? session = null;
            try
            {
                paths.EnsureTemplate();
                var doc = SingboxContracts.Parse("default.json", File.ReadAllText(paths.TemplateFile));
                var bundle = new CoreBundle(paths.CoreDirectory);
                var node = PlanNode.From(server.ToImported(), server.Id);
                if (Masking is { } masking)
                {
                    var notes = new List<string>(); var masked = masking.Mask(node, notes); bool changed = !ReferenceEquals(masked, node); node = masked;
                    var line = masking.TrialLogLine ?? MaskingRuntime.Describe(masking.Current, changed ? 1 : 0, notes); if (line is not null) Log?.Invoke(new SessionEvent(DateTime.Now, "masking", line));
                }
                if (Zapret is { } zapret)
                {
                    if (!zapret.Available) { if (zapret.Required(node)) throw new ZapretException("Не найден winws2.exe: обход Zapret для этого сервера включён, поэтому VPN не запускается"); }
                    else await zapret.PrepareAsync(node, _connectCts.Token);
                }
                var env = new SystemPlanEnvironment(bundle, paths.DataDirectory, Dns);
                bool v6 = ServerIpv6First && UplinkIpv6.Has();
                var pool = node.Core is not (Kvn.Domain.ProtocolCore.SingBox or Kvn.Domain.ProtocolCore.Xray) ? null : PoolProvider?.Invoke().Where(x => x.Id == server.Id || !XrayQuarantined(x)).Select(x => PlanNode.From(x.ToImported(), x.Id)).Select(x => Masking is { } m ? m.Mask(x) : x).ToList();
                var plan = mode == TunnelMode.Tun ? RuntimePlanner.PlanTun(doc, node, env, "default.json", pool, ShareLan, v6) : RuntimePlanner.PlanProxy(doc, node, env, "default.json", pool, v6);
                if (WarpDirectory is { Length: > 0 } warpDir)
                {
                    var profile = Path.Combine(warpDir, WarpDelivery.AccountFile);
                    if (!WarpDelivery.AccountFileReady(profile) || !WarpDelivery.MasqueFileReady(WarpDelivery.MasqueAccountPath(profile))) throw new ArgumentException(WarpNoAccount);
                    WarpPlan.Apply(plan, profile, mode == TunnelMode.Tun, env); _hop = new WarpHopHealth(); _hopClock.Restart();
                    Log?.Invoke(new SessionEvent(DateTime.Now, "warp", $"[warp-entry] вход через WARP: серверов через вход={plan["warp_entry"]!["chained"]}, правил помощников={plan["warp_entry"]!["rerouted"]}, план {plan["warp_entry_millis"]} мс"));
                }
                else _hop = null;
                session = new ConnectionSession(bundle, paths.RuntimeDirectory, Dns);
                session.Event += OnSessionEvent;
                await session.StartAsync(plan, _connectCts.Token);
                if (session.PrunedOutboundTags.Count > 0) QuarantineRefused(plan, session.PrunedOutboundTags, server);
                _session = session; _plan = plan;
                if (mode == TunnelMode.Proxy && ApplySystemProxy) _proxy.Enable("127.0.0.1", session.HttpPort);
                ConnectedAt = DateTime.Now;
                if (plan["clash_api_port"] is JsonValue p && p.TryGetValue<int>(out var clash) && clash > 0)
                {
                    _trafficCts = new CancellationTokenSource(); var token = _trafficCts.Token; _traffic = Task.Run(() => TrafficMonitor.RunAsync(clash, s => Traffic?.Invoke(s), token));
                    History?.StartSession(server.Name, mode == TunnelMode.Tun ? "singbox" : "singbox-proxy");
                    var collector = new ProcessTrafficCollector(); _processes = Task.Run(() => ProcessTrafficMonitor.RunAsync(clash, collector, snaps => { History?.UpdateSession(snaps); ProcessStats?.Invoke(snaps); }, () => History?.SavePeriodic(), token));   // detached from the caller's context: a UI thread that is busy (or closing) must never be needed to stop it
                }
                Set(LinkState.On); Dns.RefreshInBackground(server.Server);
                if (mode == TunnelMode.Tun && Zapret is { Available: true } z2) _ = Task.Run(() => z2.CheckTunnelConflictAsync(TunnelOpensAsync, () => State == LinkState.On && Mode == TunnelMode.Tun && ReferenceEquals(Current, server), () => ZapretConflict?.Invoke()));   // once per TUN connect: is Zapret in the tunnel's way?   // keep the remembered address of this server fresh (at most once per ten minutes)
            }
            catch
            {
                if (session is not null) { session.Event -= OnSessionEvent; await session.DisposeAsync(); }
                _session = null; Current = null; if (Zapret is not null) await Zapret.ReleaseAsync(); Set(LinkState.Off); throw;
            }
        }
        finally { _gate.Release(); }
    }

    void OnSessionEvent(SessionEvent e)
    {
        Log?.Invoke(e);
        if (_hop is { } hop && e.Kind == "log")
        {
            if (hop.Timeline(e.Text, _hopClock.Elapsed.TotalSeconds) is { } step) Log?.Invoke(new SessionEvent(DateTime.Now, "warp", "[warp-entry] " + step));
            if (hop.Observe(e.Text) is { } warning) Notice?.Invoke(warning);
        }
        if (e.Kind == "failed" && State == LinkState.On) _ = Task.Run(async () => { await DisconnectAsync(); Dropped?.Invoke(e.Text); });
    }

    /// The system proxy goes back first and synchronously: a dead proxy left behind is the worst failure (the user has no internet), so nothing may stand in front of it.
    public void RestoreSystemProxy() { if (ApplySystemProxy) _proxy.Restore(); }

    /// Cancels a start in progress, or stops a running tunnel. Safe to call twice. Runs on the thread pool, so a caller that blocks a UI thread on it cannot deadlock it.
    public Task DisconnectAsync() => Task.Run(DisconnectCoreAsync);

    async Task DisconnectCoreAsync()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); void T(string s) => Trace?.Invoke($"стоп: {s} ({clock.ElapsedMilliseconds} мс)");
        _connectCts?.Cancel();
        await _gate.WaitAsync(); T("замок взят");
        try
        {
            if (_session is null) { if (State != LinkState.Off) Set(LinkState.Off); return; }
            Set(LinkState.Stopping);
            _trafficCts?.Cancel(); try { if (_traffic is not null) await _traffic; if (_processes is not null) await _processes; } catch { } _trafficCts = null; _traffic = null; _processes = null; History?.EndSession(); T("счётчик трафика остановлен");
            if (ApplySystemProxy) _proxy.Restore();
            var s = _session; _session = null; s.Event -= OnSessionEvent; await s.DisposeAsync(); T("ядра остановлены");
            Current = null; ConnectedAt = null; if (Zapret is not null) await Zapret.ReleaseAsync(); Set(LinkState.Off); T("готово");
        }
        finally { _gate.Release(); }
    }

    // ---- the Xray pool: servers the core refused stay out of the pool until their settings change (port of `_xray_pool_quarantine`) ----
    readonly Dictionary<string, string> _xrayQuarantine = new();   // server id -> hash of the outbound that was refused
    static string OutboundHash(StoredServer x) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(x.OutboundJson)));
    bool XrayQuarantined(StoredServer x)
    {
        lock (_xrayQuarantine)
        {
            if (!_xrayQuarantine.TryGetValue(x.Id, out var hash)) return false;
            if (hash == OutboundHash(x)) return true;
            _xrayQuarantine.Remove(x.Id); return false;   // the server was edited or refreshed: it may be tried again
        }
    }

    /// The core refused these pool servers at the start: they are quarantined and taken out of the plan. Throws when the refused one is the selected server (the person is told which).
    void QuarantineRefused(JsonObject plan, IReadOnlyList<string> tags, StoredServer selected)
    {
        var byTag = new Dictionary<string, string>(); if (plan["selector_tags"] is JsonObject all) foreach (var kv in all) byTag[kv.Value!.ToString()] = kv.Key;
        var servers = PoolProvider?.Invoke().ToDictionary(x => x.Id) ?? new(); var names = new List<string>(); bool selectedRefused = false;
        foreach (var tag in tags)
        {
            if (!byTag.TryGetValue(tag, out var id)) continue;
            if (servers.TryGetValue(id, out var refused)) lock (_xrayQuarantine) _xrayQuarantine[id] = OutboundHash(refused); else if (id == selected.Id) lock (_xrayQuarantine) _xrayQuarantine[id] = OutboundHash(selected);
            names.Add(servers.TryGetValue(id, out var r) ? (r.Name.Length > 0 ? r.Name : id) : id);
            ((JsonObject)plan["selector_tags"]!).Remove(id); if (plan["xray_sidecar"]?["outbound_pool_tags"] is JsonObject pool) pool.Remove(id);
            if (id == selected.Id) selectedRefused = true;
        }
        if (names.Count == 0) return;
        Log?.Invoke(new SessionEvent(DateTime.Now, "xray-pool", $"[xray-pool] ядро Xray не приняло серверы, они убраны из пула: {string.Join(", ", names.Take(5))}" + (names.Count > 5 ? $" и ещё {names.Count - 5}" : "")));
        if (selectedRefused) throw new ArgumentException($"Xray не принял выбранный сервер «{selected.Name}»: его настройки не подходят текущему ядру. Выберите другой сервер или обновите подписку.");
    }

    /// Switch the running tunnel to another server of the pool without restarting anything: true when it was done; false means the caller must reconnect (the server is not a member of the running front,
    /// the session has no switchable pool, or a Zapret rule is in play: the new server's rule needs the full path). Two paths: the sing-box selector of its own pool (one Clash API call), and the Xray pool
    /// (the balancer is pinned to the other server and sing-box moves to the other relay, see `ConnectionSession.SwitchXrayPoolAsync`).
    public async Task<bool> TrySwitchAsync(StoredServer server, CancellationToken ct = default)
    {
        if (State != LinkState.On || _session is null || _plan is null || _plan["selector_tags"] is not JsonObject tags || tags[server.Id] is not { } tag || _plan["clash_api_port"] is not JsonValue p || !p.TryGetValue<int>(out var clash) || clash <= 0) return false;
        if (Zapret is { } z && !z.IdleForSwitch) return false;
        try
        {
            switch (_plan["outcome"]?.ToString())
            {
                case "native_singbox": await ConnectionSession.SelectOutboundAsync(clash, "proxy", tag.ToString(), ct, 4.0); break;
                case "hybrid_xray_sidecar":
                    var previous = Current is { } now && tags[now.Id] is { } was ? was.ToString() : "";
                    if (!await _session.SwitchXrayPoolAsync(_plan, tag.ToString(), previous, ct)) return false;
                    break;
                default: return false;
            }
        }
        catch (SessionException) { return false; }
        Current = server; return true;
    }

    /// One real request through the running tunnel (the "ping" of the connected server).
    public Task<TimeSpan> ProbeAsync(CancellationToken ct = default) => (_session ?? throw new InvalidOperationException("Не подключено")).ProbeAsync(ct: ct);

    public async ValueTask DisposeAsync() { await DisconnectAsync(); }
}
