using Kvn.Outage;
namespace Kvn.Services;

/// The user's switches that govern what the app does by itself.
/// What the person switched on and how he tuned it (Settings → «Автоматика»): the main switches, and for each automatic way of leaving a server its own switch and numbers. The defaults are the values the app always had.
/// `FastLeave`: a line that was just connected (within `FreshWindowSeconds`) and gives no answer through the tunnel within `FreshAnswerSeconds` is left at once, at most `MaxLinesPerClick` lines per click. `DeadLinkSeconds`: how long a settled line must be silent. `StartFallback`: a line that does not come up is left for the next one (after `NaiveStartSeconds` or `AmneziaStartSeconds` of silence another line is asked beside it, `StartRace`). `ReplaceHandPicked`: a server the person chose is replaced like any other, also after its first minute (issue 16, off by default). `HoldTraffic`: nothing leaves past the VPN while the app restarts the connection of the TUN mode (owner 2026-12-27).
public sealed record SupervisorSettings(bool AutoReconnect = true, bool ReconnectOnNetworkChange = true, bool AutoSwitch = true, int CooldownSeconds = 60,
    bool FastLeave = true, int FreshAnswerSeconds = 5, int FreshWindowSeconds = 60, int MaxLinesPerClick = 3, int DeadLinkSeconds = 15, bool StartFallback = true, int NaiveStartSeconds = 5, int AmneziaStartSeconds = 8, bool ReturnToPick = true, bool ReplaceHandPicked = false, bool HoldTraffic = true);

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
    /// Waiting for the network (owner 2026-12-19 «да»: a connect that failed while the PC had no working network is made again by itself once the network is back): the server to connect to (the person's own pick, not a
    /// spare line the failed click went on to), when the safety retry is due and its pause (1, 2, 4, 8, 10 minutes: Windows' verdict can be wrong, so the app also tries now and then by itself).
    StoredServer? _retryTarget; DateTime _retryDue = DateTime.MaxValue; TimeSpan _retryPause; bool _noNetLogged;
    /// Whether the network can carry a tunnel now (tests replace it): false = no adapter with a gateway, or Windows sees no internet.
    public Func<bool> NetworkUp { get; set; } = () => !NetworkConnectivity.Down();
    /// The first pause of the safety retry while waiting for the network; tests shorten it.
    public TimeSpan RetryFirstPause { get; set; } = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan RetryMaxPause = TimeSpan.FromMinutes(10);
    /// The app is waiting for the network to connect by itself (the window shows «Жду сеть…», a click cancels it).
    public bool WaitingForNetwork => _retryOnNetwork;
    public event Action<bool>? WaitingChanged;
    /// The wait is for the servers, not for the network: the connection worked, was lost and could not be brought back at once.
    public bool WaitingForServer => _retryOnNetwork && _retryServer;
    /// A connection that has worked is never given up by the program itself (2026-12-31, the twin of `VpnRecoveryPolicy` on Android: a short loss of the network ended the VPN for good and nobody noticed). It is tried again after 4 s, 8 s … 5 minutes
    /// and at once when the network changes, until it works or the person ends it. A first connect of the person that fails still ends with its error.
    public TimeSpan ServerFirstPause { get; set; } = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan ServerMaxPause = TimeSpan.FromMinutes(5);
    bool _retryServer, _wasUp;
    /// What failed lately (out of the candidate list for 1, 5, then 10 minutes) and the fresh window of the line just connected (owner 2026-11-29, a port of the Python 0.8.143/0.8.144 fast failover).
    readonly LineBook _book = new(); DateTime _freshFrom = DateTime.MinValue, _freshUntil = DateTime.MinValue; int _freshLeaves;
    public LineBook Book => _book;
    /// The way back to the person's own server after a failure leave (owner 2026-12-11); kept in the library across restarts.
    readonly FailbackPlan _failback = new(); readonly QuietMoment _quiet = new(); bool _returnWaitTold;
    /// Nothing that a person would miss goes through the VPN (`QuietMoment`): the program asks before a restart of its own, a silent update too.
    public bool Quiet => QuietNow();
    /// Something goes through the VPN that a restart would cut: a call, a page, a download. The person is asked before a setting is applied (owner 2026-12-31).
    public bool Busy { get { lock (_quiet) return _quiet.Busy(Environment.TickCount64); } }
    bool QuietNow() { lock (_quiet) return _quiet.Quiet(Environment.TickCount64); }
    public FailbackPlan Failback => _failback;
    /// Checks the person's own server from the person's own network (a real request through its native core, outside the tunnel): (answered, what the journal says). Null = no way back.
    public Func<StoredServer, CancellationToken, Task<(bool Ok, string Detail)>>? ReturnProbe { get; set; }
    /// How often the way back looks at the clock while a check is pending but not due yet (tests shorten it); while nothing is pending the loop sleeps until a failure leave wakes it.
    public TimeSpan FailbackPoll { get; set; } = TimeSpan.FromMinutes(1);
    readonly SemaphoreSlim _failbackWake = new(0, 1);
    void WakeFailback() { try { if (_failbackWake.CurrentCount == 0) _failbackWake.Release(); } catch (SemaphoreFullException) { } }
    /// The reason of the switch back, as the toast and the journal show it.
    public const string ReturnReason = "ваш сервер снова отвечает";
    /// The probe period of a fresh line (the check is looked at often during its first minute); tests shorten it.
    public TimeSpan FreshProbeEvery { get; set; } = TimeSpan.FromSeconds(1.5);
    /// Timings of the loops; tests shorten them.
    public TimeSpan NetworkPoll { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan ProbeHealthy { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ProbeFailing { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan SameServerDelay { get; set; } = TimeSpan.FromSeconds(2);

    public event Action<string>? Log;
    /// The server of the running session went silent (owner 2026-12-22): requests through the tunnel have failed for `DeadLinkSeconds`, whatever the switches say about replacing it. Once per silence, after the dials to it are held back; the
    /// rules are `Kvn.Outage.OutageWatch`. Null = it answers again, or the session is over.
    public event Action<ServerSilence?>? SilenceChanged;
    /// `Answered`: the server carried at least one request in this connection before it went silent. A VLESS line counts as connected before its server says anything, so a line left in its first minute may never have worked at all.
    public sealed record ServerSilence(StoredServer Server, ServerCheck Check, TimeSpan Down, bool Leaving, bool Answered = false, string Code = "") { public bool Local => Code == LocalTrouble; }
    /// Why no request through the tunnel is answered, for the report (it was empty until 1.0.37 whenever the server itself took a connection): the way between the front of the tunnel and the client of the server is broken on this PC; sites open and the
    /// DNS through the tunnel is silent; the server is there and nothing comes through it.
    public const string LocalTrouble = "LOCAL_TUNNEL_BROKEN", DnsSilent = "TARGET_DNS_NO_ANSWER", NoData = "TARGET_NO_DATA"; static readonly TimeSpan WhyWait = TimeSpan.FromSeconds(6);
    /// `Slow`: a site opened after three seconds, so the DNS of the core had no chance inside its own limit and the line is alive.
    async Task<(string Code, bool Slow)> WhyAsync(CancellationToken ct)
    {
        try
        {
            var client = _conn.ClientAnswersAsync(WhyWait, ct); var site = await _conn.FirstSiteAsync(WhyWait + SlowAnswer, ct); if (site is { } took) return (DnsSilent, took >= SlowAnswer);
            return (await client == true ? LocalTrouble : NoData, false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return (NoData, false); }
    }
    Task<(string Code, bool Slow)>? _whyTask; DateTime? _whyOf;
    DateTime _localRestart = DateTime.MinValue; static readonly TimeSpan LocalRestartEvery = TimeSpan.FromMinutes(10);
    /// The server is well and our own part is not: the connection starts again with the same server. False = done lately, then the ordinary rules go on.
    async Task<bool> RestartForLocalTroubleAsync(StoredServer server, TimeSpan down, CancellationToken ct)
    {
        if (DateTime.UtcNow - _localRestart < LocalRestartEvery || !_settings().AutoReconnect) return false; _localRestart = DateTime.UtcNow;
        SilenceChanged?.Invoke(new ServerSilence(server, ServerCheck.Answered, down, Leaving: true, Answered: _worked == server.Id, Code: LocalTrouble));
        await _busy.WaitAsync(ct);
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != server.Id) return true;
            Log?.Invoke($"[supervisor] «{server.Name}» отвечает своему клиенту, а запросы через туннель до него не доходят: сервер ни при чём, запускаю соединение заново"); _linkDownSince = null;
            using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(server, _mode, ct, Reports.AttemptBlock.Restart); BeginWarmup(server);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[supervisor] повторный запуск не удался: " + e.Message); await SwitchNextLocked("сервер не поднимается"); }
        finally { _busy.Release(); }
        return true;
    }
    /// The line that answered since it was connected (its id): set by a request through the tunnel, or by the connect itself where the core proves the server at the start (NaiveProxy, Hysteria2, Amnezia).
    string _worked = "";
    static bool ProvenAtStart(StoredServer s) => Kvn.Runtime.PlanNode.From(s.ToImported(), s.Id).Core is Kvn.Domain.ProtocolCore.Naive or Kvn.Domain.ProtocolCore.Hysteria or Kvn.Domain.ProtocolCore.Amnezia;
    public ServerSilence? Silence { get; private set; }
    /// The computer itself lost its network under a running session: when the session began a card had an address and a gateway, now none has (the cable is out, Wi-Fi is off). Asked before a server is blamed (owner 2026-12-25: the link of
    /// the cable dropped three times in a minute, and the program said «the server does not answer»). Only what the cards say: the word of Windows about the internet rests on a request to Microsoft that some networks close.
    /// A connection without a gateway of its own (PPPoE) had none at the start either, so it is never called lost.
    public Func<bool> NetworkGone { get; set; }
    public bool NoNetwork { get; private set; }
    /// (lost, works): the network is gone; it is back and a request came through the tunnel; it is back and nothing is proven yet (false, false).
    public event Action<bool, bool>? NetworkLostChanged;
    void SetNoNetwork(bool lost, bool works = false)
    {
        if (NoNetwork == lost) return; NoNetwork = lost;
        Log?.Invoke(lost ? "[network] у компьютера нет сети: ни у одной сетевой карты нет адреса и шлюза. Сервер ни при чём, жду сеть" : works ? "[network] сеть вернулась, запрос через туннель прошёл" : "[network] сеть вернулась или соединение закончилось");
        NetworkLostChanged?.Invoke(lost, works);
    }
    /// A request through the tunnel really came back through this server: once after a connect and once after every failure. (A finished connect proves nothing: Xray dials the server with the first request.)
    public event Action<StoredServer>? LineAnswered;
    string _answeredBy = "";
    /// The ids of the lines that do not connect from this PC (`Servers.LineMarkStore`): never taken by themselves.
    public Func<IReadOnlyList<StoredServer>, IReadOnlySet<string>>? MarkedLines { get; set; }
    /// How much of the load the service wants on a line (`LineWeights`); null = said nothing.
    public Func<StoredServer, int?>? LineWeight { get; set; }
    /// The lines only the person may choose (`LineNote.ByHand`): never the next server, even when nothing else answers.
    public Func<StoredServer, bool>? OnlyByHand { get; set; }
    IReadOnlySet<string>? Skipped(IReadOnlyList<StoredServer> servers)
    {
        var marked = MarkedLines?.Invoke(servers); if (OnlyByHand is not { } byHand || !servers.Any(byHand)) return marked;
        return servers.Where(byHand).Select(s => s.Id).Concat(marked ?? (IEnumerable<string>)Array.Empty<string>()).ToHashSet();
    }
    static readonly TimeSpan ServerCheckTimeout = TimeSpan.FromSeconds(8);
    readonly OutageWatch _outage = new();

    async Task HoldSilentAsync(OutageStep step, StoredServer server, TimeSpan down, string code, CancellationToken ct)
    {
        if (step is not (OutageStep.Begin or OutageStep.HoldAgain)) return;
        await _conn.PauseServerDialsAsync(); if (step == OutageStep.HoldAgain) { _outage.PlanCheck(DateTime.UtcNow); return; }
        var check = await _conn.CheckServerAsync(ServerCheckTimeout, ct); if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != server.Id) return;
        if (NetworkGone()) { _outage.Reset(); _linkDownSince = null; SetNoNetwork(true); return; }   // the network went away while the server was being checked
        SetNoNetwork(false); _outage.PlanCheck(DateTime.UtcNow); Silence = new ServerSilence(server, check, down, Leaving: false, Answered: _worked == server.Id, Code: code);
        Log?.Invoke($"[supervisor] сервер «{server.Name}» молчит {down.TotalSeconds:0} с: {_probeWhy}; проверка самого сервера: {check switch { ServerCheck.NoConnection => "не открывается соединение", ServerCheck.NoHandshake => "соединение открывается, TLS обрывается", ServerCheck.Answered => "TLS отвечает, данные не идут", _ => "не проводилась" }}{(_conn.ServerDialsPaused ? "; новые подключения к нему остановлены" : "")}");
        SilenceChanged?.Invoke(Silence);
    }
    readonly SilentLineReader _silentLine = new();
    /// Every reading of the connections (the app takes it anyway, every two seconds): programs that only wait for a first byte say sooner than the request of the app, and beside a running download only they say it.
    void OnConnections(System.Text.Json.JsonElement root)
    {
        if (!_desired || _conn.State != LinkState.On || _lastTarget is not { } line) return;
        SilentLineAlarm? alarm, sick; lock (_silentLine) { alarm = _silentLine.Observe(root, line.Id, _conn.IsOfMainServer, Environment.TickCount64); sick = _silentLine.Sick; }
        if (sick is not null) _ = Task.Run(async () => { try { await OnSickExitAsync(sick, line, _cts.Token); } catch (OperationCanceledException) { } catch (Exception e) { Log?.Invoke("[supervisor] выход сервера: " + e.Message); } });
        if (alarm is not null) _ = Task.Run(async () => { try { await OnSilentLineAsync(alarm, line, _cts.Token); } catch (OperationCanceledException) { } catch (Exception e) { Log?.Invoke("[supervisor] молчащая линия: " + e.Message); } });
    }

    async Task OnSilentLineAsync(SilentLineAlarm alarm, StoredServer line, CancellationToken ct)
    {
        var now = DateTime.UtcNow; if (NoNetwork || InFresh(now) || _outage.Silent || !(alarm.LineCarries ? _conn.CanOpenBeside : _conn.CanRenewServerConnection)) return;
        Log?.Invoke($"[supervisor] соединений без единого байта ответа: {alarm.Waiting.Count} (адресов: {alarm.Destinations}), {(alarm.LineCarries ? "старая загрузка идёт" : "вниз ничего нет")} {alarm.SilentForMs / 1000} с");
        await _busy.WaitAsync(ct);
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != line.Id || _switchGate.CurrentCount == 0) return;
            if (!alarm.LineCarries) { if (NetworkGone()) return; _probeWhy = "программы не получают ответа"; await RenewStuckConnectionAsync(false, now, ct); return; }
            if (now < _renewNext) return; _renewNext = now + RenewEvery;
            if (await _conn.OpenBesideAsync(ct)) { await _conn.CloseConnectionsAsync(alarm.Waiting, ct); return; }
            // the server takes no new connection either: another line, under the ordinary switches (a line picked by hand stays unless the person allowed it)
            var s = _settings(); if (NetworkGone() || !s.AutoSwitch || !s.AutoReconnect || Held(s) || _exhausted || now - _lastSwitch < TimeSpan.FromSeconds(s.CooldownSeconds)) { NoteKept("новые соединения без ответа, замена не разрешена или уже была", false); return; }
            await SwitchNextLocked("новые соединения остаются без ответа");
        }
        finally { _busy.Release(); }
    }

    /// Which server a line ends at (`server_id` of the service); null = unknown. Lines of one server share its exit, whatever entry they have.
    public Func<StoredServer, string?>? ExitOf { get; set; }
    public const string SickExitReason = "сервер теряет новые соединения";
    /// Part of the new connections dies at the exit of this line (`SickExit`). Three sites are asked through the line; when two say nothing, new connections go over to a line of another server that answers. What is open and works lives on.
    async Task OnSickExitAsync(SilentLineAlarm alarm, StoredServer line, CancellationToken ct)
    {
        bool Allowed() { var s = _settings(); return !NoNetwork && !_outage.Silent && !InFresh(DateTime.UtcNow) && s.AutoSwitch && s.AutoReconnect && !Held(s) && !_exhausted && DateTime.UtcNow - _lastSwitch >= TimeSpan.FromSeconds(s.CooldownSeconds) && _desired && _conn.State == LinkState.On && _lastTarget?.Id == line.Id; }
        if (!Allowed()) return; int sites = Kvn.Cores.CheckSites.Now.Count, most = SickExit.SilentOf(sites), silent = await _conn.SilentSitesAsync(SickExit.CheckWait, ct);
        Log?.Invoke($"[supervisor] новых соединений без ответа: {alarm.Waiting.Count}, разных сайтов: {alarm.Destinations}, остальное идёт; из проверочных сайтов ({sites}) молчат {silent}"); if (silent < most || NetworkGone()) return;
        await Task.Delay(SickExit.AgainAfter, ct); if (!Allowed()) return; silent = await _conn.SilentSitesAsync(SickExit.CheckWait, ct); Log?.Invoke($"[supervisor] вторая проверка: молчат {silent} из {sites}"); if (silent < most || NetworkGone()) return;
        var exit = ExitOf?.Invoke(line); HashSet<string> same; lock (_lib.State) same = _lib.State.Servers.Where(x => x.Id == line.Id || exit is not null && ExitOf!(x) == exit).Select(x => x.Id).ToHashSet();
        if (await SpareAnswersAsync(line, ct, same) is not { } by) { Log?.Invoke("[supervisor] выход сервера теряет соединения, но другой сервер не ответил: остаюсь"); return; }
        await _busy.WaitAsync(ct);
        try
        {
            if (!Allowed() || _switchGate.CurrentCount == 0) return; foreach (var id in same) _book.KeepOut(id, DateTime.UtcNow + SickExit.Out);
            if (!await _conn.TrySwitchAsync(by, ct, keepOpen: true)) { await SwitchNextLocked(SickExitReason, to: by); return; }
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {SickExitReason} → {by.Name}: новые соединения идут через него, открытые не обрываются"); Switched?.Invoke(by, SickExitReason);
            _lib.Select(by.Id); NoteLeftFailed(line, by); _lastTarget = by; BeginWarmup(by); await _conn.CloseConnectionsAsync(alarm.Waiting, ct);
        }
        finally { _busy.Release(); }
    }

    DateTime _renewNext = DateTime.MinValue; public static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(60);
    /// The first thing done about a settled NaiveProxy line that went silent: a new connection to the same server, before the line is judged. Only when nothing flows (the caller has checked) and at most once a minute, so a line that is
    /// really dead is left or held on the ordinary limit.
    async Task<bool> RenewStuckConnectionAsync(bool fresh, DateTime now, CancellationToken ct)
    {
        if (fresh || now < _renewNext || !_conn.CanRenewServerConnection) return false;
        _renewNext = now + RenewEvery;
        try { if (!await _conn.RenewServerConnectionAsync(ServerCheckTimeout, ct)) return false; }
        catch (Exception e) when (!ct.IsCancellationRequested) { Log?.Invoke("[supervisor] новое соединение с сервером не открылось: " + e.Message); return false; }
        Log?.Invoke($"[supervisor] проверка через туннель не прошла ({_probeWhy}), сам сервер отвечает: застрявшее соединение заменено новым"); return true;
    }
    void ClearSilence(string? why) { _outage.Reset(); if (Silence is not { } was) return; Silence = null; if (why is not null) Log?.Invoke($"[supervisor] сервер «{was.Server.Name}» снова отвечает: {why}"); SilenceChanged?.Invoke(null); }

    /// While the dials to a silent server are held back: true = they are let through again and the request through the tunnel decides next.
    async Task<bool> HeldTickAsync(CancellationToken ct)
    {
        if (!_outage.CheckDue(DateTime.UtcNow)) return false;
        if (!_outage.OnCheck(await _conn.CheckServerAsync(ServerCheckTimeout, ct), DateTime.UtcNow)) { await _conn.PauseServerDialsAsync(); return false; }   // the hold of the core runs out by itself: prolong it
        if (await _conn.ResumeServerDialsAsync(ct)) return true;
        _outage.PlanCheck(DateTime.UtcNow); return false;
    }
    /// The app switched to another server by itself: (the new server, why).
    public event Action<StoredServer, string>? Switched;
    /// The app left a server that said nothing: (it, the new one, since when it was silent). For the person's own history of breaks.
    public event Action<StoredServer, StoredServer, DateTime>? LeftSilent;
    DateTime? _silentFrom;
    /// The app gave up (nothing left to try): tell the user.
    public event Action<string>? GaveUp;

    public ConnectionSupervisor(ConnectionService conn, Library lib, Func<SupervisorSettings> settings, Func<string, ServerHealth?>? health = null)
    {
        _conn = conn; _lib = lib; _settings = settings; _health = health ?? (_ => null); NetworkNow = () => NetworkFingerprint.Current(_conn.TunInterface); NetworkGone = () => _fingerprint.Length > 0 && NetworkNow().Length == 0;
        _conn.HotNaive = () => { lock (_lib.State) return _lib.State.Servers.ToList(); };
        _conn.Dropped += OnDropped; _conn.ConnectionsRead += (root, _, _) => OnConnections(root); _conn.Traffic += t => { _downBps = t.DownBps; lock (_quiet) _quiet.Note((t.DownBps + t.UpBps) / 8, Environment.TickCount64); };        lock (_lib.State) _failback.Restore(_lib.State.PickedServerId, _lib.State.PickLeftAt, _lib.State.PickAwayOn, DateTime.UtcNow);
        _ = Task.Run(() => ProbeLoopAsync(_cts.Token)); _ = Task.Run(() => NetworkLoopAsync(_cts.Token)); _ = Task.Run(() => FailbackLoopAsync(_cts.Token));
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
    async Task ConnectCoreAsync(StoredServer server, TunnelMode mode, bool manual, CancellationToken ct, bool fromRetry = false)
    {
        var pick = server; if (!fromRetry) StopWaiting(); if (manual) _wasUp = false;
        try
        {
            for (int lines = 1; ; lines++)
            {
                _startLine = lines; _spareLine = lines > 1;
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
                        StoredServer? next; if (e is OvertakenException { By: var by }) { if (!_desired) throw new OperationCanceledException(); next = by; _ = RefreshAfterFailureAsync(server, CancellationToken.None); }   // the line that has just answered, nothing to wait for
                        else { await RefreshAfterFailureAsync(server, ct); next = NextSpare(server); }
                        if (next is null) throw;
                        var pause = _book.NoteFailure(server.Id, DateTime.UtcNow);
                        Log?.Invoke($"[start-fallback] {server.Name}: {e.Message} — вне очереди на {pause.TotalMinutes:0} мин, подключаюсь к {next.Name} (линия {lines + 1} из {LineFailover.StartFallbackLines})");
                        Switched?.Invoke(next, "сервер не поднимается"); _lib.Select(next.Id); NoteLeftFailed(server, next); server = next; manual = false;
                        break;
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException && (WaitIfNoNetwork(pick, mode, "подключение не удалось: " + e.Message) || !fromRetry && KeepTrying("подключение не удалось: " + e.Message, e))) { throw; }   // the person still sees why it failed, and the window then shows «Жду сеть…»
        finally { _startLine = LineFailover.StartFallbackLines; _spareLine = false; }   // any other connect (a restart of the same line, a network change) keeps the full wait
    }

    /// After a failure: when the network is down (and the person lets the app reconnect by itself), the wish to be connected is kept and the app waits for the network. False = the network is up, the failure is the server's.
    bool WaitIfNoNetwork(StoredServer target, TunnelMode mode, string why)
    {
        var s = _settings(); if (!s.AutoReconnect || !s.ReconnectOnNetworkChange || NetworkUp()) return false;
        bool first = !_retryOnNetwork || _retryServer; _retryServer = false; _desired = true; _mode = mode; _lastTarget ??= target; _retryTarget = target;
        if (first) { _retryPause = RetryFirstPause; _retryOnNetwork = true; } else _retryPause = TimeSpan.FromTicks(Math.Min(RetryMaxPause.Ticks, _retryPause.Ticks * 2));
        _retryDue = DateTime.UtcNow + _retryPause;
        Log?.Invoke($"[network] сети нет ({why}): подключусь к «{target.Name}» сам, когда она вернётся (или попробую через {_retryPause.TotalMinutes:0} мин)");
        if (first) WaitingChanged?.Invoke(true);
        return true;
    }

    /// The servers failed on a working network: true = the wish to be connected is kept. An open connection to a silent server is left to `OutageWatch`, which waits for its answer.
    bool KeepTrying(string why, Exception? error = null)
    {
        if (!_wasUp || !_settings().AutoReconnect || _lastTarget is not { } last || error is Kvn.Cores.CoreMissingException or ArgumentException or System.Text.Json.JsonException) return false;
        if (_conn.State == LinkState.On) return true;
        bool first = !WaitingForServer; _desired = true; ResetCycle(false);
        string picked; lock (_failback) picked = _failback.PickId; lock (_lib.State) _retryTarget = _lib.State.Servers.FirstOrDefault(x => x.Id == picked) ?? last;
        _retryPause = first ? ServerFirstPause : TimeSpan.FromTicks(Math.Min(ServerMaxPause.Ticks, _retryPause.Ticks * 2)); _retryDue = DateTime.UtcNow + _retryPause; _retryServer = _retryOnNetwork = true;
        Log?.Invoke($"[supervisor] {why}: VPN остаётся включённым, подключусь к «{_retryTarget.Name}» через {_retryPause.TotalSeconds:0} с или при смене сети");
        if (first) WaitingChanged?.Invoke(true);
        return true;
    }

    void StopWaiting()
    {
        if (!_retryOnNetwork) return;
        _retryOnNetwork = _retryServer = false; _retryTarget = null; _retryDue = DateTime.MaxValue; WaitingChanged?.Invoke(false);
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
    int _startLine = 1; bool _spareLine;   // _spareLine: the start has gone past the line that was chosen
    /// How long the line has its start for itself before a spare one is asked beside it (`StartRace`); null = it is not raced: the start of its core does not touch the server, there is nobody to ask, or it is the last line of the click.
    public TimeSpan? HeadStart(StoredServer server)
    {
        var s = _settings(); if (ReturnProbe is null || !s.AutoSwitch || !s.AutoReconnect || !s.StartFallback || _startLine >= Math.Clamp(s.MaxLinesPerClick, 1, 5) || !ProvenAtStart(server) || NextSpare(server) is null) return null;
        return TimeSpan.FromSeconds(Kvn.Runtime.PlanNode.From(server.ToImported(), server.Id).Core == Kvn.Domain.ProtocolCore.Amnezia ? Math.Clamp(s.AmneziaStartSeconds, 3, 40) : Math.Clamp(s.NaiveStartSeconds, 2, 30));
    }

    StoredServer? NextSpare(StoredServer from, IReadOnlySet<string>? asked = null)
    {
        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList(); if (servers.Count < 2) return null;
        var skipped = Skipped(servers); if (asked is { Count: > 0 }) skipped = asked.Concat(skipped ?? (IEnumerable<string>)Array.Empty<string>()).ToHashSet();
        return PickNext(servers, from.Id, _health, _book, marked: skipped, weight: LineWeight);
    }

    /// How long a spare line gets to answer before the next one is asked.
    public static readonly TimeSpan SpareWait = TimeSpan.FromSeconds(10), SlowAnswer = TimeSpan.FromSeconds(3);
    /// Nobody answered beside this line (its id): the spare ones are asked again after 30 s, then ever more rarely, up to every five minutes. Without it the app would sit on a dead server after a short trouble of the network.
    string _noneAnswered = ""; DateTime _askNext; TimeSpan _askPause;
    void NoteNoneAnswered(string line) { _askPause = _noneAnswered == line ? TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(5).Ticks, _askPause.Ticks * 2)) : TimeSpan.FromSeconds(30); _noneAnswered = line; _askNext = DateTime.UtcNow + _askPause; }
    async Task<bool> AskSparesAgainAsync(StoredServer line, CancellationToken ct)
    {
        if (_noneAnswered != line.Id) { _noneAnswered = ""; return false; }
        var s = _settings(); if (DateTime.UtcNow < _askNext || !s.AutoSwitch || !s.AutoReconnect || !s.FastLeave) return false;
        if (await SpareAnswersAsync(line, ct) is not { } by) { NoteNoneAnswered(line.Id); return false; }
        await _busy.WaitAsync(ct);
        try { if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != line.Id || _noneAnswered != line.Id || _switchGate.CurrentCount == 0) return false; _linkDownSince = null; await SwitchNextLocked("линия молчит: нет ответа через туннель", ignoreHold: true, to: by); return true; }
        finally { _busy.Release(); }
    }
    /// The first spare line that answers a real request through its own core, outside the tunnel; null = none of three did, which says it is the network and not the line. A spare that says nothing is not shelved: it was only asked.
    async Task<StoredServer?> SpareAnswersAsync(StoredServer line, CancellationToken ct, IReadOnlySet<string>? but = null)
    {
        if (ReturnProbe is not { } ask) return null; var asked = new HashSet<string>(but ?? new HashSet<string>());
        for (int n = 0; n < LineFailover.StartFallbackLines && NextSpare(line, asked) is { } spare; n++)
        {
            asked.Add(spare.Id); (bool Ok, string Detail) answer; using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(SpareWait);
            try { answer = await ask(spare, limit.Token); } catch (Exception e) when (!ct.IsCancellationRequested) { answer = (false, e is OperationCanceledException ? $"нет ответа за {SpareWait.TotalSeconds:0} с" : e.GetType().Name); }
            Log?.Invoke($"[start-race] «{line.Name}» молчит, спросил «{spare.Name}»: {(answer.Ok ? "ответил, " : "не ответил, ")}{answer.Detail}"); if (answer.Ok) return spare;
        }
        return null;
    }

    /// A fresh line gave no answer to its request: it keeps being asked, with a longer wait, and spare lines are asked beside it. Whoever answers first is right; nobody = the line stays.
    async Task<(bool Alive, StoredServer? By)> AskBesideAsync(StoredServer line, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Again()
        {
            while (_downBps < IdleBps)
            {
                // A site that opens after three seconds is a slow line, and there the DNS of the core has no chance inside its own limit; a site that opens at once while the DNS says nothing is a line on which no new site opens.
                try { if (await _conn.FirstSiteAsync(SpareWait, stop.Token) is { } took) { if (took >= SlowAnswer) return; await _conn.ProbeAsync(stop.Token, SpareWait); return; } }
                catch (Exception) when (!stop.IsCancellationRequested) { }
                await Task.Delay(ProbeFailing, stop.Token);
            }
        }
        var own = Again(); var spare = SpareAnswersAsync(line, stop.Token);
        try { if (await Task.WhenAny(own, spare) == own) { await own; return (true, null); } var by = await spare; if (by is null) await Task.WhenAny(own, Task.Delay(SpareWait, stop.Token));   // the spare ones may refuse at once: this line still gets its time
            return own.IsCompletedSuccessfully ? (true, null) : (false, by); }
        finally { stop.Cancel(); }
    }

    bool StartFallbackPossible(Exception e, int lines)
    {
        if (e is OvertakenException) return true;
        var s = _settings(); if (!s.AutoSwitch || !s.AutoReconnect || !s.StartFallback || lines >= Math.Clamp(s.MaxLinesPerClick, 1, 5)) return false;
        if (!(e is Kvn.Cores.SessionException { Kind: not ("FamilyUnavailable" or Kvn.Cores.LocalPortFailure.Kind) } || e is Kvn.Cores.BootstrapDnsException)) return false;
        lock (_lib.State) return _lib.State.Servers.Count >= 2;
    }

    async Task ConnectOnceAsync(StoredServer server, TunnelMode mode, bool manual, CancellationToken ct)
    {
        if (manual) { ResetCycle(true); _manualHold = true; NotePersonConnected(server); }
        _desired = true; _mode = mode; _lastTarget = server;
        var trigger = _spareLine ? Reports.AttemptBlock.Fallback : manual ? Reports.AttemptBlock.User : Reports.AttemptBlock.Restart;
        if (HeadStart(server) is { } head)
        {
            var watch = new StartWatch(ct);
            var end = await StartRace.RunAsync(async stop => { await watch.Asked.WaitAsync(stop); await Task.Delay(head, stop); }, own => _conn.ConnectAsync(server, mode, own, trigger, watch), () => watch.Accepted, stop => watch.Accepted ? Task.FromResult<StoredServer?>(null) : SpareAnswersAsync(server, stop), ct);
            if (end.By is { } by) throw new OvertakenException(by);
        }
        else await _conn.ConnectAsync(server, mode, ct, trigger);
        BeginWarmup(server); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface);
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
            StopWaiting();
            if (manual) { ResetCycle(true); _manualHold = true; NotePersonConnected(server); }
            _desired = true; _mode = mode; _lastTarget = server;
            if (await _conn.TrySwitchAsync(server, mineCts.Token)) { BeginWarmup(server); Log?.Invoke($"переключено без перезапуска: {server.Name}"); return; }
            using var hold = _conn.State == LinkState.Off ? null : HoldTraffic(mode); await _conn.DisconnectAsync(); await ConnectCoreAsync(server, mode, false, mineCts.Token);
        }
        finally { _switchGate.Release(); lock (_switchLock) { if (ReferenceEquals(_switchCts, mineCts)) _switchCts = null; } mineCts.Dispose(); }
    }

    public Task DisconnectAsync() { _desired = _wasUp = false; StopWaiting(); return _conn.DisconnectAsync(); }

    /// The list was refreshed and the selected server has other settings or is gone from it: the running connection still works with the old ones, so the restart waits until nobody would notice it (`QuietMoment`). A call was cut by the hourly refresh until
    /// 1.0.41. Over without a restart when the connection ends, moves to another server or is restarted for another reason. Told once.
    public async Task<bool> WhenQuietAsync(CancellationToken ct = default)
    {
        var line = _conn.Current; var since = _conn.ConnectedAt; if (line is null || _conn.State != LinkState.On) return false; if (Interlocked.Exchange(ref _waitingForQuiet, 1) != 0) return false; bool told = false;
        try
        {
            while (true)
            {
                if (_conn.State != LinkState.On || !ReferenceEquals(_conn.Current, line) || _conn.ConnectedAt != since) return false; if (QuietNow()) return true;
                if (!told) { told = true; Log?.Invoke("[supervisor] новым настройкам нужно переподключение: сделаю его, когда через VPN минуту ничего не будет передаваться"); }
                using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token); await Task.Delay(QuietPoll, both.Token);
            }
        }
        finally { Volatile.Write(ref _waitingForQuiet, 0); }
    }
    int _waitingForQuiet; public TimeSpan QuietPoll { get; set; } = TimeSpan.FromSeconds(5);

    /// Restart the connection on `server` by the app's own decision (the selected server changed in a refreshed subscription): not a manual choice, nothing is pinned.
    public Task ReconnectAsync(StoredServer server, TunnelMode mode, CancellationToken ct = default) => Task.Run(() => ReconnectCoreAsync(server, mode, ct));
    async Task ReconnectCoreAsync(StoredServer server, TunnelMode mode, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        StopWaiting();
        try { _desired = true; _mode = mode; _lastTarget = server; NoteMoved(server); using var hold = HoldTraffic(mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(server, mode, ct, Reports.AttemptBlock.Restart); BeginWarmup(server); _fingerprint = NetworkFingerprint.Current(_conn.TunInterface); }
        catch (Exception e) when (e is not OperationCanceledException && (WaitIfNoNetwork(server, mode, "переподключение не удалось: " + e.Message) || KeepTrying("переподключение не удалось: " + e.Message, e))) { throw; }
        finally { _busy.Release(); }
    }

    /// Around every restart the app makes under a running connection of the TUN mode: between two adapters nothing leaves past the VPN (`TrafficHold`). Not around the first connect (nothing was protected yet) and not after the person ended the connection.
    IDisposable? HoldTraffic(TunnelMode mode) => mode == TunnelMode.Tun && _settings().HoldTraffic ? _conn.HoldTraffic() : null;

    /// The person chose this server and did not allow replacing such a one («Менять и выбранный вручную»). Asked at every decision, so the switch counts for a running connection too.
    bool Held(SupervisorSettings s) => _manualHold && !s.ReplaceHandPicked;

    /// Re-enabling the automatic switching releases the pin of a manually chosen server.
    public void AutoSwitchToggled(bool enabled) { if (enabled) { _manualHold = false; ResetCycle(true); } else ResetCycle(false); }

    void ResetCycle(bool cooldown) { _linkDownSince = null; _attempts = 0; _freshLeaves = 0; _exhausted = false; if (cooldown) _lastSwitch = DateTime.MinValue; }
    void BeginWarmup(StoredServer s) { _wasUp = true; ClearSilence(null); _noneAnswered = ""; _worked = ProvenAtStart(s) ? s.Id : ""; var now = DateTime.UtcNow; _warmupUntil = now + (IsUdp(s) ? UdpWarmup : Warmup); _freshFrom = now + LineFailover.FreshFrom; _freshUntil = now + TimeSpan.FromSeconds(Math.Clamp(_settings().FreshWindowSeconds, 15, 300)); _linkDownSince = null; }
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
    /// With `weight` (`LineWeights`): a full line only when no other line is left (a full line of ANOTHER entry still goes before a line of the entry that just failed), and lines with a weight are drawn at random in proportion to it.
    public static StoredServer? PickNext(IReadOnlyList<StoredServer> servers, string currentId, Func<string, ServerHealth?> health, LineBook? book = null, DateTime? now = null, IReadOnlySet<string>? marked = null, Func<StoredServer, int?>? weight = null, Random? rng = null)
    {
        if (marked is { Count: > 0 }) servers = servers.Where(s => s.Id == currentId || !marked.Contains(s.Id)).ToList();   // a line with the red mark is never taken by itself, only by hand (owner 2026-12-22)
        if (weight is null || !servers.Any(s => weight(s) is not null)) return PickAmong(servers, currentId, health, book, now, null, null);
        var open = PickAmong(servers.Where(s => s.Id == currentId || weight(s) != 0).ToList(), currentId, health, book, now, weight, rng);
        var failedEntry = book is null ? null : LineFailover.EntryKey(servers.FirstOrDefault(s => s.Id == currentId)?.Server);
        if (open is not null && open.Id != currentId && (failedEntry is null || LineFailover.EntryKey(open.Server) != failedEntry)) return open;
        var full = PickAmong(servers.Where(s => s.Id == currentId || weight(s) == 0).ToList(), currentId, health, book, now, null, null);
        return full is not null && full.Id != currentId && (open is null || LineFailover.EntryKey(full.Server) != failedEntry) ? full : open ?? full;
    }

    static StoredServer? PickAmong(IReadOnlyList<StoredServer> servers, string currentId, Func<string, ServerHealth?> health, LineBook? book, DateTime? now, Func<StoredServer, int?>? weight, Random? rng)
    {
        if (servers.Count == 0) return null;
        bool drawn = weight is not null && servers.Any(s => weight(s) > 0); List<StoredServer> Order(IEnumerable<StoredServer> items) => drawn ? LineWeights.Draw(items.ToList(), weight!, rng) : items.ToList();
        var t = now ?? DateTime.UtcNow; var currentEntry = book is null ? null : LineFailover.EntryKey(servers.FirstOrDefault(s => s.Id == currentId)?.Server);
        IEnumerable<StoredServer> OtherEntryFirst(IEnumerable<StoredServer> items) => currentEntry is null ? items : items.OrderBy(s => LineFailover.EntryKey(s.Server) == currentEntry);   // a stable sort: the order inside each group stays
        var others = servers.Where(s => s.Id != currentId && book?.InBackoff(s.Id, t) != true).ToList();
        var alive = others.Where(s => health(s.Id)?.Alive == true).ToList();
        var fast = alive.Where(s => health(s.Id)?.SpeedMbps is > 0).OrderByDescending(s => health(s.Id)!.SpeedMbps!.Value).ToList();
        if (drawn && alive.Count > 0) return OtherEntryFirst(Order(alive)).First();
        if (fast.Count > 0) return OtherEntryFirst(fast).First();
        if (alive.Count > 0) return OtherEntryFirst(alive.OrderBy(s => health(s.Id)?.PingMs ?? double.PositiveInfinity)).First();
        int at = -1; for (int i = 0; i < servers.Count; i++) if (servers[i].Id == currentId) { at = i; break; }
        if (book is null)
        {
            if (at < 0) return servers[0];
            var next = servers[(at + 1) % servers.Count]; return next.Id == currentId ? null : next;
        }
        var ordered = at < 0 ? servers.ToList() : servers.Skip(at + 1).Concat(servers.Take(at)).ToList();
        return OtherEntryFirst(Order(ordered.Where(s => s.Id != currentId && !book.InBackoff(s.Id, t)))).FirstOrDefault();
    }

    // ---- a core died: the connection was torn down by ConnectionService, the user still wants one ----
    void OnDropped(string why) => _ = Task.Run(async () =>
    {
        if (!_desired || !_settings().AutoReconnect || _lastTarget is null) return;
        using var hold = HoldTraffic(_mode); await _busy.WaitAsync();
        try
        {
            Log?.Invoke($"[supervisor] соединение оборвалось ({why}): запускаю заново");
            foreach (var delay in new[] { SameServerDelay, TimeSpan.FromTicks(SameServerDelay.Ticks * 2) })
            {
                if (!_desired) return; await Task.Delay(delay, _cts.Token);
                try { await _conn.ConnectAsync(_lastTarget, _mode, _cts.Token, Reports.AttemptBlock.Restart); BeginWarmup(_lastTarget); return; }
                catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[supervisor] повторный запуск не удался: " + e.Message); }
            }
            if (_desired) await SwitchNextLocked("сервер не поднимается");
        }
        catch (OperationCanceledException) { }
        finally { _busy.Release(); }
    });

    async Task SwitchNextLocked(string reason, bool ignoreHold = false, StoredServer? to = null)
    {
        var s = _settings();
        // No network: every other server would fail the same way and be counted as dead (the cycle ends «все серверы уже проверены» and the wish to be connected is dropped). The server is kept and the app waits for the network.
        if (s.AutoReconnect && s.ReconnectOnNetworkChange && _lastTarget is { } kept && !NetworkUp())
        {
            if (_conn.State == LinkState.Off) { WaitIfNoNetwork(kept, _mode, reason); return; }
            if (!_noNetLogged) { _noNetLogged = true; Log?.Invoke($"[network] {reason}, но сети нет: сервер «{kept.Name}» не меняю, жду сеть"); }
            return;
        }
        _noNetLogged = false;
        if (s.AutoSwitch && s.AutoReconnect && !(Held(s) && !ignoreHold) && _lastTarget is { } failed) { var refreshed = RefreshAfterFailureAsync(failed, _cts.Token); if (to is null) await refreshed; }
        if (!s.AutoSwitch || !s.AutoReconnect || (Held(s) && !ignoreHold)) { if (KeepTrying(reason)) return; GaveUp?.Invoke("Соединение потеряно. Выбранный вручную сервер не заменяется автоматически."); _desired = false; return; }
        List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.ToList();
        if (servers.Count < 2) { if (KeepTrying(reason + ", запасных серверов нет")) return; GaveUp?.Invoke("Соединение потеряно, запасных серверов нет."); _desired = false; return; }
        if (_attempts >= Math.Max(1, servers.Count - 1)) { _exhausted = true; Log?.Invoke("[auto-switch] exhausted all nodes for current session"); if (KeepTrying("все серверы уже проверены")) return; GaveUp?.Invoke("Автопереключение остановлено: все серверы уже проверены"); _desired = false; return; }
        if (_lastTarget is { } leaving) { var pause = _book.NoteFailure(leaving.Id, DateTime.UtcNow); Log?.Invoke($"[auto-switch] {leaving.Name}: вне очереди на {pause.TotalMinutes:0} мин"); }
        var next = to ?? PickNext(servers, _lastTarget?.Id ?? "", _health, _book, marked: Skipped(servers), weight: LineWeight); if (next is null) { Log?.Invoke("[auto-switch] no eligible node for current session"); if (!KeepTrying("заменить сервер нечем")) _desired = false; return; }
        // A line that worked has gone silent, the core has not: another line of the running pool takes its place and nothing is started again, so what goes past the VPN, through a service on a server of its own or through the home port lives on (owner 2026-12-31). What waits
        // on the dead line is closed, so that programs ask again at once; while its downloads still go, they are left alone. A line taken that way which never answers is replaced by a new start: that also cures a core that hangs.
        bool inPlace = _conn.State == LinkState.On && _lastTarget is { } dead && _worked == dead.Id && _conn.HotIds.Contains(next.Id), carries = _downBps >= IdleBps;
        _lastSwitch = DateTime.UtcNow; _attempts++;
        Log?.Invoke($"[auto-switch] {reason} → {next.Name}"); Switched?.Invoke(next, reason);
        _lib.Select(next.Id); if (_lastTarget is { } prev) { NoteLeftFailed(prev, next); if (_silentFrom is { } since) LeftSilent?.Invoke(prev, next, since); } _silentFrom = null; _lastTarget = next;
        if (inPlace && await _conn.TrySwitchAsync(next, _cts.Token, keepOpen: carries))
        {
            if (_conn.ServerDialsPaused) await _conn.ResumeServerDialsAsync(_cts.Token);
            Log?.Invoke($"[auto-switch] переключено без перезапуска: {next.Name}{(carries ? ", открытые загрузки не обрываются" : "")}"); BeginWarmup(next); return;
        }
        using var hold = HoldTraffic(_mode);   // also over the next try, when this server does not come up
        try { await _conn.DisconnectAsync(); await _conn.ConnectAsync(next, _mode, _cts.Token, Reports.AttemptBlock.Failover); BeginWarmup(next); }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается"); }
    }

    /// Whether the service says that a line loses connections (`LineNote.Drops`): not a place to go to from such a line.
    public Func<StoredServer, bool>? DropsConnections { get; set; }
    public const string DropsReason = "прежний сервер терял связь", FullReason = "прежний сервер был переполнен";
    /// The person chose the line in use themselves (the app does not leave it on its own).
    public bool OnOwnPick => _desired && _manualHold && _conn.State == LinkState.On;

    /// The first of these lines that answers a check, asked one after another; nothing moves. Null = none.
    public async Task<StoredServer?> FirstThatAnswersAsync(IReadOnlyList<StoredServer> lines)
    {
        if (ReturnProbe is not { } ask) return null;
        foreach (var line in lines)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); limit.CancelAfter(SpareWait);
            try { var (ok, detail) = await ask(line, limit.Token); Log?.Invoke($"[auto-switch] сервер с местом «{line.Name}»: {(ok ? "ответил" : "не ответил")}, {detail}"); if (ok) return line; } catch (Exception) when (!_cts.IsCancellationRequested) { }
        }
        return null;
    }

    /// «Перейти» of the hint about a line that loses connections: the person said yes, so the line that answered becomes their choice. The open connections live on where the pool allows it. False = no other line answered.
    /// `to`: the line the person was offered by name (a server without room, `FullReason`).
    public Task<bool> LeaveDroppingAsync(StoredServer? to = null, string reason = DropsReason) => Task.Run(async () =>
    {
        var ct = _cts.Token; if (!_desired || _conn.State != LinkState.On || _lastTarget is not { } from) return false; var now = DateTime.UtcNow;
        HashSet<string> bad, cold; var hot = _conn.HotIds; lock (_lib.State) { bad = _lib.State.Servers.Where(x => DropsConnections?.Invoke(x) == true || PlannedRestart.NoSpare(RestartOf?.Invoke(x), now)).Select(x => x.Id).Append(from.Id).ToHashSet(); cold = _lib.State.Servers.Where(x => !hot.Contains(x.Id)).Select(x => x.Id).ToHashSet(); }
        // first a line of the running pool, which cuts nothing
        var by = to ?? (hot.Count > 1 ? await SpareAnswersAsync(from, ct, bad.Union(cold).ToHashSet()) : null); by ??= await SpareAnswersAsync(from, ct, bad); if (by is null) return false;
        await _busy.WaitAsync(ct);
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != from.Id || _switchGate.CurrentCount == 0) return false; bool moved = await _conn.TrySwitchAsync(by, ct, keepOpen: true);
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {reason} → {by.Name}: новые соединения идут через него{(moved ? ", открытые не обрываются" : "")}"); Switched?.Invoke(by, reason);
            _lib.Select(by.Id); NotePersonConnected(by); _manualHold = true; _lastTarget = by; if (moved) { BeginWarmup(by); return true; }
            using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(by, _mode, ct, Reports.AttemptBlock.Failover); BeginWarmup(by); return true;
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается", ignoreHold: true); return true; }
        finally { _busy.Release(); }
    });

    DateTime _leaveFullNext = DateTime.MinValue;
    /// How long after a try to leave a full line the next one may be made (tests shorten it).
    public TimeSpan LeaveFullRetry { get; set; } = TimeSpan.FromMinutes(10);
    /// The app itself brought the person to a line whose entry is full (weight 0, `LineWeights`) and a line with room exists: new connections go there after it answered a check, the open ones live on where they began. The line the
    /// person connected themselves (the pick) is never left for this, and nothing is restarted: a server outside the running pool waits for the next connect.
    async Task LeaveFullAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow; if (now < _leaveFullNext || LineWeight is null || ReturnProbe is null || _lastTarget is not { } from || LineWeight(from) != 0) return;
        var s = _settings(); if (!s.AutoSwitch || !s.AutoReconnect || now - _lastSwitch < TimeSpan.FromSeconds(s.CooldownSeconds)) return;
        lock (_failback) if (_failback.PickId.Length == 0 || _failback.PickId == from.Id) return;
        var hot = _conn.HotIds; List<StoredServer> servers; lock (_lib.State) servers = _lib.State.Servers.Where(x => x.Id == from.Id || hot.Contains(x.Id)).ToList();
        var better = PickNext(servers, from.Id, _health, _book, marked: Skipped(servers), weight: LineWeight); if (better is null || LineWeight(better) == 0) return;
        _leaveFullNext = now + LeaveFullRetry;
        var (ok, detail) = await ReturnProbe(better, ct); if (!ok) { Log?.Invoke($"[auto-switch] сервис просит разгрузить «{from.Name}», но «{better.Name}» не ответил ({detail}): остаёмся"); return; }
        await _busy.WaitAsync(ct);
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != from.Id || _switchGate.CurrentCount == 0) return;
            if (!await _conn.TrySwitchAsync(better, ct, keepOpen: true)) { Log?.Invoke($"[auto-switch] сервис просит разгрузить «{from.Name}», но без перезапуска на «{better.Name}» не перейти: остаёмся до следующего подключения"); return; }
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {LeaveFullReason} → {better.Name}: новые соединения идут через него, открытые не обрываются"); Switched?.Invoke(better, LeaveFullReason);
            _lib.Select(better.Id); NoteMoved(better); _lastTarget = better; BeginWarmup(better);
        }
        finally { _busy.Release(); }
    }
    public const string LeaveFullReason = "прежний сервер перегружен";

    /// When the entry of a line restarts (`PlannedRestart`); null = not planned.
    public Func<StoredServer, DateTime?>? RestartOf { get; set; }
    public const string RestartReason = "прежний сервер скоро перезапустится";
    readonly double _restartSpread = Random.Shared.NextDouble(); DateTime _restartNext = DateTime.MinValue;
    /// How soon a spare line is looked for again (tests shorten it).
    public TimeSpan RestartRetry { get; set; } = TimeSpan.FromMinutes(1);
    /// The entry of this line restarts in a few minutes: new connections go to a spare line that answered, the open ones live on until the machine really goes. Also from a line chosen by hand (owner 2026-12-31, «Да»), the choice is kept and the way back
    /// opens after the restart. A line with a Russian exit has no spare of its kind. A spare outside the running pool needs a restart of our own, and that waits for a quiet minute.
    async Task LeaveRestartingAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow; if (now < _restartNext || RestartOf is not { } restarts || ReturnProbe is null || _lastTarget is not { } from || !PlannedRestart.LeaveNow(restarts(from), now, _restartSpread) || OnlyByHand?.Invoke(from) == true) return;
        var s = _settings(); if (!s.AutoSwitch || !s.AutoReconnect) return; _restartNext = now + RestartRetry; bool quiet = QuietNow();
        var hot = _conn.HotIds; HashSet<string> no; lock (_lib.State) no = _lib.State.Servers.Where(x => PlannedRestart.NoSpare(restarts(x), now) || !quiet && !hot.Contains(x.Id)).Select(x => x.Id).Append(from.Id).ToHashSet();
        if (await SpareAnswersAsync(from, ct, no) is not { } by) { Log?.Invoke($"[auto-switch] «{from.Name}» скоро перезапустится, запасная линия пока не ответила{(quiet ? "" : " или без перезапуска на неё не перейти")}: остаюсь"); return; }
        await _busy.WaitAsync(ct);
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != from.Id || _switchGate.CurrentCount == 0) return; bool moved = await _conn.TrySwitchAsync(by, ct, keepOpen: true); if (!moved && !QuietNow()) return;
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {RestartReason} → {by.Name}: новые соединения идут через него{(moved ? ", открытые не обрываются" : "")}"); Switched?.Invoke(by, RestartReason);
            _lib.Select(by.Id); NoteLeftFailed(from, by); _manualHold = false; /* the spare is no choice of the person, the way back sets the hold again */ if (restarts(from) is { } at) lock (_failback) _failback.Postpone(at + PlannedRestart.Stay); _lastTarget = by; if (moved) { BeginWarmup(by); return; }
            using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(by, _mode, ct, Reports.AttemptBlock.Failover); BeginWarmup(by);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] не удалось подключиться: " + e.Message); await SwitchNextLocked("сервер не поднимается", ignoreHold: true); }
        finally { _busy.Release(); }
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
            // a call lives on where it began, only the downloads are closed and asked again through the faster server; a move that needs a restart would cut the call and waits for the next check
            var open = await _conn.OpenFlowsAsync(_cts.Token); bool moved = await _conn.TrySwitchAsync(target, _cts.Token, keepOpen: true);
            if (!moved && open.Talks > 0) { Log?.Invoke($"[auto-switch] {reason}: переход на «{target.Name}» оборвал бы разговор или игру ({open.Talks}), остаёмся до следующей проверки"); return; }
            _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {reason} → {target.Name}"); Switched?.Invoke(target, reason); _lib.Select(target.Id); NoteMoved(target); _lastTarget = target;
            if (moved) { await _conn.CloseConnectionsAsync(open.Close, _cts.Token); BeginWarmup(target); Log?.Invoke($"[auto-switch] переключено без перезапуска: {target.Name}{(open.Talks > 0 ? $", разговоров оставлено на прежнем сервере: {open.Talks}" : "")}"); return; }
            using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(target, _mode, _cts.Token, Reports.AttemptBlock.Failover); BeginWarmup(target);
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
                var asleep = DateTime.UtcNow; await Task.Delay(_linkDownSince is null && !NoNetwork ? (asleep < _freshUntil ? FreshProbeEvery : ProbeHealthy) : ProbeFailing, ct);
                var now = DateTime.UtcNow; bool fresh = InFresh(now);
                if (!_desired || _conn.State != LinkState.On || (now < _warmupUntil && !fresh) || _busy.CurrentCount == 0 || _lastTarget is null) { _linkDownSince = null; if (_conn.State != LinkState.On) { ClearSilence(null); SetNoNetwork(false); } continue; }
                // no network: the dials to the server are held (1610 of them in 13 s failed on the owner's PC, 2026-12-25) and are let through again as soon as a card has an address and a gateway; the request below then says whether the VPN works
                if (NoNetwork) { if (NetworkGone()) { await _conn.PauseServerDialsAsync(); continue; } if (_conn.ServerDialsPaused && !await _conn.ResumeServerDialsAsync(ct)) continue; _freshUntil = DateTime.MinValue; fresh = false; /* the first requests after a return may still fail: that is no trial of a new line, the ordinary limit counts from now */ }
                else if (_noneAnswered.Length > 0 && await AskSparesAgainAsync(_lastTarget, ct)) continue;
                else if (_conn.ServerDialsPaused) { try { if (!(_outage.Silent ? await HeldTickAsync(ct) : await _conn.ResumeServerDialsAsync(ct) /* a new connection that did not come up, see RenewStuckConnectionAsync */)) { await Task.Delay(500, ct); continue; } } catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[supervisor] проверка молчащего сервера: " + e.Message); _outage.PlanCheck(DateTime.UtcNow); continue; } }
                // Traffic proves the line: a probe that fails while data flows keeps the line anyway (the rule below), so while it flows the probe only feeds the journal, once a minute instead of every
                // ten seconds (owner 2026-12-07: less useless background work). An idle line and a fresh one keep their cadence: that is where a probe decides.
                if (!fresh && _linkDownSince is null && _downBps >= IdleBps && now - _lastProbe < BusyProbeEvery) continue;
                _lastProbe = now;
                bool alive; var probeClock = System.Diagnostics.Stopwatch.StartNew(); try { await _conn.ProbeAsync(ct, fresh ? TimeSpan.FromSeconds(Math.Clamp(_settings().FreshAnswerSeconds, 2, 30)) : null); alive = true; _probeWhy = ""; } catch (Exception e) when (!ct.IsCancellationRequested) { alive = false; _probeWhy = $"{ProbeFailure(e)} за {probeClock.ElapsedMilliseconds} мс"; }   // a probe that times out is a dead line (it raises TaskCanceledException): only the supervisor's own cancellation ends the loop
                if (alive && _lastTarget is { } answered && _answeredBy != answered.Id) { _answeredBy = answered.Id; LineAnswered?.Invoke(answered); }
                if (alive) { _worked = _lastTarget?.Id ?? ""; _noneAnswered = ""; } else _answeredBy = "";
                if (!alive && _downBps < IdleBps && NetworkGone()) { _linkDownSince = null; await _conn.PauseServerDialsAsync(); SetNoNetwork(true); continue; }   // nothing is learnt about the server without a network; the line is neither blamed nor left
                if (alive) SetNoNetwork(false, works: true);
                if (alive || _downBps >= IdleBps)
                {
                    if (!alive) NoteKept($"идёт трафик {_downBps / 1024.0:0.0} КБ/с (порог {IdleBps / 1024.0:0.0} КБ/с)", fresh);
                    ClearSilence(alive ? "запрос через туннель прошёл" : "идёт трафик");
                    _linkDownSince = _silentFrom = null; if (alive && !fresh) try { await LeaveRestartingAsync(ct); await LeaveFullAsync(ct); } catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[auto-switch] разгрузка: " + e.Message); }
                    continue;
                }
                now = DateTime.UtcNow; _linkDownSince ??= now; _silentFrom ??= _linkDownSince;
                if (await RenewStuckConnectionAsync(fresh, now, ct)) continue;   // the next request, 3 s later, says whether that was it
                now = DateTime.UtcNow; var down = now - _linkDownSince.Value;
                var s = _settings(); bool fast = s.FastLeave && fresh && _freshLeaves < Math.Clamp(s.MaxLinesPerClick, 1, 5) - 1;
                var needDown = fast ? LineFailover.FreshDeadLink : TimeSpan.FromSeconds(Math.Clamp(s.DeadLinkSeconds, 5, 120));
                // A settled UDP line (AmneziaWG, Hysteria2) is judged like any other: the verdict is a real request through the tunnel, not a TCP connect to the server, which says nothing about UDP. Until 2026-12-27 it was never left (issue 16).
                string? staying = !s.AutoSwitch ? "автозамена выключена" : !s.AutoReconnect ? "автопереподключение выключено" : (Held(s) && !fast) ? "сервер выбран вручную" : _exhausted ? "все линии цикла уже пробовались" : down < needDown ? $"молчит {down.TotalSeconds:0} с из {needDown.TotalSeconds:0}" : null;
                bool cooling = staying is null && !fast && now - _lastSwitch < TimeSpan.FromSeconds(s.CooldownSeconds); StoredServer? spare = null;
                string code = "";
                // asked at the first unanswered request of a silence, so that the answer is there when the line is judged and leaving it takes no longer
                if (_whyTask is null || _whyOf != _linkDownSince) { _whyOf = _linkDownSince; _whyTask = _conn.ServerDialsPaused ? null : WhyAsync(ct); }
                var why = fast || !_outage.Silent && down >= TimeSpan.FromSeconds(Math.Clamp(s.DeadLinkSeconds, 5, 120)) ? _whyTask : null;
                if (why is not null && !fast)
                {
                    (code, bool slow) = await why; if (!_desired || _conn.State != LinkState.On || _lastTarget is not { } settled) continue;
                    if (slow) { _linkDownSince = null; ClearSilence("сайт через туннель открылся, путь медленный"); NoteKept("сайты открываются медленно, DNS не успевает", fresh); continue; }
                    if (code == LocalTrouble && await RestartForLocalTroubleAsync(settled, down, ct)) continue;
                }
                if (staying is null && fast && ReturnProbe is not null && !_conn.UnderWarpEntry && _lastTarget is { } line)
                {   // five seconds of silence do not say whose fault it is (2026-12-30): another line that answers does
                    (bool answers, spare) = await AskBesideAsync(line, ct); if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != line.Id) continue;
                    if (!answers && why is not null) { (code, _) = await why; if (code == LocalTrouble && await RestartForLocalTroubleAsync(line, down, ct)) continue; if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id != line.Id) continue; }
                    if (answers) { Log?.Invoke($"[supervisor] «{line.Name}» ответил позже обычного: остаюсь на нём"); _linkDownSince = null; _noneAnswered = ""; _worked = line.Id; ClearSilence("запрос через туннель прошёл"); continue; }
                    down = DateTime.UtcNow - (_linkDownSince ?? now); if (spare is null) { staying = "другие серверы тоже не отвечают"; NoteNoneAnswered(line.Id); }
                }
                await HoldSilentAsync(_outage.OnTunnelRequest(answered: false, trafficFlows: false, down, TimeSpan.FromSeconds(Math.Clamp(s.DeadLinkSeconds, 5, 120)) /* a line that stays is judged by the ordinary limit, also in its first minute */, leaving: staying is null && !cooling, held: _conn.CanPauseServerDials ? _conn.ServerDialsPaused : true), _lastTarget, down, code, ct);
                if (staying is not null) { NoteKept(staying, fresh); continue; }
                if (cooling) continue;
                if (Silence is null) SilenceChanged?.Invoke(new ServerSilence(_lastTarget, ServerCheck.NotPossible, down, Leaving: true, Answered: _worked == _lastTarget.Id, Code: code));   // left at once: the service is told too, without holding the switch for a check
                _linkDownSince = null; Log?.Invoke($"[supervisor] проверка через туннель: {_probeWhy}");
                await _busy.WaitAsync(ct);
                try { if (_desired && _conn.State == LinkState.On) { if (fast) _freshLeaves++; await SwitchNextLocked(fast ? "линия молчит: нет ответа через туннель" : $"активный сервер недоступен {down.TotalSeconds:0} с", ignoreHold: fast, to: spare); } } finally { _busy.Release(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---- the way back to the person's own server (owner 2026-12-11) ----
    void SavePick() { string pick, away; DateTime? since; lock (_failback) { pick = _failback.PickId; since = _failback.Since; away = _failback.AwayOn; } _lib.SetPick(pick, since, away); }

    void NotePersonConnected(StoredServer server)
    {
        bool waiting, kept; string pickId; lock (_failback) { waiting = _failback.Pending; _failback.PersonConnected(server.Id); kept = _failback.Pending; pickId = _failback.PickId; }
        if (kept) Log?.Invoke($"[failback] подключение к «{server.Name}», куда приложение ушло само: возврат на свой сервер ждёт его ответа");
        else if (waiting && server.Id == pickId) Log?.Invoke($"[failback] «{server.Name}» выбран снова: ждать больше нечего");
        SavePick();
    }

    void NoteLeftFailed(StoredServer from, StoredServer to)
    {
        bool armed; TimeSpan wait = TimeSpan.Zero; string pickId; lock (_failback) { armed = _failback.LeftFailed(from.Id, to.Id, DateTime.UtcNow); if (armed) wait = _failback.NextAt - DateTime.UtcNow; pickId = _failback.PickId; }
        if (armed) WakeFailback();
        if (armed) Log?.Invoke($"[failback] свой сервер «{from.Name}» оставлен из-за сбоя: проверю его примерно через {Math.Max(1, wait.TotalMinutes):0} мин и вернусь, когда ответит");
        else if (to.Id == pickId) Log?.Invoke($"[failback] соединение снова на своём сервере «{to.Name}»");
        SavePick();
    }

    void NoteMoved(StoredServer to) { lock (_failback) _failback.MovedBy(to.Id, DateTime.UtcNow); SavePick(); }

    async Task FailbackLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TimeSpan? wait; lock (_failback) wait = _failback.Pending ? _failback.NextAt - DateTime.UtcNow : null;
                if (wait is null) { await _failbackWake.WaitAsync(ct); continue; }   // nothing to return to: no timer at all until a failure leave arms the way back
                await Task.Delay(wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > FailbackPoll ? FailbackPoll : wait.Value, ct);
                try { await FailbackTickAsync(ct); }
                catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[failback] " + e.GetType().Name + ": " + e.Message); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// One look at the way back: is the pick due for a check, may it be checked now, and did it answer.
    async Task FailbackTickAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow; string pickId;
        lock (_failback)
        {
            if (!_failback.Pending) return; pickId = _failback.PickId;
            if (_failback.Expired(now)) { _failback.Stop(); pickId = ""; }
        }
        if (pickId.Length == 0) { SavePick(); Log?.Invoke($"[failback] свой сервер не отвечал {FailbackPlan.GiveUpAfter.TotalHours:0} ч: больше не проверяю, остаюсь на текущем"); return; }
        StoredServer? pick; lock (_lib.State) pick = _lib.State.Servers.FirstOrDefault(x => x.Id == pickId);
        if (pick is null) { lock (_failback) _failback.Stop(); SavePick(); Log?.Invoke("[failback] своего сервера больше нет в списке: возвращаться некуда"); return; }
        if (_lastTarget?.Id == pickId && _conn.State == LinkState.On) { lock (_failback) _failback.Returned(now); SavePick(); return; }
        bool due; lock (_failback) due = _failback.Due(now); if (!due) return;
        var s = _settings(); if (!s.ReturnToPick || !s.AutoSwitch || !s.AutoReconnect || ReturnProbe is null) return;   // switched off: the plan waits, nothing is checked
        if (!_desired || _conn.State != LinkState.On || _busy.CurrentCount == 0) return;   // only while a connection is up and nothing else is switching: no knocking while disconnected
        if (_book.OutUntil(pickId, now) is { } until) { lock (_failback) _failback.Postpone(until); return; }
        if (PlannedRestart.ClosedUntil(RestartOf?.Invoke(pick), now) is { } closed) { lock (_failback) _failback.Postpone(closed); return; }
        // a server of the running pool is reached without cutting anything; any other one needs a restart, and a restart waits until nobody would notice it (the server is not asked in the meantime either)
        if (!_conn.HotIds.Contains(pick.Id) && !QuietNow()) { WaitForQuiet(pick, now); return; }
        (bool Ok, string Detail) answer;
        try { answer = await ReturnProbe(pick, ct); } catch (Exception e) when (e is not OperationCanceledException) { answer = (false, e.GetType().Name); }
        if (!answer.Ok)
        {
            TimeSpan next; int n; lock (_failback) { next = _failback.NoAnswer(DateTime.UtcNow); n = _failback.Checks; }
            Log?.Invoke($"[failback] «{pick.Name}» пока не отвечает ({answer.Detail}), проверка {n}; следующая примерно через {Math.Max(1, next.TotalMinutes):0} мин"); return;
        }
        Log?.Invoke($"[failback] «{pick.Name}» снова отвечает ({answer.Detail}): возвращаюсь");
        await ReturnToPickAsync(pick);
    }

    /// The app's check of the pick: one real request through a temporary copy of the pick's own core (outside the tunnel, so it says whether the pick works from the person's network), in the shared probe turn, journaled as a return check.
    public static Func<StoredServer, CancellationToken, Task<(bool Ok, string Detail)>> DirectReturnProbe(Kvn.Cores.LatencyProbe probe, ProbeGate gate, Func<bool> ipv6First, Func<string?>? ownTun = null) => async (server, ct) =>
    {
        await gate.Turn.WaitAsync(ct);
        try
        {
            gate.Record_(ProbeGate.Kind.Return, server.Server);
            var r = await probe.AnswersAsync(Kvn.Runtime.PlanNode.From(server.ToImported(), server.Id), ipv6First(), ownTun?.Invoke(), ct);
            return (r.State == Kvn.Cores.ProbeResult.Ok, r.State == Kvn.Cores.ProbeResult.Ok ? $"{r.PingMs} мс" : r.Reason);
        }
        finally { gate.Turn.Release(); }
    };

    /// The way back needs a restart and something is going on (a call, a page, a download): look again in a minute, say it once.
    void WaitForQuiet(StoredServer pick, DateTime now)
    {
        lock (_failback) _failback.Postpone(now + QuietRetry); if (_returnWaitTold) return; _returnWaitTold = true;
        Log?.Invoke($"[failback] возврат на «{pick.Name}» потребует перезапуска, а через VPN идут данные: жду минуту тишины");
    }
    /// How soon the quiet is looked for again (tests shorten it).
    public TimeSpan QuietRetry { get; set; } = TimeSpan.FromMinutes(1);

    async Task ReturnToPickAsync(StoredServer pick)
    {
        try { await _busy.WaitAsync(_cts.Token); } catch (OperationCanceledException) { return; }
        try
        {
            if (!_desired || _conn.State != LinkState.On || _lastTarget?.Id == pick.Id) return;
            // the check took seconds: the person may have chosen another server meanwhile (a new pick ends the wait) or be switching right now; their choice wins
            lock (_failback) if (!_failback.Pending || _failback.PickId != pick.Id) return;
            if (_switchGate.CurrentCount == 0) { Log?.Invoke("[failback] идёт ручное переключение: возврат отложен до следующей проверки"); return; }
            bool moved = await _conn.TrySwitchAsync(pick, _cts.Token, keepOpen: true);   // new connections go to the pick, the open ones (a call, a download) live on where they began
            if (!moved && !QuietNow()) { WaitForQuiet(pick, DateTime.UtcNow); return; }
            _returnWaitTold = false; _lastSwitch = DateTime.UtcNow; Log?.Invoke($"[auto-switch] {ReturnReason} → {pick.Name}"); Switched?.Invoke(pick, ReturnReason);
            _lib.Select(pick.Id); _lastTarget = pick; lock (_failback) _failback.Returned(DateTime.UtcNow); SavePick();
            ResetCycle(true); _manualHold = true;   // the person's own choice again: held exactly as when they chose it
            if (moved) { BeginWarmup(pick); Log?.Invoke($"[auto-switch] новые соединения идут через «{pick.Name}», открытые не обрываются"); return; }
            using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(pick, _mode, _cts.Token, Reports.AttemptBlock.Failover); BeginWarmup(pick);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[failback] вернуться не удалось: " + e.Message); await SwitchNextLocked("сервер не поднимается", ignoreHold: true); }
        finally { _busy.Release(); }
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
                // while a connection comes up or goes down our own adapter has no name yet and reads as a network card: the reading waits. Every replacement of a server in the TUN mode was followed by a second restart for «the network changed» (found 2026-12-27)
                if (_conn.State is LinkState.Connecting or LinkState.Stopping) continue;
                var current = NetworkNow(); if (_conn.State is LinkState.Connecting or LinkState.Stopping) continue;
                // the cards say it within one poll, long before a request through the tunnel has timed out; asked twice, because a failed read is not "the network is gone"
                if (!NoNetwork && _desired && _conn.State == LinkState.On && NetworkGone()) { await Task.Delay(300, ct); if (NetworkGone() && _conn.State == LinkState.On) { await _conn.PauseServerDialsAsync(); SetNoNetwork(true); } }
                if (current.Length == 0) continue;
                var previous = _fingerprint; _fingerprint = current; var s = _settings(); if (previous.Length > 0 && previous != current) _conn.NetworkChanged();
                if (_retryOnNetwork)
                {
                    if (!_desired || _conn.State != LinkState.Off || _retryTarget is not { } target || !s.ReconnectOnNetworkChange && !_retryServer || !s.AutoReconnect) { StopWaiting(); continue; }
                    bool servers = _retryServer, back = servers ? previous.Length > 0 && previous != current : NetworkUp(), due = DateTime.UtcNow >= _retryDue; if (!back && !due) continue;
                    Log?.Invoke(servers ? $"[supervisor] пробую снова: «{target.Name}»" : back ? $"[network] сеть вернулась: подключаюсь к «{target.Name}»" : $"[network] Windows всё ещё не видит сеть, пробую подключиться к «{target.Name}» сам");
                    await _busy.WaitAsync(ct);
                    try { await ConnectCoreAsync(target, _mode, manual: false, ct, fromRetry: true); StopWaiting(); Log?.Invoke($"[network] подключено к «{_conn.Current?.Name ?? target.Name}» " + (servers ? "после повтора" : "после возвращения сети")); }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {   // still no network: ConnectCoreAsync has set the next, longer pause; the network is back and the server still fails: that is the server's failure, the wait ends and the person is told
                        if (NetworkUp() && !KeepTrying("подключиться не удалось: " + e.Message, e)) { StopWaiting(); _desired = false; Log?.Invoke("[network] сеть есть, но подключиться не удалось: " + e.Message); GaveUp?.Invoke("Сеть вернулась, но подключиться не удалось: " + e.Message); }
                    }
                    finally { _busy.Release(); }
                    continue;
                }
                if (previous.Length == 0 || previous == current || !_desired || _conn.State != LinkState.On || _lastTarget is null || !s.ReconnectOnNetworkChange || !s.AutoReconnect) continue;
                await _busy.WaitAsync(ct);
                try
                {
                    if (!_desired || _conn.State != LinkState.On || await GoesOnAsync(ct)) continue;
                    Log?.Invoke($"[network] изменилась: перезапускаю соединение"); using var hold = HoldTraffic(_mode); await _conn.DisconnectAsync(); await _conn.ConnectAsync(_lastTarget, _mode, ct); BeginWarmup(_lastTarget); _fingerprint = NetworkNow();
                }
                catch (Exception e) when (e is not OperationCanceledException) { Log?.Invoke("[network] не удалось переподключиться: " + e.Message); if (!WaitIfNoNetwork(_lastTarget, _mode, "переподключение после смены сети не удалось")) await SwitchNextLocked("сервер не поднимается после смены сети"); }
                finally { _busy.Release(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// Which network this is (tests name it themselves).
    public Func<string> NetworkNow { get; set; }
    /// How long the running line gets to answer on the new network before everything is started again.
    public TimeSpan NetworkKeepWait { get; set; } = TimeSpan.FromSeconds(4);
    static readonly TimeSpan NetworkKeepAsk = TimeSpan.FromSeconds(2);   // one request may have gone into a connection of the old network

    /// The network changed and the session goes on: nothing of it was taken from the old network (`ConnectionService.FollowsNetwork`) and the line answers. The core has followed the change by itself long before this loop sees it, so a new
    /// start would only cut what is open again. Until 1.1.4 every change was a new start, also when a virtual card merely appeared in front of the one in use (owner 2026-12-31: a live connection is never cut by the program).
    async Task<bool> GoesOnAsync(CancellationToken ct)
    {
        if (!_conn.FollowsNetwork) return false;
        var clock = System.Diagnostics.Stopwatch.StartNew(); if (_conn.ServerDialsPaused && !await _conn.ResumeServerDialsAsync(ct)) return false;
        while (NetworkKeepWait - clock.Elapsed is var left && left > TimeSpan.Zero)
        {
            try { await _conn.ProbeAsync(ct, left < NetworkKeepAsk ? left : NetworkKeepAsk); SetNoNetwork(false, works: true); Log?.Invoke($"[network] изменилась: линия ответила за {clock.ElapsedMilliseconds} мс, VPN работает дальше без перезапуска"); return true; }
            catch (Exception) when (!ct.IsCancellationRequested) { if (_conn.State != LinkState.On) return true; /* it fell meanwhile: `OnDropped` has it */ await Task.Delay(200, ct); }
        }
        Log?.Invoke($"[network] изменилась: линия не ответила за {clock.ElapsedMilliseconds} мс"); return false;
    }

    public void Dispose() { _cts.Cancel(); }
}
