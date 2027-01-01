using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Masking;
using Kvn.Runtime;
using Kvn.Slots;
using Kvn.Zapret;
namespace Kvn.Services;

/// A server of the library with what the checks said about it (the slot choice reads it).
public sealed record SlotCandidate(StoredServer Server, bool? IsAlive = null, double? SpeedMbps = null, int? PingMs = null, string Country = "", bool Full = false);

public enum TunnelMode { Tun, Proxy }
public enum LinkState { Off, Connecting, On, Stopping }

/// The connection as the app sees it: pick a server and a mode, get a running tunnel, traffic readings, and a clean stop.
/// Planning (template, ports, native core choice) is the runtime layer; processes are the cores layer; this class only sequences them.
public sealed class ConnectionService(AppPaths paths) : IAsyncDisposable
{
    /// The trusted name resolution of the app (DoH by IP, remembered addresses): one per app, its cache lives in the data folder.
    public BootstrapDns Dns { get; init; } = new(Path.Combine(paths.DataDirectory, "bootstrap-dns.json"));
    readonly SemaphoreSlim _gate = new(1, 1); readonly SystemProxy _proxy = new(Path.Combine(paths.DataDirectory, "system-proxy-backup.json")); readonly EnvProxy _env = new(Path.Combine(paths.DataDirectory, "env-proxy-backup.json"));
    ConnectionSession? _session; volatile ConnectionSession? _starting; CancellationTokenSource? _connectCts, _trafficCts; Task? _traffic, _processes;
    public LinkState State { get; private set; } = LinkState.Off;
    /// The server the running link (or the attempt) belongs to: THE source of truth for which row is highlighted. Every change is announced.
    public StoredServer? Current { get => _current; private set { _current = value; CurrentChanged?.Invoke(value); } } StoredServer? _current;
    public event Action<StoredServer?>? CurrentChanged;
    public TunnelMode Mode { get; private set; }
    /// The port the APP's own checks use (probes, smart switch, reports, updates): the user-facing one, or the loopback port that needs no password when the local ports have one.
    public int HttpPort => _session?.InternalHttpPort ?? 0;
    /// The control API of the running core (0: none): the reporter's `tunnel_dns` asks the core's own resolver through it.
    public int ClashApiPort => _session?.ClashApiPort ?? 0;
    /// The latest lines the cores printed, with their time (reports v4 `core_err`): kept small, read only when a report is written.
    readonly Queue<(long AtMs, string Text)> _coreLines = new(); const int CoreLinesKept = 200;
    public IReadOnlyList<string> CoreLinesSince(long sinceMs) { lock (_coreLines) return _coreLines.Where(l => l.AtMs >= sinceMs).Select(l => l.Text).ToList(); }
    /// The port people use (Settings, system proxy, other programs).
    public int UserHttpPort => _session?.HttpPort ?? 0;
    /// The name of our TUN adapter while a TUN session runs or comes up (the network watcher must not take its appearance for a network change, and a check of a spare line during a start must go around it).
    public string? TunInterface => (_session ?? _starting)?.TunInterface;
    public DateTime? ConnectedAt { get; private set; }
    /// The local SOCKS/HTTP ports of a TUN session listen on all addresses (devices of the home network use them); proxy mode always does.
    public bool ShareLan { get; set; }
    /// "IPv6 to the VPN server first": used only when the setting is on AND the network itself has IPv6 (else an attempt would only lose time).
    public bool ServerIpv6First { get; set; } = true;
    /// «Только IPv4» ("v4") / «Только IPv6" ("v6"): the server is reached over that family ONLY and a failure is reported as that family's failure, never hidden by a fallback. Empty = automatic (`ServerIpv6First` decides).
    public string StrictFamily { get; set; } = "";
    /// Is this a line of our own service (its servers take WebSocket early data, `WsEarlyData`)? Null = no line is.
    public Func<StoredServer, bool>? OfService { get; set; }
    PlanNode Early(StoredServer x) { var node = PlanNode.From(x.ToImported(), x.Id); return OfService?.Invoke(x) == true ? WsEarlyData.Apply(node) : node; }
    /// Whether the exit of a NaiveProxy line takes UDP apart (`LineNote.Packets`).
    public Func<StoredServer, bool>? TakesPackets { get; set; }
    /// «Только IPv4 для приложений» (on by default): the programs get no IPv6 addresses (the template's DNS strategy stays); off takes that strategy out of the plan.
    /// «Семейство адресов для приложений» (owner via main 2026-12-03): "auto" (default) follows the server's row (`zapret-row-caps`): IPv6 only where the row carries it; "v4" = IPv4 only; "dual" = IPv4 and
    /// IPv6 whatever the row says. An explicit choice always wins.
    public string AppsFamily { get; set; } = "auto";
    /// Whether the row of a server carries IPv6 (the library's view of `zapret-row-caps`); null = unknown, IPv4 only.
    public Func<StoredServer, bool>? RowHasIpv6 { get; set; }
    /// The hosts of the person's subscriptions: on the local proxy inbounds they are pinned to the VPN (`OwnFetchRoute`, owner 2026-12-03: subscriptions load through the VPN first).
    public Func<IReadOnlyCollection<string>>? SubscriptionHosts { get; set; }
    /// What programs are told for this server: true = IPv4 only (no AAAA, public IPv6 refused at once in the core).
    /// "auto" also needs IPv6 on the PC's own network (2026-12-20, diagnostics KVN-93DA-7F5C-6A5F): a row with IPv6 on a network without it handed programs AAAA answers and an IPv6 route into the TUN,
    /// so a site the rules send DIRECT (Yandex) was dialled over IPv6 by the direct outbound, failed with «unreachable network» after the TUN had accepted it, and the browser showed ERR_CONNECTION_RESET
    /// instead of falling back to IPv4 (38 such errors in the archive). Same rule as Android `AppsFamilyPolicy`.
    public static bool AppsIpv4For(string family, bool rowHasIpv6, bool uplinkIpv6) => family switch { "v4" => true, "dual" => false, _ => !(rowHasIpv6 && uplinkIpv6) };
    /// Whether the PC's own network has native IPv6 (read when the family is decided; a test can pin it).
    public Func<bool> UplinkHasIpv6 { get; set; } = () => UplinkIpv6.Has();
    bool AppsIpv4Only(StoredServer server) => AppsIpv4For(AppsFamily, RowHasIpv6?.Invoke(server) ?? false, UplinkHasIpv6());
    bool _launchAppsIpv4 = true;
    /// Whether the running core can serve the programs of `server`: IPv4 only suits every server, both families suit one without IPv6 only when the core can be told so on the way (`Ipv6Refusal.Prepare`).
    bool FamilyFits(StoredServer server) => _launchAppsIpv4 || !AppsIpv4Only(server) || _plan?["apps_ipv4_mode"] is not null;
    /// Before the new server takes the connections: a program that is told IPv4 only a moment too early loses nothing.
    async Task TellFamilyAsync(StoredServer server, int clash, CancellationToken ct)
    {
        if (_launchAppsIpv4 || _plan?["apps_ipv4_mode"]?.ToString() is not { } mode) return; bool ipv4 = AppsIpv4Only(server); if (ipv4 == _toldIpv4) return;
        await ConnectionSession.SetModeAsync(clash, ipv4 ? mode : Ipv6Refusal.PlainMode, ct); _toldIpv4 = ipv4;
        Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Адреса для приложений: {(ipv4 ? "только IPv4, у нового сервера нет IPv6" : "IPv4 и IPv6")}, соединения не прерваны"));
    }
    bool _toldIpv4;
    /// A connection over IPv4 did not answer, the server has an IPv6 address and the cause could be the family setting or the network: the sentence to show (and, for the setting, a button). Nothing is changed here.
    public event Action<StoredServer, FamilyAdviceKind>? FamilyAdviceReady;
    /// What the setting says now: "auto" (IPv6 first), "v4" (off, or strict IPv4) or "v6".
    public string FamilyMode => StrictFamily.Length > 0 ? StrictFamily : ServerIpv6First ? "auto" : "v4";
    /// The local proxy ports the person chose (Settings; default 1390 SOCKS5+HTTP and 1391 HTTP) and the ports of the running session (they differ when a chosen port was busy).
    /// Local ports a core could not bind (see `Kvn.Cores.LocalPortFailure`): the next plan does not offer them. Kept for the life of the service, a few numbers at most.
    readonly HashSet<int> _avoidPorts = new(); readonly object _avoidGate = new();
    HashSet<int> AvoidSnapshot() { lock (_avoidGate) return new HashSet<int>(_avoidPorts); }
    public void AvoidPort(int port) { lock (_avoidGate) { if (_avoidPorts.Count < 64) _avoidPorts.Add(port); } }
    public int ProxySocksPort { get; set; } = Kvn.Runtime.SingboxContracts.DefaultSocksPort;
    /// The login and password the person put on the local ports, or null (off). Read at every connect.
    public Func<(string User, string Password)?>? LocalProxyAuth { get; set; }
    /// True while the person allowed UDP through the SOCKS5 port that has a password.
    public Func<bool>? LocalProxyAllowUdp { get; set; }
    /// The logins of the phones that use this PC's VPN (owner 2026-12-17, `Sharing.PhoneShare.CoreLogins`), read at every connect; empty = no phones inbound in the plan.
    public Func<IReadOnlyList<(string User, string Password)>>? PhoneLogins { get; set; }
    /// The port the phones were given in their QR codes.
    public int RequestedPhonesPort { get; set; } = Sharing.PhoneShare.DefaultPort;
    /// The one login of the other devices (an iPhone, another computer) while the VPN is shared, or null; read at every connect. Their port speaks HTTP and SOCKS5.
    public Func<(string User, string Password)?>? DeviceLogin { get; set; }
    public int RequestedDevicesPort { get; set; } = Sharing.LanDevices.DefaultPort;
    /// The devices' port of the running connection (0 = not shared) and the password the running core asks for.
    public int DevicesPort => _plan?["devices_port"] is JsonValue v && v.TryGetValue<int>(out var port) ? port : 0;
    public string ActiveDevicePassword { get; private set; } = "";
    /// The running core has its ports without a password open to the home network.
    public bool ActiveShareLan { get; private set; }
    /// The devices of the network that use this PC's VPN right now and did lately (the page «Устройства»).
    public Sharing.LanDevices LanDevices { get; } = new();
    /// The phones' port of the running connection (0 = no phones inbound) and the logins the running core accepts: a phone paired with a login outside them works from the next connection.
    public int PhonesPort => _plan?["phones_port"] is JsonValue v && v.TryGetValue<int>(out var port) ? port : 0;
    public IReadOnlySet<string> ActivePhoneUsers { get; private set; } = new HashSet<string>();
    /// The phones that really used this PC in the last 24 hours (by their source address on the phones' port).
    public Sharing.PhonesSeen PhonesSeen { get; } = new();
    (string User, string Password)? ResolveProxyAuth(TunnelMode mode)
    {
        if (LocalProxyAuth?.Invoke() is not { } auth || auth.Password.Length == 0) return null;
        if (mode == TunnelMode.Proxy && ApplySystemProxy && SystemProxyEnabled) { Log?.Invoke(new SessionEvent(DateTime.Now, "log", "Пароль локального прокси не применён: системный прокси Windows не умеет передавать пароль. Выключите системный прокси, и пароль начнёт действовать")); return null; }
        return auth;
    }
    public int ProxyHttpPort { get; set; } = Kvn.Runtime.SingboxContracts.DefaultHttpPort;
    public int SocksPort => _session?.InternalSocksPort ?? 0;
    public int UserSocksPort => _session?.SocksPort ?? 0;
    /// Set false for tests and machines where the system proxy must stay untouched.
    public bool ApplySystemProxy { get; set; } = true;
    /// The person's switch «Системный прокси Windows»: off = the proxy ports still listen for programs that are set up by hand, but Windows' own proxy setting is not touched.
    public bool SystemProxyEnabled { get; set; } = true;
    /// The person's switch «Переменные прокси для программ» (owner 2026-12-18, on by default): together with the Windows proxy, the user's HTTPS_PROXY / HTTP_PROXY / ALL_PROXY point at the same port, for the
    /// programs that never read the Windows proxy (Codex, Claude Code, Gemini CLI). Given back with the Windows proxy.
    public bool ProxyEnvEnabled { get; set; } = true;

    void TakeProxy(int port)
    {
        var names = PrivateNames.Domains(PrivateNames.ReadWindows());
        _proxy.Enable("127.0.0.1", port, PrivateNames.ProxyBypass(names));
        if (names.Count > 0) Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Мимо прокси оставлены имена частной сети (Tailscale или рабочая сеть), доменов: {names.Count}"));
        if (!ProxyEnvEnabled) return;
        try { _env.Enable("127.0.0.1", port, PrivateNames.NoProxy(names)); Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Переменные прокси для программ: HTTPS_PROXY=http://127.0.0.1:{port} (localhost и локальные сети мимо)")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log?.Invoke(new SessionEvent(DateTime.Now, "log", "Переменные прокси не записаны: " + e.Message)); }
    }

    /// The switch «Переменные прокси для программ» while a proxy-mode tunnel is up: applied at once.
    public Task ApplyProxyEnvLiveAsync(bool on) => Task.Run(async () =>
    {
        await _gate.WaitAsync();
        try
        {
            if (!on) { ReleaseEnv("переменные прокси выключены в настройках"); return; }
            if (!ApplySystemProxy || !SystemProxyEnabled || _session is null || State != LinkState.On || Mode != TunnelMode.Proxy) return;
            TakeProxy(_session.HttpPort);
        }
        finally { _gate.Release(); }
    });
    public event Action<LinkState>? StateChanged;
    /// The REAL stages of a connection attempt, from the start to the end: a share 0..1 that never goes back within an attempt, and the words for the stage (the row of the server, the dashboard and the tray show them).
    public event Action<double, string>? Progress; double _stageShare;
    readonly System.Diagnostics.Stopwatch _attemptWatch = new();
    void Stage(double share, string text) { if (share > _stageShare) _stageShare = share; long at = _attemptWatch.ElapsedMilliseconds; Kvn.Domain.Tracing.Detail("подключение", () => $"{at} мс от начала попытки: {text} ({_stageShare:P0})"); Progress?.Invoke(_stageShare, text); }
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
    WarpHopHealth? _hop; readonly System.Diagnostics.Stopwatch _hopClock = new();
    /// The WARP folder of THIS connect: null when the setting is off or the hop is suspended for this start (no account could be registered directly).
    string? _warpActive; bool _registerWarpViaVpn; DateTime _warpDirectFailedAt = DateTime.MinValue;
    public static readonly TimeSpan WarpDirectRetry = TimeSpan.FromSeconds(600), WarpMasqueBudget = TimeSpan.FromSeconds(12);
    /// The account was registered through the running VPN: the connection has to restart so that it enters through the hop.
    public event Action? WarpAccountRegistered;
    /// A connect attempt ended (connected, failed or cancelled): the facts the client reports are made of.
    public event Action<Kvn.Services.Reports.ConnectAttempt>? Attempt;
    /// A new connect attempt began (its number): the notice of the previous failure leaves the screen.
    public event Action<int>? AttemptStarted;
    int _attemptNumber;
    /// TEST AID for the CPU measurements (KVN_PERF_BISECT, never set in a normal run): T = no traffic stream, P = no per-program traffic polling.
    static readonly string Bisect = Environment.GetEnvironmentVariable("KVN_PERF_BISECT") ?? "";
    /// Core error lines of the whole run, for the support archive.
    public Kvn.Cores.RuntimeErrors.Journal ErrorJournal { get; } = new();
    /// Test seam: how the direct routes reach the API (null: the real ones). A test makes them fail like a provider that resets the request; the registration through the VPN stays real.
    public WarpRequester? WarpDirectRequester { get; set; }
    public const string WarpDirectFailed = "Не удалось зарегистрировать аккаунт WARP напрямую: провайдер блокирует запрос. Это подключение идёт без входа через WARP, адрес сервера на этот раз виден провайдеру. После подключения аккаунт будет зарегистрирован через VPN, и вход через WARP включится сам.";
    public const string WarpViaVpnFailed = "Аккаунт WARP не удалось зарегистрировать и через VPN: подключение работает без входа через WARP. Попытка повторится при следующем подключении.";

    /// The API host's addresses from the trusted DoH, asked only when a route is really tried (a worker thread, like Python's `resolve_bootstrap`).
    Func<IEnumerable<string>> ApiAddresses(CancellationToken ct) => () => Dns.ResolveAsync(WarpApi.Host, ct: ct).GetAwaiter().GetResult().Addresses;
    // ---- the hop that carries nothing is given up (owner 2026-11-27, mobile network): the connection restarts without it ----
    DateTime _warpPauseUntil = DateTime.MinValue;
    /// After a start with the entry that carried nothing the entry is not tried on the same network for this long; traffic is checked 25 s after the connect, then every 12 s, and three silent checks give the entry up
    /// (so that the rotation through the other address blocks and ports of the core has the time it needs on a network that cuts some of them).
    public TimeSpan WarpPause { get; set; } = TimeSpan.FromSeconds(600); public TimeSpan WarpProbeFirst { get; set; } = TimeSpan.FromSeconds(25); public TimeSpan WarpProbeRetry { get; set; } = TimeSpan.FromSeconds(12); public const int WarpProbeFailures = 3;
    /// Test seam: how the probe asks "does traffic cross the connection?" (the real one is one request through the local HTTP proxy).
    public Func<int, Task<bool>> WarpTrafficProbe { get; set; } = port => WarpHopHealth.TrafficPassesThroughAsync(port);
    public event Action? WarpHopGaveUp;
    public const string WarpGaveUp = "Вход через WARP не заработал в этой сети: туннель WARP не пропускает трафик. Подключение перезапускается без входа, адрес сервера на этот раз виден провайдеру. Вход снова будет пробоваться через 10 минут или в другой сети.";
    bool _startedWithIpv6;
    /// May the running session go on over another network? Not when something of it came from the old one: whether the network has IPv6 (the family the server is dialled over, what the programs are told), the WARP entry, a socket bound to the card of the old one.
    public bool FollowsNetwork => State == LinkState.On && _session is { BoundToOtherCard: false } && _hop is null && UplinkHasIpv6() == _startedWithIpv6;
    /// The network changed: a pause earned on the old one says nothing about the new one.
    public void NetworkChanged() => _warpPauseUntil = DateTime.MinValue;

    async Task WatchWarpAsync(int port, StoredServer server, CancellationToken ct)
    {
        try
        {
            if (port <= 0) return; await Task.Delay(WarpProbeFirst, ct); int failures = 0;
            while (State == LinkState.On && ReferenceEquals(Current, server) && _hop is not null)
            {
                if (await WarpTrafficProbe(port)) { WarpLog("[warp-entry] проверка: трафик через вход WARP проходит"); return; }
                if (ct.IsCancellationRequested || State != LinkState.On) return;
                WarpLog($"[warp-entry] проверка: трафик через вход WARP не прошёл ({++failures})");
                if (failures >= WarpProbeFailures)
                {
                    _warpPauseUntil = DateTime.UtcNow + WarpPause;
                    WarpLog("[warp-entry] туннель WARP не пропускает трафик ни по одному кандидату, подключаюсь без входа через WARP"); Notice?.Invoke(WarpGaveUp); WarpHopGaveUp?.Invoke(); return;
                }
                await Task.Delay(WarpProbeRetry, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    void WarpLog(string text) => Log?.Invoke(new SessionEvent(DateTime.Now, "warp", text));

    /// Port of `_ensure_warp_account_steps`: before planning, make sure the account files exist (owner decision 2026-11-25). Direct routes first; when every one fails this start runs WITHOUT the hop and the
    /// account is registered through the VPN as soon as it is up. Returns the folder of the account, or null for "no hop this time".
    async Task<string?> PrepareWarpAsync(CancellationToken ct)
    {
        _registerWarpViaVpn = false; if (WarpDirectory is not { Length: > 0 } dir) return null;
        if (DateTime.UtcNow < _warpPauseUntil) { WarpLog($"[warp-entry] вход через WARP приостановлен после отказа, ещё {(int)(_warpPauseUntil - DateTime.UtcNow).TotalSeconds} с"); return null; }   // a start with the entry carried nothing a moment ago on this network
        var profile = Path.Combine(dir, WarpDelivery.AccountFile); var clock = System.Diagnostics.Stopwatch.StartNew(); WarpOutcome outcome;
        if (WarpDelivery.AccountFileReady(profile)) { WarpLog("[warp-entry] вход через WARP включён, аккаунт WARP готов"); outcome = new(true, "cached", "account file is there"); }
        else if (DateTime.UtcNow - _warpDirectFailedAt < WarpDirectRetry) outcome = new(false, "skipped", "the direct routes failed a moment ago");   // do not make this connect wait for every timeout again
        else
        {
            outcome = await WarpRegistration.EnsureAccountAsync(profile, ApiAddresses(ct), requester: WarpDirectRequester, ct: ct); if (!outcome.Ok) _warpDirectFailedAt = DateTime.UtcNow;
        }
        if (outcome.Ok)
        {
            if (outcome.Route != "cached") WarpLog($"[warp-entry] аккаунт WARP зарегистрирован, путь: {outcome.Route}, {clock.ElapsedMilliseconds} мс");
            // the second account, for the MASQUE tunnel the core falls back to where WireGuard is cut: waited for a short while, a blocked API is told by the budget
            var masqueClock = System.Diagnostics.Stopwatch.StartNew();
            var masque = await WarpMasqueAccount.EnsureAsync(profile, ApiAddresses(ct), budget: WarpMasqueBudget, requester: WarpDirectRequester, ct: ct);
            if (masque.Route != "cached") WarpLog(masque.Ok ? $"[warp-entry] аккаунт MASQUE готов, путь: {masque.Route}, {masque.ElapsedMs} мс" : $"[warp-entry] аккаунт MASQUE не зарегистрирован ({masque.Route}: {masque.Detail}), {masqueClock.ElapsedMilliseconds} мс");
            if (masque.Ok) return dir;
        }
        else WarpLog($"[warp-entry] аккаунт WARP не зарегистрировать напрямую ({outcome.Route}: {outcome.Detail}), {clock.ElapsedMilliseconds} мс");
        _registerWarpViaVpn = true; Notice?.Invoke(WarpDirectFailed); return null;
    }

    /// Port of `_register_warp_via_vpn_steps`: the VPN is up, so the registration request leaves from the VPN server's address. Registered once and reused for good, the MASQUE account too.
    async Task RegisterWarpViaVpnAsync(int httpPort, StoredServer server)
    {
        if (WarpDirectory is not { Length: > 0 } dir) return; var profile = Path.Combine(dir, WarpDelivery.AccountFile);
        if (httpPort <= 0) { WarpLog("[warp-entry] нет локального порта HTTP, аккаунт WARP через VPN не зарегистрировать"); return; }
        var proxy = $"http://127.0.0.1:{httpPort}"; var ct = _connectCts?.Token ?? CancellationToken.None;
        try
        {
            var outcome = await WarpRegistration.EnsureAccountAsync(profile, proxyUrl: proxy, timeout: TimeSpan.FromSeconds(20), ct: ct);
            if (outcome.Ok) { var masque = await WarpMasqueAccount.EnsureAsync(profile, proxyUrl: proxy, timeout: TimeSpan.FromSeconds(20), budget: TimeSpan.FromSeconds(40), ct: ct); if (!masque.Ok) { WarpLog($"[warp-entry] аккаунт MASQUE через VPN не зарегистрирован ({masque.Detail})"); outcome = new(false, masque.Route, masque.Detail); } }
            if (!outcome.Ok) { WarpLog($"[warp-entry] аккаунт WARP через VPN не зарегистрирован ({outcome.Detail})"); Notice?.Invoke(WarpViaVpnFailed); return; }
            if (State != LinkState.On || !ReferenceEquals(Current, server)) return;   // the connection changed meanwhile: the next connect finds the account
            WarpLog("[warp-entry] аккаунт WARP зарегистрирован через VPN, перезапускаю подключение со входом через WARP"); _warpDirectFailedAt = DateTime.MinValue; Notice?.Invoke("Аккаунт WARP зарегистрирован: подключение перезапустится со входом через WARP.");
            WarpAccountRegistered?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { WarpLog($"[warp-entry] аккаунт WARP через VPN: {e.GetType().Name}"); }
    }

    // ---- service slots (docs/SERVICE_SLOTS.md): a server per service next to the main one ----
    /// Every server a slot may use, with what the last checks said about it. Null: no slots (their selectors in the JSON then follow the main server).
    public Func<IReadOnlyList<SlotCandidate>>? SlotCandidates { get; set; }
    /// The user's pins: slot id -> server id.
    public Func<IReadOnlyDictionary<string, string>>? SlotPins { get; set; }
    /// A country per service (slot id -> country code): «Авто» gives the slot only servers of that country.
    public Func<IReadOnlyDictionary<string, string>>? SlotCountries { get; set; }
    /// The filter of `SlotAssigner.Assign` for these candidates (null when no service has a country).
    public Func<string, SlotNode, bool>? SlotAllowed(IReadOnlyList<SlotCandidate> all)
    {
        var countries = SlotCountries?.Invoke(); if (countries is null || countries.Count == 0) return null;
        var byId = all.GroupBy(c => c.Server.Id).ToDictionary(g => g.Key, g => g.First().Country);
        return (slot, n) => !countries.TryGetValue(slot, out var cc) || cc.Length == 0 || string.Equals(byId.GetValueOrDefault(n.Id, ""), cc, StringComparison.OrdinalIgnoreCase);
    }
    /// Servers that failed for a slot (a helper that did not start, a dead YouTube cluster): the next choice skips them until the app restarts or the user pins one again.
    public Dictionary<string, HashSet<string>> SlotFailed { get; } = new();
    /// The slots of the running connection; null while nothing runs.
    public SlotRuntimeService? Slots { get; private set; }
    public event Action? SlotsChanged;
    /// Dead YouTube cache clusters the player still repeats requests to (the tracker reads the same list of connections as the per-program traffic): true when the YouTube slot took the event, so the main server is left alone. Null: no slot logic.
    public Func<IReadOnlyList<string>, bool>? SlotTakesDeadClusters { get; set; }
    /// Every reading of the connections of the running tunnel (the raw Clash API answer, seconds since the connect) with the dead clusters that the slot did NOT take (null = none): the smart check feeds on it.
    public event Action<JsonElement, double, IReadOnlyList<string>?>? ConnectionsRead;
    DeadVideoClusterTracker? _clusters;

    static string ClusterEventLine(ClusterEvent e) => e.Kind switch
    {
        "dead" => $"[youtube] МЁРТВЫЙ КЛАСТЕР {e.Cluster}: {e.Flows} соединений без единого байта ответа за {e.SpanSec:0} с; сброс не поможет, плеер получает тот же кластер (другой сервер получает другой)",
        "recovered" => $"[youtube] кластер {e.Cluster} снова отвечает (был мёртв {e.SpanSec:0} с)",
        _ => $"[youtube] кластер {e.Cluster}: тихое соединение через {e.SpanSec:0} с после здорового не засчитано ({DeadVideoClusterTracker.ExcuseReason(e.SpanSec)})",
    };

    /// One reading of the Clash API connections: the tracker of dead YouTube clusters, then everyone who reads the connections.
    void ObserveClusters(JsonElement root, double seconds, CancellationToken ct)
    {
        PhonesSeen.Observe(root, DateTimeOffset.UtcNow); LanDevices.Observe(root, DateTimeOffset.UtcNow);
        var tracker = _clusters; if (tracker is null) return;
        // Only the connections of a YouTube video host become tree nodes (the tracker looks at no other, so the result is the same as with the whole list): a list of thousands of connections used to be built as a node tree every two seconds
        var connections = new List<JsonNode?>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("connections", out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var c in all.EnumerateArray()) if (MentionsVideoHost(c)) connections.Add(JsonNode.Parse(c.GetRawText()));
        foreach (var e in tracker.Observe(seconds, connections)) Log?.Invoke(new SessionEvent(DateTime.Now, "youtube", ClusterEventLine(e)));
        var active = tracker.ActiveDead(seconds); IReadOnlyList<string>? open = active.Count == 0 ? null : active;
        if (open is not null && SlotTakesDeadClusters is { } takes && takes(open)) open = null;   // with the YouTube slot ticked the slot moves, not the main server
        ConnectionsRead?.Invoke(root, seconds, open);
    }
    static bool MentionsVideoHost(JsonElement connection)
    {
        if (connection.ValueKind != JsonValueKind.Object || !connection.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Object) return false;
        foreach (var key in new[] { "host", "sniffHost" }) if (meta.TryGetProperty(key, out var h) && h.ValueKind == JsonValueKind.String && h.GetString() is { } s && s.Contains("googlevideo", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public IReadOnlyList<SlotRuntimePlan> SlotPlans { get; private set; } = Array.Empty<SlotRuntimePlan>();
    /// The nodes the running slots may be moved to (by server id).
    public IReadOnlyDictionary<string, PlanNode>? SlotNodes { get; private set; }
    string HelperExecutable(Kvn.Domain.ProtocolCore core, string slotId) => Path.GetFullPath(Path.Combine(paths.SlotHelperDirectory, $"{SlotRuntime.HelperCoreName(core)}-slot-{slotId}.exe"));
    public static SlotNode ToSlotNode(SlotCandidate c) => new(c.Server.Id, c.Server.Server, PlanNode.From(c.Server.ToImported(), c.Server.Id).Core, c.IsAlive, c.SpeedMbps, c.PingMs, Full: c.Full);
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

    void Set(LinkState s) { if (s != LinkState.On) SetFamily(null); State = s; StateChanged?.Invoke(s); }

    /// Over which address family the connection to the server runs (4 or 6), read from what the OS shows once connected; null = unknown or not connected.
    public int? Family { get; private set; }
    public event Action<int?>? FamilyChanged;
    void SetFamily(int? family) { if (Family == family) return; Family = family; FamilyChanged?.Invoke(family); }

    /// The first connections of a fresh session may not be in the table yet: ask at 3 and 12 s and take the first answer, then the family does not change under the connection.
    async Task ObserveFamilyAsync(StoredServer server, int? pinned, CancellationToken ct)
    {
        try
        {
            foreach (var wait in new[] { 3, 9 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait), ct); if (State != LinkState.On || !ReferenceEquals(Current, server)) return;
                if (await ConnectionFamily.ObserveAsync(server.Server, pinned, Dns, ct) is { } family) {
                    // Remembered for the ping and the next start; IPv4 only when «IPv6 first» is on, so that a setting that was off does not leave an «IPv4 worked» note
                    // behind that would hold IPv6 back for half an hour once it is turned on.
                    if (StrictFamily.Length == 0 && (family == 6 || ServerIpv6First)) ServerFamily.Memory.Succeeded(server.Server, family);   // a strict choice is never written into the memory the automatic mode reads
                    SetFamily(family); Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"К серверу по {ConnectionFamily.Label(family)}")); return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// A previous run may have died with the system proxy on: put it back before anything else.
    /// At start: a run that ended without giving the proxy back (crash, kill, power loss) left a marker; the user's values return.
    public void RecoverFromCrash() => ReleaseProxy("при запуске, после прошлого запуска");

    /// Gives the Windows system proxy back and says in the journal what happened (field report 2026-12-03: a dead proxy stayed after the VPN was off).
    void ReleaseProxy(string when)
    {
        ReleaseEnv(when);
        var outcome = _proxy.Restore();
        if (outcome == ProxyReleaseOutcome.NothingToDo) return;
        Log?.Invoke(new SessionEvent(DateTime.Now, "log", outcome == ProxyReleaseOutcome.Restored ? $"Системный прокси Windows возвращён к прежнему ({when})" : $"Системный прокси Windows не тронут ({when}): его изменили, пока VPN был включён"));
    }

    void ReleaseEnv(string when)
    {
        ProxyReleaseOutcome outcome;
        try { outcome = _env.Restore(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Переменные прокси не возвращены ({when}): {e.Message}")); return; }
        if (outcome == ProxyReleaseOutcome.NothingToDo) return;
        Log?.Invoke(new SessionEvent(DateTime.Now, "log", outcome == ProxyReleaseOutcome.Restored ? $"Переменные прокси возвращены к прежним ({when})" : $"Переменные прокси не тронуты ({when}): их изменили, пока VPN был включён"));
    }

    /// Every entry of the service runs on the thread pool, never on the caller's thread (2026-12-04 field journal: the synchronous first part of a start, the template, the plan, the files of the cores, ran on the
    /// window's thread up to its first real wait: «ToggleConnect — 417 мс»). The events reach the window through its own dispatcher, as they always did for the automatic switches.
    public Task ConnectAsync(StoredServer server, TunnelMode mode, CancellationToken ct = default, string trigger = Reports.AttemptBlock.User, StartWatch? watch = null) => Task.Run(() => ConnectCoreAsync(server, mode, ct, trigger, watch), CancellationToken.None);

    /// How long the start check of the line may last; only the two helpers have one, a VLESS start asks nothing.
    static long? GivenMs(StoredServer server, ConnectionSession? session) => session is null ? null : server.Scheme.StartsWith("naive", StringComparison.OrdinalIgnoreCase) ? (long)session.NaiveReadyWait.TotalMilliseconds
        : server.Scheme.StartsWith("hy", StringComparison.OrdinalIgnoreCase) ? (long)session.HysteriaReadyWait.TotalMilliseconds : null;

    async Task ConnectCoreAsync(StoredServer server, TunnelMode mode, CancellationToken ct, string trigger, StartWatch? watch)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != LinkState.Off) throw new InvalidOperationException("Уже подключено");
            Set(LinkState.Connecting); Current = server; Mode = mode; _connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct); _stageShare = 0; _attemptWatch.Restart(); Stage(0.04, "Готовлю подключение"); Log?.Invoke(new SessionEvent(DateTime.Now, "start", $"Подключаюсь к серверу «{server.Name}» ({server.Server}), попытка {_attemptNumber + 1}"));   // the NAME next to the address (the file journal masks the address): an archive is readable without guessing
            var attemptClock = System.Diagnostics.Stopwatch.StartNew(); long attemptStartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); int attemptNumber = Interlocked.Increment(ref _attemptNumber); AttemptStarted?.Invoke(attemptNumber);
            ConnectionSession? session = null;
            try
            {
                _warpActive = await PrepareWarpAsync(_connectCts.Token); Stage(0.10, "Читаю настройки и шаблон");
                paths.EnsureTemplate();
                var doc = SingboxContracts.Parse("default.json", File.ReadAllText(paths.TemplateFile));
                var completed = RegionLocked.Complete(doc.Payload, out var regionNote); if (regionNote.Length > 0) { doc = doc with { Payload = completed }; Log?.Invoke(new SessionEvent(DateTime.Now, "log", regionNote)); }
                var bundle = new CoreBundle(paths.CoreDirectory);
                var node = Early(server);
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
                Stage(0.18, "Обход и маскировка готовы"); bool shareLan = ShareLan;
                var proxyAuth = ResolveProxyAuth(mode);
                var env = new SystemPlanEnvironment(bundle, paths.DataDirectory, Dns) { RequestedProxyPorts = (ProxySocksPort, ProxyHttpPort), AvoidPorts = AvoidSnapshot(), LocalProxyAuth = proxyAuth, LocalProxyBlocksUdp = proxyAuth is not null && !(LocalProxyAllowUdp?.Invoke() ?? false), PhoneLogins = PhoneLogins?.Invoke() ?? Array.Empty<(string, string)>(), RequestedPhonesPort = RequestedPhonesPort, DeviceLogin = DeviceLogin?.Invoke(), RequestedDevicesPort = RequestedDevicesPort };
                string? strict = StrictFamily switch { "v4" => "ipv4_only", "v6" => "ipv6_only", _ => null }; bool v6 = strict is null && ServerIpv6First && UplinkIpv6.Has();
                if (strict is not null) Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Семейство адреса сервера: только {(StrictFamily == "v4" ? "IPv4" : "IPv6")}, без запасного пути"));
                var pool = node.Core is not (Kvn.Domain.ProtocolCore.SingBox or Kvn.Domain.ProtocolCore.Xray) ? null : PoolProvider?.Invoke().Where(x => x.Id == server.Id || !XrayQuarantined(x)).Select(Early).Select(x => Masking is { } m ? m.Mask(x) : x).ToList();
                bool appsIpv4 = AppsIpv4Only(server); _launchAppsIpv4 = appsIpv4; _toldIpv4 = false;
                if (mode == TunnelMode.Tun) Log?.Invoke(new SessionEvent(DateTime.Now, "log", "TUN: выход наружу через адаптеры со шлюзом: " + NetworkFingerprint.Describe()));   // more than one = the core picks one of them for every direct connection
                Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Адреса для приложений: {(appsIpv4 ? "только IPv4" : "IPv4 и IPv6")} (настройка: {AppsFamily}, IPv6 у сервера: {((RowHasIpv6?.Invoke(server) ?? false) ? "есть" : "нет")}, IPv6 у сети: {(UplinkHasIpv6() ? "есть" : "нет")})"));
                _startedWithIpv6 = UplinkHasIpv6();
                var plan = mode == TunnelMode.Tun ? RuntimePlanner.PlanTun(doc, node, env, "default.json", pool, shareLan, v6, strict, appsIpv4) : RuntimePlanner.PlanProxy(doc, node, env, "default.json", pool, v6, strict, appsIpv4, shareLan);
                var slotPlans = new List<SlotRuntimePlan>(); var slotNodeCache = new Dictionary<string, PlanNode>();
                if (SlotCandidates is { } candidates && SlotRuntime.SlotSelectorIds((JsonObject)plan["singbox_config"]!).Count > 0)
                {
                    var all = candidates(); var nodes = all.Select(ToSlotNode).ToList(); var byId = all.GroupBy(c => c.Server.Id).ToDictionary(g => g.Key, g => g.First());
                    var slotIds = SlotRuntime.SlotSelectorIds((JsonObject)plan["singbox_config"]!);
                    IReadOnlySet<string> Keys(SlotNode n) { var keys = new HashSet<string>(SlotAssigner.DefaultHostKeys(n)); if (!string.IsNullOrEmpty(n.Server)) foreach (var a in env.CachedAddresses(n.Server)) keys.Add(a); return keys; }
                    var assignments = SlotAssigner.Assign(slotIds, nodes, server.Id, SlotPins?.Invoke() ?? new Dictionary<string, string>(), SlotFailed, Keys, SlotAllowed(all));
                    var assigned = new Dictionary<string, SlotAssigned?>();
                    foreach (var a in assignments) assigned[a.SlotId] = a.Node is null ? null : new SlotAssigned(a.Node, Early(byId[a.Node.Id].Server));
                    bool helpersAllowed = mode == TunnelMode.Tun || _warpActive is not { Length: > 0 };
                    slotPlans = SlotPlanner.Attach(plan, assigned, server.Id, v6, helpersAllowed, env, HelperExecutable, strict);
                    var reasons = assignments.Where(a => a.Reason.Length > 0).ToDictionary(a => a.SlotId, a => a.Reason);
                    slotPlans = slotPlans.Select(p => reasons.TryGetValue(p.SlotId, out var why) ? p with { Note = string.Join("; ", new[] { p.Note, why }.Where(x => x.Length > 0)) } : p).ToList();
                    foreach (var c in all) slotNodeCache[c.Server.Id] = Early(c.Server);
                }
                SlotPlans = slotPlans; Stage(0.34, "План подключения собран");
                if (_warpActive is { Length: > 0 } warpDir)
                {
                    var profile = Path.Combine(warpDir, WarpDelivery.AccountFile);
                    WarpPlan.Apply(plan, profile, mode == TunnelMode.Tun, env, slotPlans.Where(p => p.Helper is not null).Select(p => HelperExecutable(p.Helper!.Core, p.SlotId))); _hop = new WarpHopHealth(); _hopClock.Restart();
                    Log?.Invoke(new SessionEvent(DateTime.Now, "warp", $"[warp-entry] вход через WARP: серверов через вход={plan["warp_entry"]!["chained"]}, правил помощников={plan["warp_entry"]!["rerouted"]}, план {plan["warp_entry_millis"]} мс"));
                }
                else _hop = null;
                session = new ConnectionSession(bundle, paths.RuntimeDirectory, Dns) { Journal = ErrorJournal, NaiveTakesPackets = TakesPackets?.Invoke(server) == true, Ipv6First = v6, StrictFamily = StrictFamily switch { "v4" => 4, "v6" => 6, _ => null } }; watch?.Follow(session, ct); _starting = session;
                try { OwnFetchRoute.Apply(plan, SubscriptionHosts?.Invoke() ?? Array.Empty<string>()); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }   // never stops a connect
                if (mode == TunnelMode.Tun) TailscaleBeside.Apply((JsonObject)plan["singbox_config"]!);
                if (RouteGuard.DropRulesWithoutOutbound((JsonObject)plan["singbox_config"]!) is { Count: > 0 } brokenRules)
                {   // the core would refuse to start at all; the rest of the person's routing still works
                    foreach (var line in brokenRules) Log?.Invoke(new SessionEvent(DateTime.Now, "log", "Маршрутизация: пропущено " + line));
                    Notice?.Invoke($"В маршрутизации {(brokenRules.Count == 1 ? "есть правило" : $"есть {brokenRules.Count} правила")} без выхода, они пропущены, чтобы подключение работало: {string.Join("; ", brokenRules)}. Исправьте их на странице «Маршрутизация».");
                }
                StaleDns.Apply((JsonObject)plan["singbox_config"]!);
                if (DnsRuleStrategy.Apply((JsonObject)plan["singbox_config"]!) is { Left: > 0 } old) Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"DNS: правил со своей стратегией адресов, которые ядро понимает только по-старому: {old.Left}"));
                if (!appsIpv4 && "kvn-ipv4-" + Guid.NewGuid().ToString("N")[..8] is var ipv4Mode && Ipv6Refusal.Prepare((JsonObject)plan["singbox_config"]!, ipv4Mode)) plan["apps_ipv4_mode"] = ipv4Mode;
                if (mode == TunnelMode.Tun) await KeepSlotHelpersOutOfTunAsync(plan, slotPlans, slotNodeCache, _connectCts.Token);   // the slots' own NaiveProxy / Hysteria copies, like the main helper (HelperOutsideTun)
                if (mode == TunnelMode.Tun) await LetGoOfTunAsync();
                session.Event += OnSessionEvent; Stage(0.38, "Запускаю ядра");
                try { await session.StartAsync(plan, _connectCts.Token); Stage(0.84, "Ядра отвечают"); }
                finally { if (session.PrunedOutboundTags.Count > 0) QuarantineRefused(plan, session.PrunedOutboundTags, server); }   // after a failed start too: the next attempt met the same refused servers from the beginning
                session.FlushNoticeSummaries();
                _session = session; _starting = null; _plan = plan; ActivePhoneUsers = env.PhoneLogins.Select(l => l.User).ToHashSet(); ActiveDevicePassword = env.DeviceLogin?.Password ?? ""; ActiveShareLan = shareLan; session.SlotHelperDirectory = paths.SlotHelperDirectory;
                if (slotPlans.Count > 0 && (plan["clash_api_port"]?.GetValue<int>() ?? 0) is var slotClash and > 0) await StartSlotsAsync(session, plan, slotPlans, slotClash, server.Id, slotNodeCache, mode, _connectCts.Token);
                if (mode == TunnelMode.Proxy && ApplySystemProxy && SystemProxyEnabled) { Stage(0.90, "Включаю системный прокси"); TakeProxy(session.HttpPort); }
                ConnectedAt = DateTime.Now;
                if (plan["clash_api_port"] is JsonValue p && p.TryGetValue<int>(out var clash) && clash > 0)
                {
                    _clusters = new DeadVideoClusterTracker();
                    _trafficCts = new CancellationTokenSource(); var token = _trafficCts.Token; if (!Bisect.Contains('T')) _traffic = Task.Run(() => TrafficMonitor.RunAsync(clash, s => Traffic?.Invoke(s), token));
                    History?.StartSession(server.Name, mode == TunnelMode.Tun ? "singbox" : "singbox-proxy");
                    var collector = new ProcessTrafficCollector(); if (!Bisect.Contains('P')) _processes = Task.Run(() => ProcessTrafficMonitor.RunAsync(clash, collector, snaps => { History?.UpdateSession(snaps); ProcessStats?.Invoke(snaps); }, () => History?.SavePeriodic(), token, (root, seconds) => ObserveClusters(root, seconds, token)));   // detached from the caller's context: a UI thread that is busy (or closing) must never be needed to stop it
                }
                Stage(1.0, "Подключено"); Set(LinkState.On); Dns.RefreshInBackground(server.Server); if (mode == TunnelMode.Tun) (_tailscale ??= new(() => State == LinkState.On && Mode == TunnelMode.Tun ? TunInterface : null, () => TunIsShared?.Invoke() == true, m => Log?.Invoke(new SessionEvent(DateTime.Now, "log", m)))).Watch();
                if (Zapret is { BypassRuleActive: true } bypassed) { var verifyToken = _connectCts!.Token; var verified = session; _ = Task.Run(() => VerifyBypassAsync(bypassed, verified, server, verifyToken)); }
                else if (Zapret is { } tryZapret && tryZapret.CanTryBypass(node)) { var verifyToken = _connectCts!.Token; var verified = session; var tried = node; _ = Task.Run(() => VerifyWithoutBypassAsync(tryZapret, verified, server, tried, verifyToken)); }
                { var familyPinned = session.PinnedFamily; var familyToken = _connectCts!.Token; _ = Task.Run(() => ObserveFamilyAsync(server, familyPinned, familyToken)); }
                { var sidecar = plan["xray_sidecar"] as JsonObject; Kvn.Services.Reports.Relay? relay = sidecar is not null && sidecar["relay_port"] is JsonValue rp && rp.TryGetValue<int>(out var relayPort) ? new(relayPort, sidecar["relay_username"]?.ToString() ?? "", sidecar["relay_password"]?.ToString() ?? "") : null;
                    Attempt?.Invoke(new Kvn.Services.Reports.ConnectAttempt(server, mode, true, false, null, attemptClock.ElapsedMilliseconds, attemptStartedAt, attemptNumber, relay, session.HttpPort) { Trigger = trigger, LimitMs = GivenMs(server, session), EntryAnswerMs = session?.EntryAnswerMs, FirstDataMs = session?.FirstDataMs, Entry = session is null ? null : session.AskEntryAsync }); }
                if (_hop is not null) { var watchPort = session.HttpPort; var watchToken = _connectCts!.Token; _ = Task.Run(() => WatchWarpAsync(watchPort, server, watchToken)); }
                if (_registerWarpViaVpn) { var vpnPort = session.HttpPort; _ = Task.Run(() => RegisterWarpViaVpnAsync(vpnPort, server)); }
                if (mode == TunnelMode.Tun && Zapret is { Available: true } z2) _ = Task.Run(() => z2.CheckTunnelConflictAsync(TunnelOpensAsync, () => State == LinkState.On && Mode == TunnelMode.Tun && ReferenceEquals(Current, server), () => ZapretConflict?.Invoke()));   // once per TUN connect: is Zapret in the tunnel's way?   // keep the remembered address of this server fresh (at most once per ten minutes)
            }
            catch (Exception attemptError)
            {
                // a start stopped because a spare line had answered is this server's failure (it said nothing), not a click on «Стоп»
                bool overtaken = attemptError is OperationCanceledException && watch is { Overtaken: true }, cancelled = attemptError is OperationCanceledException && !overtaken; _starting = null;
                Attempt?.Invoke(new Kvn.Services.Reports.ConnectAttempt(server, mode, false, cancelled, cancelled ? null : overtaken ? (PlanNode.From(server.ToImported(), server.Id).Core == Kvn.Domain.ProtocolCore.Amnezia ? ConnectionSession.AmneziaHandshake + ": сервер молчит, другой уже ответил" : "Ни один запрос не прошёл через сервер, другой за это время ответил") : attemptError.Message, attemptClock.ElapsedMilliseconds, attemptStartedAt, attemptNumber, null, 0, overtaken ? "ProbeFailed" : attemptError is Kvn.Cores.SessionException se ? se.Kind : attemptError is ArgumentException ? "ConfigRefused" : "") { Trigger = trigger, LimitMs = GivenMs(server, session), EntryAnswerMs = session?.EntryAnswerMs, FirstDataMs = session?.FirstDataMs });
                if (attemptError is not OperationCanceledException && Kvn.Services.FamilyAdvice.FailureLooksLikeNoAnswer(attemptError.Message)) _ = Task.Run(() => AdviseFamilyAsync(server));
                if (ApplySystemProxy) ReleaseProxy("неудачная попытка подключения");   // the proxy may already point at this attempt's port (it is set at 90 %): never leave it on a dead port
                if (session is not null) { session.Event -= OnSessionEvent; await session.DisposeAsync(); }
                _session = null; Slots?.Stop(); Slots = null; SlotNodes = null; SlotPlans = Array.Empty<SlotRuntimePlan>(); Current = null; if (Zapret is not null) await Zapret.ReleaseAsync(); Set(LinkState.Off); throw;
            }
        }
        finally { _gate.Release(); }
    }

    /// The Zapret bypass of the server can itself break the tunnel (2026-12-18: on the entry tihonest alt9 let 2 of 16 connects through, 16 of 16 without it; the path loses the split ClientHello and the
    /// cores still report «connected»). One request through the tunnel right after the connect; when it fails, the rule goes for this server and a second request says whether that was it.
    async Task VerifyBypassAsync(ZapretService zapret, ConnectionSession session, StoredServer server, CancellationToken ct)
    {
        string first;
        try { await session.ProbeAsync(timeout: TimeSpan.FromSeconds(8), ct: ct); return; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e) { first = e.Message; }
        if (ct.IsCancellationRequested || !ReferenceEquals(_session, session) || State != LinkState.On) return;
        var name = zapret.BypassStrategyName;
        try { if (!await zapret.DropBypassForSessionAsync(ct)) return; } catch (OperationCanceledException) { return; }
        // The core may still hold the connection the rule broke (a gRPC transport keeps one HTTP/2 connection and answers 502 through it until it dies): a few tries, the last one about 20 s after the drop.
        string? lastError = null; TimeSpan took = default;
        foreach (var pause in new[] { 2, 4, 6 })
        {
            try { await Task.Delay(TimeSpan.FromSeconds(pause), ct); took = await session.ProbeAsync(timeout: TimeSpan.FromSeconds(8), ct: ct); lastError = null; break; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { lastError = e.Message; }
        }
        try
        {
            if (lastError is not null) throw new IOException(lastError);
            Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Обход Zapret «{name}» мешал серверу «{server.Name}» (запрос через туннель: {first}); без него ответ за {(int)took.TotalMilliseconds} мс. Для этого сервера обход выключен на {ZapretService.HurtDays} дней"));
            Notice?.Invoke($"Обход Zapret для сервера «{ServerNaming.WithoutFlag(server.Name)}» мешал подключению: без него сервер работает. Для этого сервера обход выключен на {ZapretService.HurtDays} дней");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { zapret.ForgetHurt(zapret.LastDropped); Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Сервер «{server.Name}» не отвечает и без обхода Zapret ({e.Message}): дело не в обходе, обход для него остаётся")); }
    }

    /// The bypass is off (the default since 0.9.52, owner 2026-12-18 «включать только если реально не работает»): one request through the tunnel right after the connect; when it fails, the server's rule goes
    /// on live and the request is retried for about 20 s. With an answer the server keeps the rule (`ZapretService.NeededDays`), and the person is told; without one the rule goes again.
    async Task VerifyWithoutBypassAsync(ZapretService zapret, ConnectionSession session, StoredServer server, PlanNode node, CancellationToken ct)
    {
        string first;
        try { await session.ProbeAsync(timeout: TimeSpan.FromSeconds(8), ct: ct); return; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e) { first = e.Message; }
        if (ct.IsCancellationRequested || !ReferenceEquals(_session, session) || State != LinkState.On) return;
        IReadOnlyList<string>? ips; try { ips = await zapret.TryBypassForSessionAsync(node, ct); } catch (OperationCanceledException) { return; }
        if (ips is null) return;
        string? lastError = null; TimeSpan took = default;
        foreach (var pause in new[] { 2, 4, 6 })
        {
            try { await Task.Delay(TimeSpan.FromSeconds(pause), ct); took = await session.ProbeAsync(timeout: TimeSpan.FromSeconds(8), ct: ct); lastError = null; break; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { lastError = e.Message; }
        }
        if (lastError is null)
        {
            zapret.ConfirmNeeded(ips);
            Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Сервер «{server.Name}» без обхода Zapret не отвечал ({first}), с обходом ответ за {(int)took.TotalMilliseconds} мс: для этого сервера обход включён на {ZapretService.NeededDays} дней"));
            Notice?.Invoke($"Сервер «{ServerNaming.WithoutFlag(server.Name)}» без обхода Zapret не работал, с обходом работает: для этого сервера обход включён");
        }
        else { try { await zapret.UndoTryAsync(ct); } catch (OperationCanceledException) { } Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Сервер «{server.Name}» не отвечает ни без обхода Zapret ({first}), ни с ним ({lastError})")); }
    }

    /// After a failed attempt: does the server have an IPv6 address (asked over DoH, never plain DNS), and is the family setting or the network what stands in the way? Only then the person is told; the answer is a sentence, never a change of a setting.
    async Task AdviseFamilyAsync(StoredServer server)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var resolved = await Dns.ResolveAsync(server.Server, TimeSpan.FromSeconds(3), cts.Token, allowSystem: false);
            var kind = Kvn.Services.FamilyAdvice.Decide(FamilyMode, UplinkIpv6.Has(), Kvn.Services.FamilyAdvice.HasIpv6(resolved.Addresses));
            Log?.Invoke(new SessionEvent(DateTime.Now, "log", kind == FamilyAdviceKind.None ? "[family] совет по семейству адреса: не нужен" : $"[family] совет по семейству адреса: {kind}"));
            if (kind != FamilyAdviceKind.None) FamilyAdviceReady?.Invoke(server, kind);
        }
        catch (Exception e) when (e is OperationCanceledException or System.Net.Sockets.SocketException or IOException) { }
    }

    void OnSessionEvent(SessionEvent e)
    {
        Log?.Invoke(e);
        if (e.Kind == "log") lock (_coreLines) { _coreLines.Enqueue((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), e.Text)); while (_coreLines.Count > CoreLinesKept) _coreLines.Dequeue(); }
        if (State == LinkState.Connecting) { if (e.Kind == "start") Stage(Math.Min(0.76, _stageShare + 0.12), e.Text); else if (e.Kind == "connected") Stage(0.80, "Соединение поднято, проверяю связь"); }
        if (_hop is { } hop && e.Kind == "log")
        {
            if (hop.Timeline(e.Text, _hopClock.Elapsed.TotalSeconds) is { } step) Log?.Invoke(new SessionEvent(DateTime.Now, "warp", "[warp-entry] " + step));
            if (hop.Observe(e.Text) is { } warning) Notice?.Invoke(warning);
        }
        if (e.Kind == "failed" && State == LinkState.On) _ = Task.Run(async () => { await DisconnectAsync(); Dropped?.Invoke(e.Text); });
    }

    /// The system proxy goes back first and synchronously: a dead proxy left behind is the worst failure (the user has no internet), so nothing may stand in front of it.
    public void RestoreSystemProxy() { if (ApplySystemProxy) ReleaseProxy("при выходе"); }
    /// Windows is ending the session (shutdown, restart, sign-out): the proxy goes back before the process is ended.
    public void ReleaseProxyForSessionEnd() { if (ApplySystemProxy) ReleaseProxy("Windows завершает сеанс"); }

    /// The «Системный прокси Windows» switch while a proxy-mode tunnel is up: it is only Windows' own proxy setting, so it is applied at once instead of at the next connection (owner 2026-12-06,
    /// «I'm turning off the system proxy, but the mode stays enabled»). Under the gate, so it never races a start or a stop; a start in progress already reads `SystemProxyEnabled` itself.
    public Task ApplySystemProxyLiveAsync(bool on) => Task.Run(async () =>
    {
        await _gate.WaitAsync();
        try
        {
            if (!ApplySystemProxy || _session is null || State != LinkState.On || Mode != TunnelMode.Proxy) return;
            if (on) { TakeProxy(_session.HttpPort); Log?.Invoke(new SessionEvent(DateTime.Now, "log", $"Системный прокси Windows включён сразу, без переподключения: 127.0.0.1:{_session.HttpPort}")); }
            else ReleaseProxy("системный прокси выключен в настройках");
        }
        finally { _gate.Release(); }
    });

    /// Whoever shares this PC's network (`HotspotRoute`) lets go of it here: before a TUN ends, while the adapter still exists, and before one starts. At most 8 s.
    public Func<Task>? BeforeTunChanges { get; set; }
    /// The devices of our access point go out through the TUN now (`TailscaleWay` leaves the adapter as it is then).
    public Func<bool>? TunIsShared { get; set; }
    Sharing.TailscaleWay? _tailscale;
    async Task LetGoOfTunAsync() { if (BeforeTunChanges is not { } before) return; try { await before().WaitAsync(TimeSpan.FromSeconds(8)); } catch (Exception e) when (e is not OutOfMemoryException) { Log?.Invoke(new SessionEvent(DateTime.Now, "log", "Общий доступ Windows не отпущен: " + e.Message)); } }

    /// The other programs wait while the app moves the connection between two adapters (`TrafficHold`); our own program and the cores go on.
    public IDisposable HoldTraffic() => TrafficHold.Begin((Directory.Exists(paths.CoreDirectory) ? Directory.GetFiles(paths.CoreDirectory, "*.exe") : []).Append(Environment.ProcessPath ?? ""), line => Log?.Invoke(new SessionEvent(DateTime.Now, "log", line)));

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
            if (ApplySystemProxy) ReleaseProxy("отключение");
            if (Mode == TunnelMode.Tun) { await LetGoOfTunAsync(); T("TUN никем не занят"); }
            var s = _session; _session = null; s.Event -= OnSessionEvent; Slots?.Stop(); Slots = null; SlotNodes = null; SlotPlans = Array.Empty<SlotRuntimePlan>(); await s.DisposeAsync(); T("ядра остановлены");
            Current = null; ConnectedAt = null; if (Zapret is not null) await Zapret.ReleaseAsync(); Set(LinkState.Off); T("готово");
        }
        finally { _gate.Release(); }
    }

    /// Starts the helpers of the slots and pins their selectors. A slot never fails the main connection: whatever goes wrong here is a line in the log and the slot follows the main server.
    /// A slot's own NaiveProxy or Hysteria copy dials its server with its own sockets exactly like the main helper: its server's addresses leave the TUN too (HelperOutsideTun), before the core starts.
    async Task KeepSlotHelpersOutOfTunAsync(JsonObject plan, IReadOnlyList<SlotRuntimePlan> slotPlans, Dictionary<string, PlanNode> nodes, CancellationToken ct)
    {
        if (plan["singbox_config"] is not JsonObject config) return;
        foreach (var slot in slotPlans)
        {
            if (slot.Helper is not { Core: Kvn.Domain.ProtocolCore.Naive or Kvn.Domain.ProtocolCore.Hysteria } helper || !nodes.TryGetValue(helper.NodeId, out var node) || node.Server.Length == 0) continue;
            try { HelperOutsideTun.Apply(config, HelperExecutable(helper.Core, slot.SlotId), (await Dns.ResolveAsync(node.Server, ct: ct)).Addresses); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { }   // no address: the slot copy keeps its process rule
        }
    }

    async Task StartSlotsAsync(ConnectionSession session, JsonObject plan, IReadOnlyList<SlotRuntimePlan> plans, int clash, string mainId, Dictionary<string, PlanNode> nodes, TunnelMode mode, CancellationToken ct)
    {
        var providerTags = new Dictionary<string, string>(); if (plan["provider_payload"] is not null && plan["selector_tags"] is JsonObject tags) foreach (var kv in tags) providerTags[kv.Key] = kv.Value!.ToString();
        var slots = new SlotRuntimeService(session, plans, clash, providerTags, mainId, () => mode == TunnelMode.Tun || _warpActive is not { Length: > 0 }, n => Masking is { } m ? m.Mask(n) : n, SlotRuntime.SlotsAnswerIpv4Only((JsonObject)plan["singbox_config"]!, plans.Select(x => x.SlotId)));
        slots.Log += text => Log?.Invoke(new SessionEvent(DateTime.Now, "slots", text)); slots.Changed += () => SlotsChanged?.Invoke();
        slots.HelperFailed += (slot, node) => { lock (SlotFailed) { if (!SlotFailed.TryGetValue(slot, out var set)) SlotFailed[slot] = set = new(); set.Add(node); } };
        Slots = slots; SlotNodes = nodes;
        try { using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(60)); await slots.StartAsync(id => nodes.GetValueOrDefault(id), limit.Token); }
        catch (Exception e) when (e is OperationCanceledException or SessionException or IOException or InvalidOperationException) { if (ct.IsCancellationRequested) throw; Log?.Invoke(new SessionEvent(DateTime.Now, "slots", $"[slots] запуск сервисов прерван: {e.Message}")); }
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
    public Task<bool> TrySwitchAsync(StoredServer server, CancellationToken ct = default, bool keepOpen = false) => Task.Run(() => TrySwitchCoreAsync(server, ct, keepOpen), CancellationToken.None);
    async Task<bool> TrySwitchCoreAsync(StoredServer server, CancellationToken ct, bool keepOpen)
    {
        if (keepOpen && MovesBeside(server)) return await MoveNaiveAsync(server, ct);
        if (State != LinkState.On || _session is null || _plan is null || _plan["selector_tags"] is not JsonObject tags || tags[server.Id] is not { } tag || _plan["clash_api_port"] is not JsonValue p || !p.TryGetValue<int>(out var clash) || clash <= 0) return false;
        if (Zapret is { } z && !z.IdleForSwitch) return false;
        if (!FamilyFits(server)) return false;   // the person's template uses the modes of the core itself: another family = a reconnect
        try
        {
            await TellFamilyAsync(server, clash, ct);
            switch (_plan["outcome"]?.ToString())
            {
                case "native_singbox": await ConnectionSession.SelectOutboundAsync(clash, "proxy", tag.ToString(), ct, 4.0, keepOpen); break;
                case "hybrid_xray_sidecar":
                    var previous = Current is { } now && tags[now.Id] is { } was ? was.ToString() : "";
                    if (!await _session.SwitchXrayPoolAsync(_plan, tag.ToString(), previous, ct, keepOpen)) return false;
                    break;
                default: return false;
            }
        }
        catch (SessionException) { return false; }
        Current = server; return true;
    }

    /// NaiveProxy has no pool: one client is one server. The new connections go to the client of ANOTHER server beside the running one (`ConnectionSession.MoveNaiveAsync`), the open ones stay where they are.
    static readonly TimeSpan KeepOldServer = TimeSpan.FromMinutes(45);
    bool MovesBeside(StoredServer server) => State == LinkState.On && _session is { } session && _hop is null && Zapret is null or { IdleForSwitch: true } && _plan?["naive_sidecar"] is JsonObject && server.Id != Current?.Id
        && PlanNode.From(server.ToImported(), server.Id).Core == Kvn.Domain.ProtocolCore.Naive && _session!.CanMoveNaive(TakesPackets?.Invoke(server) == true) && FamilyFits(server);
    async Task<bool> MoveNaiveAsync(StoredServer server, CancellationToken ct)
    {
        if (_session is not { } session || _plan?["naive_sidecar"] is not JsonObject running) return false; Kvn.Import.NaiveKey key; try { key = Kvn.Import.NaiveKey.Parse((server.ToImported().Link ?? "").Trim()); } catch (Kvn.Import.NaiveKeyException) { return false; }
        try { await TellFamilyAsync(server, _plan["clash_api_port"]?.GetValue<int>() ?? 0, ct); } catch (SessionException) { return false; }
        if (!await session.MoveNaiveAsync(NaiveTwin.OfServer(running, key, null), KeepOldServer, ct)) return false; Current = server; return true;
    }

    /// The servers a switch that keeps the open connections reaches without a restart: the pool of the core, or every NaiveProxy server the running front fits; empty = none.
    public IReadOnlySet<string> HotIds => State == LinkState.On && _plan?["naive_sidecar"] is JsonObject ? HotNaive?.Invoke().Where(s => s.Id == Current?.Id || MovesBeside(s)).Select(s => s.Id).ToHashSet() ?? new HashSet<string>() : PoolIds;
    /// Every stored server (the supervisor gives them).
    public Func<IReadOnlyList<StoredServer>>? HotNaive { get; set; }
    IReadOnlySet<string> PoolIds => State == LinkState.On && _plan?["selector_tags"] is JsonObject tags ? tags.Select(kv => kv.Key).ToHashSet() : new HashSet<string>();

    /// A server that went silent in the running session is not dialled any more (see `ConnectionSession.PauseServerDialsAsync`); false = this connection has nothing to pause.
    public bool ServerDialsPaused => _session?.ServerDialsPaused ?? false;
    public bool CanPauseServerDials => _session?.CanPauseServerDials ?? false;
    public Task<bool> PauseServerDialsAsync() => _session?.PauseServerDialsAsync() ?? Task.FromResult(false);
    public bool CanRenewServerConnection => _session?.CanRenewServerConnection ?? false;
    public Task<bool> RenewServerConnectionAsync(TimeSpan timeout, CancellationToken ct) => _session?.RenewServerConnectionAsync(timeout, ct) ?? Task.FromResult(false);
    /// A second connection to the same server beside one that still carries a download (`ConnectionSession.OpenBesideAsync`); NaiveProxy only.
    public bool CanOpenBeside => _session?.CanOpenBeside ?? false;
    public Task<bool> OpenBesideAsync(CancellationToken ct) => _session?.OpenBesideAsync(ct) ?? Task.FromResult(false);
    public Task<(string Text, int Reconnects)?> PacketReportAsync(bool probe, CancellationToken ct) => _session?.PacketReportAsync(probe, ct) ?? Task.FromResult<(string, int)?>(null);
    /// The short breaks of the main line since the last call (`ConnectionSession.LinePausesAsync`): the outbounds that lead to the main server under their fixed names and, in the pool of sing-box, the server's own; a service on a server of its own is another line.
    public async Task<Kvn.Services.Reports.LinePauses?> LinePausesAsync(StoredServer server, bool newNetwork, CancellationToken ct)
    {
        if (_session is not { } session || await session.LinePausesAsync(newNetwork, ct) is not { } text) return null; var own = _plan?["selector_tags"] is JsonObject tags ? tags[server.Id]?.ToString() : null;
        var names = new HashSet<string>(RuntimePlanner.HybridRelayTags.Concat(session.NaiveTags)) { "proxy" }; if (own is not null) { names.Add(own); names.Add(own[(own.IndexOf('/') + 1)..]); }
        return Kvn.Services.Reports.LinePauses.Parse(text).Where(kv => names.Contains(kv.Key)).Select(kv => kv.Value).Aggregate((Kvn.Services.Reports.LinePauses?)null, (sum, x) => sum is null ? x : sum + x);
    }
    public Task<bool?> ClientAnswersAsync(TimeSpan limit, CancellationToken ct) => _session?.ClientAnswersAsync(limit, ct) ?? Task.FromResult<bool?>(null);
    public Task<TimeSpan?> FirstSiteAsync(TimeSpan limit, CancellationToken ct) => _session?.FirstSiteAsync(limit, ct) ?? Task.FromResult<TimeSpan?>(null);
    /// The connection enters through Cloudflare WARP: the servers are not touched from here, so no spare line can be asked.
    public bool UnderWarpEntry => _hop is not null;
    public Task<int> SilentSitesAsync(TimeSpan limit, CancellationToken ct) => _session?.SilentSitesAsync(limit, ct) ?? Task.FromResult(0);
    public Task CloseConnectionsAsync(IEnumerable<string> ids, CancellationToken ct) => _session?.CloseConnectionsAsync(ids, ct) ?? Task.CompletedTask;
    /// The connections of the main server that are open now, as the rule of `TalkFlows` sees them.
    public async Task<TalkFlows> OpenFlowsAsync(CancellationToken ct)
    {
        if (_plan?["clash_api_port"] is not JsonValue p || !p.TryGetValue<int>(out var clash) || clash <= 0 || await ClashApi.ConnectionsBytesAsync(clash, ct) is not { } bytes) return TalkFlows.None;
        try { using var doc = JsonDocument.Parse(bytes); return TalkFlows.Of(doc.RootElement, IsOfMainServer); } catch (JsonException) { return TalkFlows.None; }
    }
    /// Does a connection with this chain of outbounds go through the main server (a service on a server of its own does not).
    public bool IsOfMainServer(IReadOnlyList<string> chain) => Slots is not { } slots || !slots.ActiveSlots.Any(id => chain.Contains(Kvn.Slots.SlotConfig.SelectorTag(id)));
    public Task<bool> ResumeServerDialsAsync(CancellationToken ct) => _session?.ResumeServerDialsAsync(ct) ?? Task.FromResult(false);
    /// Where a check of the server itself ends (`ConnectionSession.CheckServerAsync`); not done under the WARP entry, whose point is that the server is never touched from here.
    public Task<Kvn.Outage.ServerCheck> CheckServerAsync(TimeSpan timeout, CancellationToken ct) => _hop is not null || _session is null ? Task.FromResult(Kvn.Outage.ServerCheck.NotPossible) : _session.CheckServerAsync(timeout, ct);
    /// The number of the current connection attempt (a report about the running line names it).
    public int AttemptNumber => _attemptNumber;
    /// One real request through the running tunnel (the "ping" of the connected server).
    public Task<TimeSpan> ProbeAsync(CancellationToken ct = default, TimeSpan? timeout = null) => (_session ?? throw new InvalidOperationException("Не подключено")).ProbeAsync(timeout: timeout, ct: ct);

    public async ValueTask DisposeAsync() { await DisconnectAsync(); }
}
