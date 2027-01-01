using System.Text.Json.Nodes;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Masking;
using Kvn.Services;
using Kvn.Services.Reports;
using Kvn.Services.Servers;
using Kvn.Services.Sharing;
using Kvn.Services.Diagnostics;
using Kvn.Services.Diagnostics.PathTest;
namespace Kvn.Core;

public enum ConnState { Off, Connecting, On, Stopping }

public sealed partial class MainVM : Obs
{
    readonly Action<Action> _post; readonly Timer _timer;
    string _cfgPath; DateTime _since; int _tick;
    readonly List<string> _startupNotes = new(); readonly AppPaths _paths; readonly Library _lib; readonly ConnectionService _conn; readonly ConnectionSupervisor _sup; readonly SubscriptionScheduler _sched; readonly PingService _pinger; readonly ServerRttSampler _rtt; string _rttLogged = ""; readonly SpeedService _speed; readonly ZapretService _zapret; readonly MaskingRuntime _masking; readonly TrafficHistory _historyStore; string _maskingApplied = "";
    /// The build the person runs, as the Dev line names it: `0.9.0.5` is «0.9.0-dev5» (the fourth number is the build); a tree build without it stays «0.9.0-dev». Reports say which build runs by this text.
    /// The version as people read it. A stable package is `X.Y.Z.0` with `channel.txt` = stable and shows «0.9.13» (owner 2026-12-03: the stable 0.9.13 said «v0.9.13-dev»); a Dev package is `X.Y.Z.N` and shows «0.9.0-devN»;
    /// a local build without a channel file keeps the «-dev» mark.
    public static string Version => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version is { } ver ? VersionLabel(ver, Kvn.Services.Updates.UpdateSettings.ReadChannel(AppContext.BaseDirectory)) : "0.9.0-dev";
    public static string VersionLabel(System.Version ver, string channel) =>
        ver.Revision > 0 ? $"{ver.Major}.{ver.Minor}.{ver.Build}-dev{ver.Revision}" : channel == "stable" ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : $"{ver.Major}.{ver.Minor}.{ver.Build}-dev";
    public IDialogs? Dialogs { get; set; }
    public event Action? SeriesChanged;
    /// The installer of an update was started: the app must close so that it can replace the files.
    public event Action? ExitRequested;
    public event Action<string>? Notify;           // tray balloon / toast text
    public event Action<string>? CopyRequested;
    public event Action<string>? Navigate;
    public Cmd GoCmd => new(p => Navigate?.Invoke((string)p!));

    bool _persist; public bool Persist => _persist; public TrafficStats Stats { get; }
    public static string DataDir => AppPaths.Discover().DataDirectory;
    public MainVM(Action<Action> post, bool persist = true)
    {
        ServerItem.FavoriteToggler = s => ToggleFavoriteCmd.Execute(s);
        _post = post; _persist = persist; _paths = AppPaths.Discover();
        Book = new Kvn.Services.Measurements.MeasurementBook(persist ? Path.Combine(_paths.DataDirectory, "measurements.json") : null); Book.Load(); Book.Compact(); _bookTimer = new Timer(_ => Book.Save(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        // A screenshot run (persist=false) must never touch the user's real data.
        // (KVN_SHOT_DATA: a prepared copy of real data to photograph; it is only read.)
        if (!persist) _paths = new AppPaths(_paths.AppDirectory, Environment.GetEnvironmentVariable("KVN_SHOT_DATA") is { Length: > 0 } sd ? sd : Path.Combine(Path.GetTempPath(), "kvn-shot-" + Environment.ProcessId));
        _marks = new Kvn.Services.Servers.LineMarkStore(persist ? Path.Combine(_paths.DataDirectory, "line-marks.json") : null);   // before the list of servers is first shown
        Stats = new TrafficStats(_paths.DataDirectory, persist);
        Tracing.Mark("начало разбора окна и сервисов"); _cfgPath = _paths.SettingsFile; Cfg = LoadSettings(); if (!Cfg.ZapretBypassDefaultOff) { Cfg.ZapretTcpEnabled = false; Cfg.ZapretBypassDefaultOff = true; } FreshSecondsForToast = Cfg.FreshAnswerSeconds; Tracing.Mark("настройки прочитаны");
        if (!persist) Cfg.Tun = false;   // a screenshot run must never raise a TUN
        foreach (var collapsed in Cfg.CollapsedGroups) _collapsed.Add(collapsed); Columns.Load(Cfg.ServerColumns); Columns.Changed += () => _colsSaveTimer.Change(400, Timeout.Infinite);   // the layout is written once the person stops dragging
        if (persist)
        {   // the measuring journal (docs/design/logging-v2.md): operations name themselves and their time; the lines come from any thread, so they go through queues the window drains four times a second
            Tracing.Detailed = Cfg.DetailedLog;
            Tracing.Sink = (level, area, text) => { var at = DateTime.Now; var line = new LogLine { Time = at.ToString("HH:mm:ss"), Level = level, Source = area, Text = text }; Journal.Enqueue(at, line); if (_traceQueue.Count < 2000) _traceQueue.Enqueue(line); NoteLiveLine(at, level, area, text); if (area == "ui" && level == "WARN") NoteStall(text); };
            _logTimer ??= new System.Threading.Timer(_ => PostFlushIfWork(), null, 250, 250);
        }
        if (Cfg.OpenFolder.Length > 0) _trail.AddRange(Cfg.OpenFolder.Split('\n', StringSplitOptions.RemoveEmptyEntries));   // the folder that was open at the last exit
        Cfg.PropertyChanged += (_, e) =>
        {
            SaveSettings(); if (e.PropertyName == nameof(Settings.ListMode)) _trail.Clear(); if (e.PropertyName == nameof(Settings.FreshAnswerSeconds)) FreshSecondsForToast = Cfg.FreshAnswerSeconds;
            if (e.PropertyName is nameof(Settings.GroupBy) or nameof(Settings.GroupSmart) or nameof(Settings.SortBy) or nameof(Settings.ListMode)) { if (e.PropertyName == nameof(Settings.GroupBy)) _trail.Clear(); Rebuild(); RaiseMarks(); } if (e.PropertyName == nameof(Settings.Tun)) Raise(nameof(ModeText), nameof(ModeHint));
            if (e.PropertyName is nameof(Settings.SpeedDial) or nameof(Settings.SpeedUnitIndex)) { Raise(nameof(SpeedLook), nameof(DownTitle), nameof(UpTitle), nameof(AvgDownSub), nameof(AvgUpSub), nameof(DownText), nameof(UpText)); RaiseStats(); }
            if (e.PropertyName == nameof(Settings.AutoSwitch)) _sup?.AutoSwitchToggled(Cfg.AutoSwitch);
            if (e.PropertyName == nameof(Settings.LaunchOnStartup) && _persist) ApplyAutostart();
            if (e.PropertyName is nameof(Settings.ProxyAuthEnabled) or nameof(Settings.SystemProxy) or nameof(Settings.Tun)) Raise(nameof(ProxyAuthHint));
            if (e.PropertyName is nameof(Settings.LanProxy) or nameof(Settings.ShareVpn)) { if (_conn is not null) _conn.ShareLan = Cfg.LanProxy; if (_persist) ApplyLanFirewall(); }
            if (e.PropertyName == nameof(Settings.PhonesPort) && _conn is not null) _conn.RequestedPhonesPort = Cfg.PhonesPort;
            if (e.PropertyName is nameof(Settings.ServerFamilyMode) or nameof(Settings.ServerIpv6First) && _conn is not null) { _conn.ServerIpv6First = Cfg.ServerFamilyMode == "auto"; _conn.StrictFamily = Cfg.ServerFamilyMode is "v4" or "v6" ? Cfg.ServerFamilyMode : ""; }
            if (e.PropertyName is nameof(Settings.AppsFamily) or nameof(Settings.AppsIpv4Only) && _conn is not null) _conn.AppsFamily = Cfg.AppsFamily;
            // The «Системный прокси Windows» switch is only Windows' own proxy setting: while a proxy-mode tunnel is up it applies at once (owner 2026-12-06: «I'm turning off the system proxy, but the mode stays enabled»).
            if (e.PropertyName == nameof(Settings.ProxyEnv) && _conn is not null) { _conn.ProxyEnvEnabled = Cfg.ProxyEnv; _ = _conn.ApplyProxyEnvLiveAsync(Cfg.ProxyEnv); }
            if (e.PropertyName == nameof(Settings.SystemProxy)) { if (_conn is not null) { _conn.SystemProxyEnabled = Cfg.SystemProxy; _ = _conn.ApplySystemProxyLiveAsync(Cfg.SystemProxy); } Raise(nameof(ModeText), nameof(ModeHint), nameof(SystemProxyHint)); }
            if (e.PropertyName is nameof(Settings.ProxySocksPort) or nameof(Settings.ProxyHttpPort) && _conn is not null) { _conn.ProxySocksPort = Cfg.ProxySocksPort; _conn.ProxyHttpPort = Cfg.ProxyHttpPort; Raise(nameof(ProxySocksText), nameof(ProxyHttpText), nameof(ProxyNote)); }
            if (e.PropertyName == nameof(Settings.MaskingDocument)) OnMaskingChanged();
            if (e.PropertyName == nameof(Settings.WarpEntry)) OnWarpChanged();
            if (e.PropertyName is nameof(Settings.ShareUpdatesLan) or nameof(Settings.ShareUpdatesInternet)) ApplySharing();
        };
        if (persist) { try { var sync = _paths.SyncTemplates(); if (sync.Changed || sync.ConfigsPreserved.Count > 0) _startupNotes.Add($"Шаблон маршрутизации: обновлено {sync.ConfigsUpdated.Count}, ваши изменения сохранены {sync.ConfigsPreserved.Count}" + (sync.StaleSections.Count > 0 ? $"; разделы, которые шаблон обновил, а вы правили: {string.Join(", ", sync.StaleSections.SelectMany(x => x.Sections).Distinct())}" : "")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _startupNotes.Add("Шаблон маршрутизации не обновлён: " + e.Message); }
            try { var saved = SavedTemplate.Renew(_paths); if (saved.Converted) _startupNotes.Add($"Шаблон маршрутизации: ваши правила DNS переведены на новый вид, ответы те же. Копия прежнего файла: {saved.Copy}"); if (saved.Leftovers > 0) _startupNotes.Add($"Шаблон маршрутизации: удалены недописанные файлы прошлых запусков: {saved.Leftovers}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _startupNotes.Add("Шаблон маршрутизации оставлен в прежнем виде: " + e.Message); } }
        _conn = new ConnectionService(_paths) { ApplySystemProxy = persist, ShareLan = Cfg.LanProxy, ServerIpv6First = Cfg.ServerFamilyMode == "auto", AppsFamily = Cfg.AppsFamily, StrictFamily = Cfg.ServerFamilyMode is "v4" or "v6" ? Cfg.ServerFamilyMode : "", ProxySocksPort = Cfg.ProxySocksPort, ProxyHttpPort = Cfg.ProxyHttpPort, SystemProxyEnabled = Cfg.SystemProxy, ProxyEnvEnabled = Cfg.ProxyEnv };
        _conn.RowHasIpv6 = server => _lib.RowHasIpv6(server);
        _conn.LocalProxyAllowUdp = () => Cfg.ProxyAuthAllowUdp;
        _conn.LocalProxyAuth = () => Cfg.ProxyAuthEnabled && Cfg.ProxyAuthPassword.Length > 0 ? (Cfg.ProxyAuthUser, Cfg.ProxyAuthPassword) : null;
        WirePhones();
        // The history of traffic: sessions with the traffic of every program, and totals per day.
        _historyStore = new TrafficHistory(Path.Combine(_paths.DataDirectory, "traffic_history.json")); if (persist || Environment.GetEnvironmentVariable("KVN_SHOT_DATA") is { Length: > 0 }) { try { _historyStore.Load(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        if (persist) _conn.History = _historyStore; History = new HistoryVM(_historyStore, _post); Programs = new ProgramsVM(_historyStore, _post);
        _conn.ProcessStats += snaps => { if (WindowVisible) _post(() => History.SetLive(snaps)); Programs.OnLive(snaps); };   // the history page's «Сейчас» rows are rebuilt only for a visible window
        // WARP entry: the account comes with the subscription headers; probes refuse to knock on a server directly while the hop is on.
        _conn.WarpDirectory = Cfg.WarpEntry ? _paths.DataDirectory : null; LatencyProbe.WarpEntryActive = Cfg.WarpEntry;
        // Masking: a connect runs a masked COPY of the server (never the stored one); "Подбор" runs one candidate at a time as an in-memory trial.
        _conn.PoolProvider = () => _lib.State.Servers.Where(x => Kvn.Domain.ProtocolOwner.Of(new Kvn.Domain.NodeInfo(x.Scheme, x.Outbound["protocol"]?.ToString(), x.Outbound["type"]?.ToString(), (x.Outbound["streamSettings"] as System.Text.Json.Nodes.JsonObject)?["security"]?.ToString())) is Kvn.Domain.ProtocolCore.SingBox or Kvn.Domain.ProtocolCore.Xray).ToList();
        _masking = new MaskingRuntime(() => Cfg.MaskingValue()); _conn.Masking = _masking; _maskingApplied = Cfg.MaskingDocument;
        var subscriptionService = new SubscriptionService(Version); subscriptionService.Http.Note += t => _post(() => { Log("INFO", "subs", t); ShowToast("Подписка " + t); });
        _lib = new Library(new StateStore(_paths.StateFile), subscriptionService); _lib.DefaultHwid = () => Kvn.Services.DeviceIds.Hwid(_paths.DataDirectory); _lib.SaveFailed += e => _post(() => Log("WARN", "app", "Список серверов не записан на диск: " + e.Message + " (повторю при следующем изменении)")); Tracing.Mark($"список серверов и подписок прочитан ({_lib.State.Servers.Count} серверов)");
        _lib.Fetched += f => Log("INFO", "subs", $"Подписка «{f.Name}»: ответ за {(int)f.Elapsed.TotalMilliseconds} мс ({RouteWords(f.Route)}), {(f.NotModified ? "не изменилась" : $"серверов {f.Nodes}")}");
        _lib.HeadersReceived += h => { try { WarpDelivery.Apply(h, _paths.DataDirectory); WarpEdges.Apply(h, _paths.DataDirectory); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } };
        // Everything the app does by itself with a connection (restart a dead core, a network change, a dead server) and with subscriptions (refresh by schedule, through the VPN when the direct way is closed).
        _sup = new ConnectionSupervisor(_conn, _lib, () => new SupervisorSettings(Cfg.AutoReconnect, Cfg.ReconnectOnNetworkChange, Cfg.AutoSwitch, Cfg.CooldownSeconds, Cfg.FastLeave, Cfg.FreshAnswerSeconds, Cfg.FreshWindowSeconds, Cfg.MaxLinesPerClick, Cfg.DeadLinkSeconds, Cfg.StartFallback, Cfg.NaiveStartSeconds, Cfg.AmneziaStartSeconds, Cfg.ReturnToPick, Cfg.ReplaceHandPicked, Cfg.HoldTraffic));
        _sup.Log += l => _post(() => Log("INFO", "auto", l));
        _sup.Switched += (to, why) => _post(() =>
        {
            _endReason = "switched"; ApplyActive();   // the reason is told to the person, not only written to the journal (owner decisions 2026-11-29: leaving a line is never silent)
            ShowToast(SwitchToastText(why, ServerNaming.WithoutFlag(to.Name)));
        });
        _sup.GaveUp += why => _post(() => { _endReason = "lost"; Log("ERROR", "auto", why); ShowToast(why); });
        // Waiting for the network after a failed connect (owner 2026-12-19): the window shows it as a connect in progress («Жду сеть…»), so a click on the sphere cancels it the way it cancels a connect.
        _sup.WaitingChanged += waiting => _post(() => { _waitingNet = waiting; _waitingServer = waiting && _sup.WaitingForServer; State = UiState(_conn.State); Raise(nameof(StateKey), nameof(StateText), nameof(StateHint), nameof(ButtonText), nameof(TrayTitle), nameof(DiagnosisText)); if (waiting) ShowToast(WaitingToast, key: LineToast); });
        lock (_lib.State) Kvn.Cores.CheckSites.Use(_lib.State.Subscriptions.FirstOrDefault(s => s.Service && s.CheckSites.Length > 0)?.CheckSites);
        _sched = new SubscriptionScheduler(_lib, () => TunnelProxyPort, () => new SubscriptionSchedule(Cfg.SubscriptionsAutoUpdate, Cfg.SubscriptionsCheckOnStartup, Cfg.SubscriptionsCheckMinutes, Cfg.AutoReconnect)) { Connected = () => _conn.State == LinkState.On };
        _sched.Finished += (name, outcome, error) => _post(() =>
        {
            if (error is not null) { Log("WARN", "subs", $"Подписка «{name}»: {error}"); return; }
            if (outcome!.NotModified) { Log("INFO", "subs", $"Подписка «{name}»: не изменилась"); return; }
            Log("INFO", "subs", $"Подписка «{name}» обновлена: {outcome.Message}, добавлено {outcome.Added}, убрано {outcome.Removed}"); SyncFromLibrary(); TellLostRow(outcome);
        });
        _sched.ReconnectNeeded += () => ReconnectWhenQuiet();
        // Zapret: winws2 and the rule for the selected server, brought up BEFORE the cores and stopped with the session.
        _zapret = new ZapretService(_paths.ZapretDirectory, _conn.Dns, () => Cfg.ZapretTargets(), () => Cfg.ZapretPreset, p => Cfg.ZapretPreset = p, node => _masking.DesyncOf(node) is not null, Path.Combine(_paths.DataDirectory, "zapret-bypass-hurts.json"));
        _conn.AttachZapret(_zapret);
        _conn.Notice += text => _post(() => { Log("WARN", "zapret", text); ShowToast(text); });
        _conn.WarpHopGaveUp += () => _post(() => _ = ReconnectToSelected());   // the tunnel of the hop carries nothing: restart without it
        _conn.WarpAccountRegistered += () => ReconnectWhenQuiet();   // registered through the VPN: restart so that the connection enters through the hop
        _conn.ZapretConflict += () => _post(() => Cfg.ZapretAutostart = false);
        Zapret = new ZapretVM(_zapret, Cfg, () => Dialogs, t => ShowToast(t), Log, _post);
        Zapret.ReconnectNeeded += () => _post(() => _ = ApplyByRestartAsync(""));
        Updates = new UpdateVM(_paths.AppDirectory, _paths.DataDirectory, v => _sharing is null || !Cfg.ShareUpdatesLan ? Array.Empty<Kvn.Services.Sharing.Neighbour>() : Kvn.Services.Sharing.ShareDiscover.FindNeighbours(Kvn.Services.Updates.UpdateSettings.Product, v, 2.0, Kvn.Services.Sharing.ShareProtocol.DiscoveryPortNext), t => ShowToast(t), t => _post(() => Log("INFO", "update", t)), _post, () => ExitRequested?.Invoke());   // the update check speaks from the thread pool: the journal belongs to the window thread
        // Connection reports to the service (docs of the Python app: CLIENT_REPORTS); `ReportsPolicy` says whether this build sends (owner 2026-11-28: Dev builds do).
        bool reportsOn = ReportsPolicy.Enabled(persist); var coreVersions = new Lazy<IReadOnlyList<(string, string)>>(() => ReportBridge.CoreVersions(_paths.CoreDirectory));
        // reports v4 (key_fp, ip_family, prev_report_id, core_err, notice, notice_stage, tunnel_c, tunnel_dns) in schema 4: vpnbot's ingest admits them since 6f6fa000fbce (2026-12-03 23:31Z); the library default stays off for the parity tests
        if (reportsOn) { ReportChecks.V4Live = true; ReportChecks.SharedDevicesLive = true; ReportChecks.ZeroDownLive = true; ReportChecks.PhaseLive = true; ReportChecks.AttemptLive = true; ReportChecks.EntryStepsLive = true; ReportChecks.VideoNodesLive = true; ReportChecks.LineMarksLive = true; ReportChecks.ForeignConnectedLive = true; ReportChecks.UdpHourLive = true; ReportChecks.LinePausesLive = true /* intake live 31.12 19:16 MSK (c_m0ioo1n8ee) */; ReportChecks.SubscriptionNamesLive = true; }   // schema 6 (phase) live since 23.12 19:20 MSK (intake 5bbe12e4eeaa), schema 5 live since 17.12 18:20 MSK (intake 0cb263779953), zero_down since 18.12 00:46 (656c0d43), complaints since 25.12 14:48 (b5e8bc2f6af6); only a real run that reports: a test or screenshot run builds this view-model too and must not switch the shared flag for the parity tests
        _reporter = new ClientReporter(Path.Combine(_paths.DataDirectory, "client-reports"), Kvn.Services.Updates.UpdateSettings.InstalledVersion(), () => _conn.State == LinkState.On && _conn.HttpPort > 0 ? _conn.HttpPort : null, () => !(_conn.State == LinkState.On && _conn.Mode == TunnelMode.Tun),
            t => _post(() => Log("INFO", "report", t)), null, null, reportsOn ? new BlockProbe(() => IngestHosts.Seed.Where(h => !h.EndsWith(".zapret.moe", StringComparison.Ordinal)).ToList()) : null, null, reportsOn ? new NoDataProbe(tunnelDns: () => Kvn.Cores.ConnectionSession.TunnelDnsResultAsync(_conn.ClashApiPort, TimeSpan.FromSeconds(8)), tunnelDnsReady: () => _conn.ClashApiPort > 0) : null, null,
            () => new AttemptDetails(null, null, null, null, null, new ReportSettings(_conn.Mode == TunnelMode.Tun ? "tun" : "proxy", null, Cfg.MaskingValue().Enabled ? "on" : "off", ServerBypass: _zapret?.ReportState), reportsOn ? coreVersions.Value : null), host => _conn.Dns.CachedAddresses(host).FirstOrDefault(), reportsOn, coreLinesSince: since => _conn.CoreLinesSince(since));
        _reporter.SharedDevicesNow = () => Share.On && Cfg.SharedPhones.Count > 0 ? _conn.PhonesSeen.Count(DateTimeOffset.UtcNow, Cfg.SharedPhones.Count) : null;   // phones that used this PC (owner 2026-12-17); null = not sharing
        // an attempt the supervisor started after leaving a failed line keeps that failure on screen (its verdict still arrives); a person's own connect clears it
        InitBreaks(); _sup.Switched += (_, _) => Interlocked.Exchange(ref _autoSwitchPending, 1);
        _conn.AttemptStarted += n => _reporter.BeginAttempt(n, keepPrevious: Interlocked.Exchange(ref _autoSwitchPending, 0) == 1);
        _conn.SubscriptionHosts = () => _lib.State.Subscriptions.Select(s => Kvn.Import.UrlSplit.Parse(s.Url).Hostname ?? "").Where(h => h.Length > 0).ToList();
        _reporter.FailureChanged += f => _post(() => SetFailure(Shown(f)));
        // the red mark of a line that does not connect from this PC (owner 2026-12-22): only our own attempts and checks put it, the first success takes it away
        _marks.Changed += forgot => _post(() => ApplyMarks(forgot));
        _networkTimer = new Timer(_ => _ = _reporter.OnNetwork()); if (persist) Kvn.Cores.OwnTraffic.TunNow = () => _conn.TunInterface;   // the program's own requests past our TUN: with a dead line they had no way out
        StartLines(); _marks.Follow(_conn, _sup); _reporter.InternetProven += () => _marks.InternetWorks(); _marks.Start();
        _sup.NetworkLostChanged += (lost, works) => _post(() => TellNetwork(lost, works));
        // the server of the running session went silent: the service learns it by itself (owner 2026-12-22), the window stops saying «Подключено»
        _sup.SilenceChanged += s =>
        {
            if (s is not null) try { _ = ReportBridge.ReportSilence(_reporter, s, _conn.AttemptNumber, _lib.State.Subscriptions.ToList()); } catch (Exception) { }
            if (s is not { Leaving: true }) _post(() => TellSilence(s is null ? null : ServerNaming.WithoutFlag(s.Server.Name)));
        };
        // a subscription that does not open is seen by us first (owner 2026-12-29); a PC without any network says nothing about a name
        _lib.FetchTroubled += t => { try { if (NetworkFingerprint.Current(_conn.TunInterface).Length > 0 && AppErrors.SubscriptionErrorOf(t) is { } e) _reporter.OnAppError(e); } catch (Exception) { } };
        _conn.Attempt += WaitForeignProof;
        _conn.Attempt += a => { try { _ = ReportBridge.Report(_reporter, a, _lib.State.Subscriptions.ToList()); } catch (Exception) { } if (!a.Succeeded && !a.Cancelled) NoteAttemptFailed(); };
        // an exception of a thread, a timer or an `async void` outside the window: told, written down, and the program with its VPN goes on
        if (persist) BackgroundGuard.Tell(x => { AppErrors.NoteCrash(x, survived: true); _post(() => Log("ERROR", "app", $"ошибка в фоновой работе, программа работает дальше: {AppErrors.Innermost(x).GetType().Name}: {string.Join(" ← ", AppErrors.FramesOf(AppErrors.Innermost(x)).Take(3))}")); });
        if (persist) { AppErrors.SetSink(e => { if (!e.Survived) _reporter.OnAppError(e); NoteErrorException(e); }); AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) { AppErrors.NoteCrash(x); if (e.IsTerminating) SendCrashSummary(x); } }; TaskScheduler.UnobservedTaskException += (_, e) => { AppErrors.NoteCrash(e.Exception, survived: true); e.SetObserved(); try { var inner = AppErrors.Innermost(e.Exception); var frames = string.Join(" ← ", AppErrors.FramesOf(inner).Take(3)); var what = "забытая задача завершилась ошибкой: " + inner.GetType().Name + (frames.Length > 0 ? " в " + frames : " (без стека: сбой асинхронной операции сокета) ") + (inner.Message.Length > 0 ? ": " + (inner.Message.Length > 140 ? inner.Message[..140] : inner.Message) : ""); _post(() => Log("WARN", "app", what)); } catch (Exception) { } }; _ = _reporter.PrefetchToken(); _ = Task.Run(async () => { TellNativeCrashes(); await _reporter.Flush(); }); }
        // Sharing of the update files with other copies of the program (the page «Кто подключается»); a test run or a photo run never opens a port.
        _sharing = persist ? SharingSetup.Create(_paths, () => Cfg.ShareUpdatesLan, () => Cfg.ShareUpdatesInternet, t => _post(() => Log("INFO", "share", t))) : null;   // the service speaks from the thread pool: the log is bound to the UI, so it goes through the UI queue
        // After an update by files: the new version adopts its signed list for the sharing, and after 20 s of life it confirms itself to the launcher (a build that never gets here is rolled back at the next starts).
        if (persist) { var files = Updates.Files; var version = Kvn.Services.Updates.UpdateSettings.InstalledVersion(); files.AfterStart(version, SharingSetup.ListPath(_paths)); if (files.TakeSwapWait() is { Length: > 0 } wait) Log("WARN", "update", "замена файлов при обновлении ждала " + wait); Kvn.Services.Updates.UpdateReports.OnStart(_paths.DataDirectory, version, v => files.IsBad(v)); StartReleaseWatcher(version); PruneLegacyStores(); _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(20)); files.Confirm(version); }); }
        Updates.ProxyPort = () => _conn.State == LinkState.On ? _conn.HttpPort : 0; Updates.AutoEnabled = () => Cfg.AutoUpdate; Updates.Mode = () => Cfg.UpdateMode; if (persist) { Updates.StartAuto(); StartSilentUpdates(); }
        Sharing = new SharingVM(() => _sharing?.Status() ?? ShareStatus.None, () => _sharing?.Activity.Clear());
        if (persist) ApplySharing();
        Masking = new MaskingVM(Cfg, () => Dialogs, t => ShowToast(t), RunTuneAsync);
        // The routing pages edit the user's own sing-box JSON; a running connection restarts to take a change.
        var routingConfig = new RoutingConfig(_paths); Routing = new RoutingVM(routingConfig, _paths, () => Dialogs, t => ShowToast(t), Log, _post);
        Programs.RouteProgram = (exe, title, vpn) => Routing.AddProgramRuleAsync(exe, title, vpn);
        Programs.CopyHost = host => { CopyRequested?.Invoke(host); ShowToast("Скопировано: " + host); };
        Programs.RevealFile = path => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowToast("Не удалось открыть папку: " + e.Message); } };
        Routing.ReconnectNeeded += () => _post(() => _ = ApplyByRestartAsync("Маршрутизация изменена"));
        Structure = new StructureVM(routingConfig, () => Dialogs, t => ShowToast(t), LoadSchema);
        Tour = new TourVM(() => Cfg.TourDone = true); StartTourCmd = new Cmd(() => Tour.Start());
        // Services (YouTube, AI, Telegram) on a server of their own next to the main one; ticking writes the blocks into the same JSON the routing pages edit.
        _conn.SlotCandidates = SlotCandidates; _conn.SlotPins = () => Cfg.ServiceSlotPins; _conn.SlotCountries = () => Cfg.ServiceSlotCountries;
        _slots = new SlotController(_conn, routingConfig, SlotCandidates, t => _post(() => Log("INFO", "slots", t)));
        Services = new ServicesVM(_slots, _conn, () => Dialogs, () => All, () => Cfg.ServiceSlotPins, pins => Cfg.ServiceSlotPins = pins, t => ShowToast(t), Log, _post, () => ApplyByRestartAsync("")); Services.GetLaunchPaths = () => Cfg.ServiceLaunchPaths; Services.SetLaunchPaths = p => Cfg.ServiceLaunchPaths = p; Services.GetCountries = () => Cfg.ServiceSlotCountries; Services.SetCountries = c => Cfg.ServiceSlotCountries = c; Services.LoadOwnApps(() => Cfg.OwnApps, a => Cfg.OwnApps = a);
        _conn.SlotTakesDeadClusters = clusters => _slots.TakeDeadClusters(clusters, Cfg.AutoSwitch && Cfg.AutoReconnect, t => _post(() => ShowToast(t)));
        // Latency of a server = a real connection through the core that carries it (see LatencyProbe); one at a time, a random pause between servers of a pass.
        var probe = _probe = new LatencyProbe(new CoreBundle(_paths.CoreDirectory), Path.Combine(_paths.DataDirectory, "speedtest"), _conn.Dns) { Ipv6First = new CachedIpv6Gate(() => _conn.ServerIpv6First, () => UplinkIpv6.Has()).Value, StrictFamily = () => _conn.StrictFamily switch { "v4" => 4, "v6" => 6, _ => null } }; var gate = new ProbeGate();
        TunnelProbes = () => Cfg.ProbeViaTunnel && _conn.State == LinkState.On; TunnelRelay = () => Cfg.ProbeViaTunnel && _conn.State == LinkState.On && _conn.SocksPort > 0;
        _pinger = new PingService(probe, () => _conn.State == LinkState.On && _conn.Current is { } c ? (c.Id, _conn.HttpPort) : null, gate, viaTunnelPort: () => Cfg.ProbeViaTunnel && _conn.State == LinkState.On ? _conn.HttpPort : 0, viaSocksPort: () => Cfg.ProbeViaTunnel && _conn.State == LinkState.On ? _conn.SocksPort : 0);
        _speed = new SpeedService(probe, gate);
        // The way back to the person's own server: one real request through the pick's own core, from the person's own network (outside the tunnel), in the shared probe turn and journal.
        _conn.TakesPackets = s => { lock (_lib.State) return LineNote.TakesPackets(s, _lib.State.Subscriptions); };
        _sup.OnlyByHand = s => { lock (_lib.State) return LineNote.OnlyByHand(s, _lib.State.Subscriptions); };
        _sup.RestartOf = s => { lock (_lib.State) return LineNote.RestartOf(s, _lib.State.Subscriptions); };
        _sup.DropsConnections = s => { lock (_lib.State) return LineNote.Of(s, _lib.State.Subscriptions) is { Drops: true }; };
        _sup.LineWeight = s => { lock (_lib.State) return LineWeights.Of(s, _lib.State.Subscriptions); };
        _conn.OfService = s => { lock (_lib.State) return ReportBridge.ServerRefFor(s, _lib.State.Subscriptions) is not null; };
        _sup.ExitOf = s => { lock (_lib.State) return ReportBridge.ServerRefFor(s, _lib.State.Subscriptions)?.ServerId; };
        _sup.ReturnProbe = ConnectionSupervisor.DirectReturnProbe(probe, gate, () => Cfg.ServerFamilyMode != "v4", () => _conn.TunInterface);
        // «До сервера»: the kernel's own round trip of the tunnel's live TCP connection, read without sending anything (see ServerRttSampler).
        _rtt = new ServerRttSampler(() => _conn.State == LinkState.On && _conn.Current is { } c ? new ServerRttSampler.Target(c.Id, c.Server, c.Port) : null,
            async (host, ct) => (await _conn.Dns.ResolveAsync(host, TimeSpan.FromSeconds(3), ct, allowSystem: false)).Addresses.Select(a => System.Net.IPAddress.TryParse(a, out var ip) ? ip : null).OfType<System.Net.IPAddress>().ToList(),
            o => _post(() => OnToServer(o)), note => _post(() => Log("INFO", "rtt", note)));
        _speed.Measured += o => _post(() => OnSpeedMeasured(o));
        _speed.Skipped += (id, why) => _post(() => _speedSkipped.Add(why));
        _speed.Percent += (id, p) => _post(() => { if (All.FirstOrDefault(x => x.StoredId == id) is { } row) row.SpeedPercent = p >= 100 ? -1 : p; });
        _speed.Progress += (done, total, finished) => _post(() => OnSpeedProgress(done, total, finished));
        _pinger.Measured += o => _post(() => OnPingMeasured(o));
        _pinger.Progress += (done, total, finished) => _post(() => { _pingDone = done; _pingTotal = total; _pinging = !finished; Raise(nameof(PingAllText)); if (finished) { if (!_announceEach) ShowSilentTogetherHint(); _announceEach = false; foreach (var r in All) if (r.PingBusy) r.PingBusy = false; } TellPings(finished); });   // a cancelled pass leaves no «…» behind
        // The smart check: a server that is slow under real demand (or whose YouTube cluster is dead) is left for a better one, after a control measurement.
        _smart = new SmartSwitchService(_conn, _sup, probe, gate, SmartNodes, () => _conn.Current?.Id, id => _lib.State.Servers.FirstOrDefault(x => x.Id == id), () => (Cfg.AutoSwitch && Cfg.SmartSwitch, Cfg.AutoReconnect), () => _speeding, () => _pinging, _post);
        _smart.Message += (level, text) => _post(() => Log(level, "auto", text)); _smart.Warning += text => _post(() => ShowToast(text));
        _conn.ConnectionsRead += (root, seconds, dead) => { _smart.OnConnections(root, seconds, dead); LiveFlowsRead(root, seconds); ZeroDownRead(root, seconds); VideoNodesRead(root, seconds); UdpHourRead(root, seconds); LinePausesRead(seconds); ForeignProofRead(root); };
        _conn.CurrentChanged += _ => _zeroDown.ResetLine();   // a new line: what the old one could not reach says nothing about it
        All = new(); Subs = new(); Cores = new(LoadCores());
        _conn.StateChanged += s => _post(() => OnLinkState(s));
        _conn.StateChanged += s => { if (s == LinkState.Off) { TellVideoNodes(_videoNodes.Take(_videoNodesAt)); TellUdpHour(_udpHour.Take(_udpAt)); TellLinePauses(_linePauses.Take(_pausesAt)); _pausesAsked = double.NegativeInfinity; _udpAsked = _udpProbed = double.NegativeInfinity; _udpSampled = -1; } };   // the seconds of the next connection count from its own beginning
        _conn.FamilyAdviceReady += (_, kind) => _post(() => SetFamilyAdvice(kind));
        _conn.CurrentChanged += _ => _post(ApplyActive);
        _conn.FamilyChanged += _ => _post(() => Raise(nameof(StateHint), nameof(FamilyText)));
        _conn.Progress += (share, text) => _post(() => { var t = All.FirstOrDefault(x => x.IsTarget) ?? CurrentServer; if (t is not null) { t.ConnectProgress = share; t.ConnectStage = text; } ConnectStageText = text; });
        _conn.Log += e => _post(() => OnSessionLog(e));
        _conn.Traffic += t => _post(() => OnTraffic(t));
        _conn.Dropped += why => _post(() => { _endReason = "lost"; Log("ERROR", "core", why); ShowToast("Соединение оборвалось: " + why); });
        LoadProblems();
        if (persist) { _conn.RecoverFromCrash(); _conn.Trace = s => Journal.Enqueue(DateTime.Now, new LogLine { Level = "INFO", Source = "app", Text = s }); }
        WireDevices();   // after OnLinkState is subscribed: a phone hears the state the window already shows
        ConnectCmd = Cmd.Async(ToggleConnect, e => ShowToast("Ошибка: " + e.Message));
        ConnectSelectedCmd = Cmd.Async(async () => { if (Selected is { } picked) await ConnectToAsync(picked); });
        ConnectToAsyncImpl = async row =>
        {
            _smart?.NoteManualSelection();
            var target = _lib.State.Servers.FirstOrDefault(x => x.Id == row.StoredId); if (target is null) return;
            // Any other server picked while a tunnel is up OR still being built: the running attempt is dropped at once and the new server is connected to right away, instead of waiting for the old attempt to give up
            // (the supervisor cancels the connect in progress, cleans up its cores and starts the new one). The same server again: nothing to do.
            if (State != ConnState.Off) { if (_conn.Current?.Id != target.Id) await SwitchToAsync(target, row); return; }
            CurrentServer = row; await Connect(row);
        };
        PingSelectedCmd = Cmd.Async(async () => { if (Selected is { } picked) await PingOneAsync(picked); });
        PingAllCmd = Cmd.Async(async () =>
        {
            if (_pinger.Busy) { _pinger.Cancel(); ShowToast("Проверка остановлена"); return; }
            if (_multi.Count > 1) { PingManyCmd.Execute(null); return; }   // several servers selected: the button checks THOSE
            var targets = _lib.State.Servers.ToList(); if (targets.Count == 0) return;
            if (!await Dialogs!.Confirm("Проверить все серверы?", $"Серверов: {targets.Count}. Проверка идёт по 8 серверов сразу, в случайном порядке и с небольшими паузами между стартами, чтобы оператор связи не увидел список серверов разом. Её можно остановить.", "Проверить")) return;
            var due = targets.Where(t => MayMeasure(t.Id, Kvn.Services.Measurements.MeasureKind.Ping)).ToList();
            if (due.Count < targets.Count) ShowToast($"Серверов, измеренных меньше часа назад: {targets.Count - due.Count}. Их числа оставлены как есть: сервер проверяется не чаще раза в час");
            if (due.Count == 0) return; RequestPings(due, announceEach: false);
        });
        SpeedAllCmd = Cmd.Async(() => SpeedAsync(_multi.Count > 1 ? _multi.Select(r => r.Server!).ToList() : null), e => ShowToast("Ошибка: " + e.Message));
        SpeedSelectedCmd = Cmd.Async(() => SpeedAsync(Selected is null ? null : new[] { Selected }), e => ShowToast("Ошибка: " + e.Message));
        FavoriteCmd = new Cmd(() => { if (Selected != null) { Selected.Favorite = !Selected.Favorite; _lib.SetFavorite(Selected.StoredId, Selected.Favorite); Rebuild(); } });
        DeleteCmd = new Cmd(() =>
        {
            if (Selected == null) return; var s = Selected;
            if (!s.Manual) { ShowToast("Серверы подписки приходят с сервера подписки: удалите подписку целиком"); return; }
            if (State != ConnState.Off && s == CurrentServer) { ShowToast("Сначала отключитесь от этого сервера"); return; }
            _lib.RemoveServer(s.StoredId); All.Remove(s); Selected = null; SelectedRow = null; Rebuild(); ShowToast($"Сервер «{s.Name}» удалён");
        });
        EditCmd = new Cmd(() => ShowToast("Параметры сервера задаёт его ссылка: удалите сервер и добавьте новую ссылку"));
        AddServerCmd = ImportCmd = Cmd.Async(async () => await AddServersFlow(new AddServerVM(), "Добавить сервер"));
        CopyLinkCmd = new Cmd(() => { if (Selected != null) { CopyRequested?.Invoke(Selected.Link); ShowToast("Ссылка скопирована"); } });
        ExpandAllCmd = new Cmd(() => { _collapsed.Clear(); SaveCollapsed(); Rebuild(); }); CollapseAllCmd = new Cmd(() => { void Walk(GroupNode<ServerItem> n) { foreach (var c in n.Children) { _collapsed.Add(c.Path); Walk(c); } } if (_lastRoot is not null) Walk(_lastRoot); SaveCollapsed(); Rebuild(); });
        // subscriptions
        AddSubCmd = Cmd.Async(async () => await AddSubscriptionFlow(new SubVM(), "Добавить подписку"));
        RemoveSubCmd = Cmd.Async(async () =>
        {
            if (SelectedSub == null) return; var s = SelectedSub;
            if (State != ConnState.Off && CurrentServer is { } cur && _lib.State.Servers.Any(x => x.Id == cur.StoredId && x.SubscriptionId == s.Id)) { ShowToast("Сначала отключитесь"); return; }
            if (!await Dialogs!.Confirm($"Удалить подписку «{s.Name}»?", "Её серверы исчезнут из списка. Подписку можно добавить снова по её адресу.", "Удалить")) return;
            _lib.RemoveSubscription(s.Id); SyncFromLibrary(); ShowToast("Подписка удалена");
        });
        UpdateAllCmd = Cmd.Async(UpdateAllSubs); UpdateSubCmd = Cmd.Async(async () => { if (SelectedSub == null) return; SubBusy = true; try { await UpdateSub(SelectedSub); SyncFromLibrary(); } finally { SubBusy = false; } });
        // logs
        ClearLogCmd = new Cmd(() => { _logs.Clear(); RefreshLogs(); });
        SaveLogCmd = new Cmd(() =>
        {
            try { Directory.CreateDirectory(_paths.LogDirectory); var f = Path.Combine(_paths.LogDirectory, $"journal-{DateTime.Now:yyyyMMdd-HHmmss}.txt"); File.WriteAllLines(f, _logs.Select(l => $"{l.Time} {l.Level,-5} {l.Source,-6} {l.Text}")); RevealInFolder(f); CopyRequested?.Invoke(f); ShowToast("Журнал сохранён, путь скопирован: " + f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Не удалось сохранить журнал: " + e.Message); }
        });
        SaveDiagnosticsCmd = new Cmd(() =>
        {
            try { var f = ExportDiagnostics(); CopyRequested?.Invoke(f); RevealInFolder(f); ShowToast("Диагностика сохранена и показана в папке; путь скопирован: " + f); Log("INFO", "app", "Диагностика сохранена: " + f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { ShowToast("Не удалось сохранить диагностику: " + e.Message); }
        });
        ResetCmd = Cmd.Async(async () => { if (await Dialogs!.Confirm("Сбросить настройки?", "Все параметры вернутся к значениям по умолчанию. Серверы и подписки останутся.", "Сбросить")) { var d = new Settings(); foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite)) p.SetValue(Cfg, p.GetValue(d)); ShowToast("Настройки сброшены"); } });
        using (Tracing.Begin("запуск", "список серверов в таблицу")) SyncFromLibrary(); RefreshLogs(); RefreshTop(); Tracing.Mark("таблица серверов построена");
        Log("INFO", "app", $"Zapret KVN {Version} запущен"); foreach (var note in _startupNotes) Log("INFO", "routing", note); Log("INFO", "app", $"Серверов: {All.Count}, подписок: {Subs.Count}; ядра: {(File.Exists(Path.Combine(_paths.CoreDirectory, "sing-box.exe")) ? "найдены" : "НЕ НАЙДЕНЫ в " + _paths.CoreDirectory)}");
        _timer = new Timer(_ => { if (_state == ConnState.On && WindowVisible) _post(Tick); }, null, 1000, 1000);   // the uptime counter is only drawn for a visible window; it catches up when the window is shown
        if (persist)
        {
            using (Tracing.Begin("запуск", "планировщик подписок")) _sched.Start(); using (Tracing.Begin("запуск", "автозапуск (проверка записи)")) ApplyAutostart(repairOnly: true); if (Share.On) using (Tracing.Begin("запуск", "правило брандмауэра для LAN")) ApplyLanFirewall(changed: false);
            _ = Task.Run(() => _zapret.Manager.KillOrphans());   // winws2 left over by a crashed run of this installation
            if (Cfg.ZapretAutostart && _zapret.Available && Cfg.ZapretPreset.Length > 0) _ = Task.Run(async () => { try { await _zapret.StartSitesAsync(Cfg.ZapretPreset); } catch (ZapretException e) { _post(() => Log("ERROR", "zapret", e.Message)); } });
        }   // the path of the cores may have changed (a moved folder): the rule is by program
        Tracing.Mark("модель окна готова");
    }

    /// The JSON Schema of the pinned sing-box core, shipped next to the app (`schema/singbox-schema.json`): the structured routing pages follow it exactly. Null when it is missing.
    static Kvn.Routing.SingboxSchema? LoadSchema()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "schema", "singbox-schema.json");
        try { return File.Exists(path) ? Kvn.Routing.SingboxSchema.Load(path) : null; } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    SmartSwitchService _smart = null!;
    /// The servers as the smart check sees them: what the last pings and speed tests said, who is under maintenance and who the ordinary speed test cannot measure.
    IReadOnlyList<SmartNode> SmartNodes()
    {
        var rows = All.Where(x => x.StoredId.Length > 0).GroupBy(x => x.StoredId).ToDictionary(g => g.Key, g => g.First()); int order = 0; var marked = _marks.Marked(_lib.State.Servers);
        return _lib.State.Servers.Select(s =>
        {
            rows.TryGetValue(s.Id, out var row); int ping = row?.Ping ?? 0; var plan = PlanNode.From(s.ToImported(), s.Id);
            bool maintenance = new[] { s.Name, s.Group }.Any(v => (v ?? "").Trim().ToLowerInvariant() is "maintenance" or "техработы" or "обслуживание");
            return new SmartNode(s.Id, s.Name, s.Server, row is { Speed: > 0 } ? row.Speed : null, ping is > 0 and < 9999 ? ping : null, marked.ContainsKey(s.Id) ? false : ping <= 0 ? null : ping < 9999, order++, maintenance, LatencyProbe.UnmeasurableReason(plan).Length == 0, LineWeights.Of(s, _lib.State.Subscriptions), LineNote.OnlyByHand(s, _lib.State.Subscriptions));
        }).ToList();
    }

    /// Every server with what the last checks said about it (the choice of a server for a service reads it).
    IReadOnlyList<SlotCandidate> SlotCandidates()
    {
        var rows = All.Where(x => x.StoredId.Length > 0).GroupBy(x => x.StoredId).ToDictionary(g => g.Key, g => g.First()); var marked = _marks.Marked(_lib.State.Servers);
        return _lib.State.Servers.Select(s =>
        {
            rows.TryGetValue(s.Id, out var row); int ping = row?.Ping ?? 0;
            return new SlotCandidate(s, marked.ContainsKey(s.Id) ? false : ping <= 0 ? null : ping < 9999, row is { Speed: > 0 } ? row.Speed : null, ping is > 0 and < 9999 ? ping : null, row?.Country ?? "", LineWeights.Of(s, _lib.State.Subscriptions) == 0 || LineNote.OnlyByHand(s, _lib.State.Subscriptions));
        }).ToList();
    }

    readonly Kvn.Services.Reports.ZeroDownTracker _zeroDown = new();

    /// Destination networks the current line cannot reach while it reaches others (owner 2026-12-17): from the reading of the connections the app already takes; a line of our service only.
    void ZeroDownRead(System.Text.Json.JsonElement root, double seconds)
    {
        if (!Kvn.Services.Reports.ReportChecks.ZeroDownLive || _conn.Current is not { } server) return;
        var facts = _zeroDown.Observe(root, seconds); if (facts.Count == 0) return;
        if (ReportBridge.ServerRefFor(server, _lib.State.Subscriptions.ToList()) is not { } line) return;
        _reporter.OnZeroDown(line, ReportBridge.KeyFingerprintOf(server), facts, _zeroDown.AliveDestinations(facts[0].Net), 60);
    }

    readonly Kvn.Services.Reports.VideoNodeTracker _videoNodes = new(); double _videoNodesAt;

    /// What the YouTube cache nodes answered on the server that carried them (a service slot has its own): from the same reading of the connections.
    void VideoNodesRead(System.Text.Json.JsonElement root, double seconds)
    {
        if (!Kvn.Services.Reports.ReportChecks.VideoNodesLive) return;
        _videoNodesAt = seconds; TellVideoNodes(_videoNodes.Observe(root, VideoServerOf, seconds));
    }

    readonly Kvn.Services.Reports.UdpHourTracker _udpHour = new(); double _udpAt, _udpAsked = double.NegativeInfinity, _udpProbed = double.NegativeInfinity, _udpSampled = -1, _udpBeside; Dictionary<string, long> _udpDown = new(); int _udpBusy, _udpActive;

    /// The numbers of UDP over NaiveProxy: the core is asked every half a minute, the round trip every three minutes and only while a program has a socket open. A download beside it is seen in the reading of the connections the app takes anyway.
    void UdpHourRead(System.Text.Json.JsonElement root, double seconds)
    {
        if (!Kvn.Services.Reports.ReportChecks.UdpHourLive || _conn.Current is not { } server) return; _udpAt = seconds;
        var down = new Dictionary<string, long>(); long came = 0;
        if (root.TryGetProperty("connections", out var all) && all.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var c in all.EnumerateArray())
                if (c.TryGetProperty("metadata", out var m) && m.TryGetProperty("network", out var n) && n.ToString() == "tcp" && c.TryGetProperty("chains", out var chains) && ProcessTrafficCollector.IsProxiedChain(chains) && c.TryGetProperty("download", out var d) && d.TryGetInt64(out var bytes)) { var id = c.GetProperty("id").ToString(); down[id] = bytes; came += Math.Max(0, bytes - _udpDown.GetValueOrDefault(id)); }
        var elapsed = _udpSampled < 0 ? 0 : seconds - _udpSampled; _udpSampled = seconds; _udpDown = down; if (elapsed is > 0 and < 60 && came / elapsed >= Kvn.Services.Reports.UdpHourTracker.DownloadBytesPerSecond) _udpBeside += elapsed;
        if (seconds - _udpAsked < Kvn.Services.Reports.UdpHourTracker.ReadEverySec || Interlocked.Exchange(ref _udpBusy, 1) != 0) return;
        _udpAsked = seconds; bool probe = _udpActive > 0 && seconds - _udpProbed >= Kvn.Services.Reports.UdpHourTracker.ProbeEverySec; if (probe) _udpProbed = seconds; var beside = _udpBeside; _udpBeside = 0;
        _ = Task.Run(async () =>
        {
            try { if (await _conn.PacketReportAsync(probe, CancellationToken.None) is { } said && Kvn.Services.Reports.UdpNumbers.Parse(said.Text) is { } numbers) { _udpActive = numbers.Active; TellUdpHour(_udpHour.Observe(server.Id, numbers with { Reconnects = numbers.Reconnects + said.Reconnects }, beside, seconds)); } }
            catch (Exception) { }   // never let a report break a connection
            finally { Volatile.Write(ref _udpBusy, 0); }
        });
    }

    void TellUdpHour(IReadOnlyList<Kvn.Services.Reports.UdpHourWindow> windows)
    {
        foreach (var window in windows)
        {
            StoredServer? server; List<StoredSubscription> subscriptions; lock (_lib.State) { server = _lib.State.Servers.FirstOrDefault(s => s.Id == window.ServerId); subscriptions = _lib.State.Subscriptions.ToList(); }
            if (server is not null && ReportBridge.ServerRefFor(server, subscriptions) is { } line) _reporter.OnUdpHour(line, ReportBridge.KeyFingerprintOf(server), window);
        }
    }

    /// A restart the program wants for a reason of its own: a live connection is never cut for it (owner 2026-12-31), it comes after a quiet minute or with the next connection.
    void ReconnectWhenQuiet() => _ = Task.Run(async () => { try { if (await _sup.WhenQuietAsync()) _post(() => _ = ReconnectToSelected()); } catch (OperationCanceledException) { } });

    readonly Kvn.Services.Reports.LinePausesTracker _linePauses = new(); double _pausesAt, _pausesAsked = double.NegativeInfinity; string _pausesOf = "", _pausesNetwork = ""; int _pausesBusy;

    /// The short breaks of the line: the core counts them, its sums are taken once a minute beside the reading of the connections. What was counted before a change of the server belongs to the server before it; a silence during a change of the network to nobody.
    void LinePausesRead(double seconds)
    {
        if (_conn.Current is not { } server) return; _pausesAt = seconds; bool moved = _pausesOf.Length > 0 && _pausesOf != server.Id; if (!moved && seconds - _pausesAsked < Kvn.Services.Reports.LinePausesTracker.ReadEverySec || Interlocked.Exchange(ref _pausesBusy, 1) != 0) return;
        var of = moved ? _pausesOf : server.Id; _pausesOf = server.Id; _pausesAsked = seconds;
        _ = Task.Run(async () =>
        {
            try
            {
                var network = NetworkFingerprint.Current(_conn.TunInterface); bool changed = _pausesNetwork.Length > 0 && network.Length > 0 && network != _pausesNetwork; if (network.Length > 0) _pausesNetwork = network;
                StoredServer? line; lock (_lib.State) line = _lib.State.Servers.FirstOrDefault(s => s.Id == of); if (line is null) return; var said = await _conn.LinePausesAsync(line, changed, CancellationToken.None);
                if (said is { Count: > 0 } p) { var words = $"[pauses] паузы линии «{line.Name}»: 2–5 с {p.Step[0]}, 5–10 с {p.Step[1]}, 10–23 с {p.Step[2]}, дольше {p.Step[3]}; самая длинная {p.LongestMs / 1000} с, мимо VPN тоже молчало {p.BesideDead}, не ожило {p.Broken}"; _post(() => Log("info", "server", words)); }
                NoteBreaks(line, said); TellLinePauses(_linePauses.Observe(of, said, seconds));
            }
            catch (Exception) { }   // never let a report break a connection
            finally { Volatile.Write(ref _pausesBusy, 0); }
        });
    }

    void TellLinePauses(IReadOnlyList<Kvn.Services.Reports.LinePausesWindow> windows)
    {
        if (!Kvn.Services.Reports.ReportChecks.LinePausesLive) return;
        foreach (var window in windows)
        {
            StoredServer? server; List<StoredSubscription> subscriptions; lock (_lib.State) { server = _lib.State.Servers.FirstOrDefault(s => s.Id == window.ServerId); subscriptions = _lib.State.Subscriptions.ToList(); }
            if (server is not null && ReportBridge.ServerRefFor(server, subscriptions) is { } line) _reporter.OnLinePauses(line, ReportBridge.KeyFingerprintOf(server), Kvn.Services.Reports.LinePausesRecord.TransportOf(ReportBridge.ProbeTargetFor(server)?.Transport), window);
        }
    }

    string? VideoServerOf(IReadOnlyList<string> chain)
    {
        var slots = _conn.Slots; var slot = slots?.ActiveSlots.FirstOrDefault(id => chain.Contains(Kvn.Slots.SlotConfig.SelectorTag(id)));
        return (slot is null ? null : slots!.ServerOf(slot)) ?? _conn.Current?.Id;
    }

    readonly Kvn.Services.Reports.ServerProof _foreignProof = new();

    /// A server of the person's own connected: what is left is the proof that it carries data. One of our service has its own report of every attempt.
    void WaitForeignProof(ConnectAttempt a)
    {
        if (!Kvn.Services.Reports.ReportChecks.ForeignConnectedLive) return;
        try
        {
            if (a.Succeeded && ReportBridge.ServerRefFor(a.Server, _lib.State.Subscriptions.ToList()) is null && ReportBridge.ProbeTargetFor(a.Server) is { } target) _foreignProof.Wait(target.Protocol, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            else _foreignProof.Stop();
        }
        catch (Exception) { _foreignProof.Stop(); }   // never let a report break a connection
    }

    void ForeignProofRead(System.Text.Json.JsonElement root)
    {
        if (_conn.Current is not { } server) return;
        if (_foreignProof.Observe(root, chain => VideoServerOf(chain) == server.Id) is { } protocol) _reporter.OnForeignConnected(protocol);
    }

    void TellVideoNodes(IReadOnlyList<Kvn.Services.Reports.VideoNodesWindow> windows)
    {
        foreach (var window in windows)
        {
            StoredServer? server; List<StoredSubscription> subscriptions; lock (_lib.State) { server = _lib.State.Servers.FirstOrDefault(s => s.Id == window.ServerId); subscriptions = _lib.State.Subscriptions.ToList(); }
            if (server is not null && ReportBridge.ServerRefFor(server, subscriptions) is { } line) _reporter.OnVideoNodes(line, ReportBridge.KeyFingerprintOf(server), window);
        }
    }

    /// The rule that lets devices of the home network reach the local proxy (see LanFirewall). Off the UI thread: netsh is slow.
    void ApplyLanFirewall(bool changed = true)
    {
        bool on = Cfg.LanProxy || (Cfg.ShareVpn ?? false); var dir = _paths.CoreDirectory; var programs = new[] { Path.Combine(dir, "sing-box.exe"), Path.Combine(dir, "xray.exe") };
        _ = Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); var error = LanFirewall.Apply(on, programs, udp: on); int removed = LanFirewall.LastBlocksRemoved; var how = (LanFirewall.LastUntouched ? "; правила Windows уже были верны, ничего не менялось" : "; правила Windows обновлены") + $" ({clock.ElapsedMilliseconds} мс)";   // UDP for the phones that use this PC (their calls and games), local subnet only
            _post(() => { Log(error.Length == 0 ? "INFO" : "ERROR", "lan", error.Length == 0 ? (on ? "Прокси для локальной сети открыт" + (removed > 0 ? $"; сняты запреты Windows для ядер: {removed} (их ставит отменённый вопрос «разрешить доступ»)" : "") + how : "Прокси для локальной сети закрыт") : "Правило брандмауэра не применено: " + error); if (error.Length > 0) ShowToast("Не удалось изменить правило брандмауэра: " + error); else if (changed && _conn.State == LinkState.On) ShowToast("Применится при следующем подключении"); });
        });
    }

    /// What the password on the local ports does right now (the card under «Порты локального прокси»).
    public string ProxyAuthHint => !Cfg.ProxyAuthEnabled ? "Выключено: порты открыты без пароля"
        : !Cfg.Tun && Cfg.SystemProxy ? "Пока включён системный прокси Windows, пароль не действует: система не умеет его передавать. Выключите системный прокси, и пароль начнёт действовать"
        : "Включено: порты прокси требуют логин и пароль (при следующем подключении). Пароль закрывает порты от других устройств и программ, которые его не знают; программа на этом же компьютере всё же может найти служебный порт приложения без пароля";
    /// Two ports in the dynamic range that are free right now, for a person who does not want the well-known 1390/1391 (they apply at the next connection).
    public Cmd RandomProxyPortsCmd => new(() =>
    {
        int Free() { using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); return ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }
        int socks = Free(), http = Free(); while (http == socks) http = Free();
        Cfg.ProxySocksPort = socks; Cfg.ProxyHttpPort = http; ShowToast($"Порты: SOCKS5 {socks}, HTTP {http} (с ближайшего подключения)");
    });
    public Cmd NewProxyPasswordCmd => new(() => { Cfg.ProxyAuthPassword = Settings.NewProxyPassword(); ShowToast("Новый пароль сделан, он начнёт действовать при следующем подключении"); });
    public Cmd CopyProxyAuthCmd => new(() => { CopyRequested?.Invoke($"{Cfg.ProxyAuthUser}:{Cfg.ProxyAuthPassword}"); ShowToast("Логин и пароль скопированы"); });
    /// The scheduled task that starts the app with Windows follows the setting; a moved portable folder is repaired at every start. Off the UI thread: schtasks is slow.
    /// A package starts through its LAUNCHER (`Autostart.DefaultTarget`): until 2026-12-10 the task named `app\ZapretKVN.exe` itself, so a staged update was never applied at sign-in
    /// (the owner's PC stayed on 0.9.30 through a reboot with 0.9.33 staged); the start-up repair re-points such a task.
    void ApplyAutostart(bool repairOnly = false)
    {
        // the installer's «Запускать вместе с Windows» (update\autostart.txt) wins once: the setting follows what the person chose there
        if (repairOnly && _persist && Updates.Files.TakeAutostartRequest() is { } asked && asked != Cfg.LaunchOnStartup) { Cfg.LaunchOnStartup = asked; SaveSettings(); return; }   // the property change applies it
        var exe = Environment.ProcessPath; if (exe is null) return; var target = Autostart.DefaultTarget(Path.GetDirectoryName(exe)!); bool on = Cfg.LaunchOnStartup;
        _ = Task.Run(() =>
        {
            if (repairOnly) { Autostart.Repair(on, target, m => _post(() => Log("WARN", "app", m))); RegisterLinks(Path.GetDirectoryName(exe)!); return; }
            try { Autostart.Apply(on, target); _post(() => Log("INFO", "app", on ? "Автозапуск с Windows включён" : "Автозапуск с Windows выключен")); }
            catch (AutostartException e) { _post(() => { Log("ERROR", "app", "Автозапуск: " + e.Message); ShowToast("Не удалось изменить автозапуск: " + e.Message); }); }
        });
    }

    /// The server the connection runs on changed (or vanished) in a refreshed subscription: restart the connection on the server that is selected now.
    void OnWarpChanged()
    {
        _conn.WarpDirectory = Cfg.WarpEntry ? _paths.DataDirectory : null; LatencyProbe.WarpEntryActive = Cfg.WarpEntry;
        if (_conn.State == LinkState.On) _post(() => _ = ApplyByRestartAsync("Вход через WARP изменён"));
    }
    public StructureVM Structure { get; private set; } = null!;
    public SharingVM Sharing { get; private set; } = null!; SharingService? _sharing; ClientReporter _reporter = null!;
    /// The switches changed (or the program started): bring both sharings in line. The trip to the network and the Windows commands run in the background so that the window does not wait.
    /// The old (Python) app's per-release download folders in `data/runtime/app_update`: the newest 10 stay, the rest go (owner 2026-12-17, 91 folders and 6+ GB). Off the window thread.
    void PruneLegacyStores()
    {
        var data = _paths.DataDirectory;
        _ = Task.Run(() =>
        {
            var r = Kvn.Services.Updates.LegacyStorePrune.Run(data);
            if (r.Removed > 0 || r.Failed > 0) _post(() => Log("INFO", "update", $"старые папки обновлений прежнего приложения: удалено {r.Removed} ({r.FreedBytes / (1024 * 1024)} МБ), оставлено {r.Kept}" + (r.Failed > 0 ? $", не удалось {r.Failed} (повтор при следующем запуске)" : "")));
        });
    }

    void ApplySharing() { var service = _sharing; if (service is null) return; _ = Task.Run(async () => { try { await service.RefreshAsync(); } catch (Exception e) { _post(() => Log("WARN", "share", $"раздача обновлений не переключилась: {e.GetType().Name} {e.Message} {(e.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim()}")); } }); }
    public TourVM Tour { get; private set; } = null!; public Cmd StartTourCmd { get; private set; } = null!;
    public ServicesVM Services { get; private set; } = null!; SlotController _slots = null!;
    public MaskingVM Masking { get; private set; } = null!; public UpdateVM Updates { get; private set; } = null!; public HistoryVM History { get; private set; } = null!; public ProgramsVM Programs { get; private set; } = null!;
    /// Picture runs only (tools/win10_apps_shots.ps1): the running session is recorded into the history like in the real app, so the history periods of «Программы» show real data.
    public void AttachHistoryForShot() => _conn.History = _historyStore;
    public string HistoryCountsForShot() { var ss = _historyStore.Sessions(1); return $"sessions {ss.Count}, programs {ss.Sum(x => x.Processes.Count)}, totals {_historyStore.ProgramTotals(1).Count}"; }
    public MaskingTuneVM? Tune { get; private set; }

    /// Masking edits the runtime copy of the server, so a change rebuilds a running session. While it is switched off the settings do not matter and nothing restarts (an on/off flip does).
    void OnMaskingChanged()
    {
        if (_masking is null) return;
        var before = Codec.DecodeText(_maskingApplied); var now = Cfg.MaskingValue(); _maskingApplied = Cfg.MaskingDocument;
        if (!(before.Enabled || now.Enabled) || _masking.TrialRunning) return;
        if (_conn.State == LinkState.On) _post(() => _ = ApplyByRestartAsync("Маскировка изменена"));
    }

    sealed class TuneHost(MainVM vm) : ITuneHost
    {
        public StoredServer? Connected => vm._conn.State == LinkState.On ? vm._conn.Current : null;
        public int? HttpPort => vm._conn.Mode == TunnelMode.Proxy && vm._conn.HttpPort > 0 ? vm._conn.HttpPort : null;
        public bool UserStopped => !vm._sup.Desired;
        public async Task<bool> ReconnectAsync(CancellationToken ct)
        {
            var server = vm._conn.Current ?? vm._lib.Selected; if (server is null) return false; var id = server.Id;
            try { await vm._sup.ReconnectAsync(server, vm.Cfg.Tun ? TunnelMode.Tun : TunnelMode.Proxy, ct); return vm._conn.State == LinkState.On && vm._conn.Current?.Id == id; }
            catch (Exception e) when (e is SessionException or CoreMissingException or IOException or InvalidOperationException or ArgumentException or JsonException or ZapretException) { vm.Log("WARN", "masking", "Подбор: не удалось подключиться: " + e.Message); return false; }
        }
        public void Keep(string nodeId, Kvn.Masking.MaskingOverride value) { var s = vm.Cfg.MaskingValue(); var map = new Dictionary<string, Kvn.Masking.MaskingOverride>(s.Overrides); if (value.Kind == Kvn.Masking.OverrideKind.Inherit) map.Remove(nodeId); else map[nodeId] = value; vm.Cfg.SetMasking(s with { OverridesMap = map }); }
    }

    /// The choices of the server menu «Маскировка» for one server: «как в общих», «выключить» and the presets that fit its protocol; the current one first as a caption.
    public (string Current, IReadOnlyList<(string Id, string Title)> Choices) MaskingMenuFor(ServerItem? row)
    {
        var stored = row is null ? null : _lib.State.Servers.FirstOrDefault(x => x.Id == row.StoredId); if (stored is null) return ("", Array.Empty<(string, string)>());
        var protocol = (stored.Outbound["protocol"] ?? stored.Outbound["type"])?.ToString() ?? stored.Scheme;
        return (Kvn.Masking.Choices.OverrideLabel(Cfg.MaskingValue().OverrideFor(stored.Id)), Kvn.Masking.Choices.ServerChoices(protocol));
    }
    public void SetServerMasking(ServerItem row, string choice)
    {
        var settings = Cfg.MaskingValue(); Cfg.SetMasking(Kvn.Masking.Choices.WithOverride(settings, new[] { row.StoredId }, choice));
        ShowToast(settings.Enabled ? $"Маскировка для «{row.Name}» изменена" : $"Выбор для «{row.Name}» сохранён, он начнёт действовать, когда включена маскировка");
    }

    MaskingTuneRunner? _tuneRunner;
    /// «Подобрать»: the VPN reconnects with each candidate and loads 256 KB twice through the tunnel; the window shows the table of variants.
    async Task RunTuneAsync()
    {
        var dlg = Dialogs; if (dlg is null) return;
        if (_tuneRunner is { Running: true }) { ShowToast("Подбор уже идёт"); return; }
        var runner = _tuneRunner = new MaskingTuneRunner(_masking, new TuneHost(this)); var vm = Tune = new MaskingTuneVM(runner, _post); Raise(nameof(Tune));
        runner.StateChanged += s => _post(() => { if (s is TuneRunning r) Log("INFO", "masking", $"Подбор: вариант {r.Candidate} из {r.Candidates} — «{r.Title}»"); });
        _ = runner.RunAsync();
        await dlg.Edit("Подбор маскировки", vm, "Закрыть");
        if (runner.Running) { runner.Cancel(); ShowToast("Подбор остановлен, возвращаю прежние настройки"); } else runner.Dismiss();
    }

    /// The chosen server left the subscription and nothing like it is there: the app took another one, and that must not happen in silence.
    void TellLostRow(UpdateOutcome outcome) { if (outcome.LostRow.Length > 0) ShowToast($"Сервера «{outcome.LostRow}» больше нет в подписке. Выбран «{_lib.Selected?.Name ?? "другой"}», проверьте, подходит ли он"); }

    async Task ReconnectToSelected()
    {
        ApplyWaits = false; if (_conn.State != LinkState.On) return;
        var stored = _lib.Selected; Log("INFO", "subs", "Выбранный сервер изменился в подписке: перезапускаю соединение");
        if (stored is null) { await _sup.DisconnectAsync(); return; }
        CurrentServer = All.FirstOrDefault(x => x.StoredId == stored.Id) ?? CurrentServer;
        var mode = Cfg.Tun ? TunnelMode.Tun : TunnelMode.Proxy;
        // A refresh that moved the selection to ANOTHER server is a new line, not a restart of the same one: it goes the way a click does (the short start waits, the next line when it does not come up). On the owner's PC a dead Hysteria2 line selected this way held the connection for 12 s (2026-12-01).
        bool otherLine = _conn.Current is { } now && now.Id != stored.Id;
        try { if (otherLine) await _sup.SwitchAsync(stored, mode, manual: false); else await _sup.ReconnectAsync(stored, mode); }
        catch (Exception e) when (e is SessionException or CoreMissingException or IOException or InvalidOperationException or ArgumentException) { Log("ERROR", "core", e.Message); ShowToast(_sup.WaitingForNetwork ? WaitingToast : "Не удалось переподключиться: " + e.Message, key: LineToast); }
    }

    /// Stops the tunnel and the cores and puts the system proxy back. Called when the app exits.
    // ---------- the long question to the statistics and update server (the program is counted on the site, dev and stable apart) ----------
    CancellationTokenSource? _watchCts; Kvn.Services.Updates.ReleaseWatcher? _watch;
    /// Set by the window: whether it is on the screen (false: hidden in the tray). Read from the watcher's thread.
    public volatile bool WindowShown = true;
    void StartReleaseWatcher(string version)
    {
        var dir = _paths.DataDirectory; _watchCts = new CancellationTokenSource(); string agent = "ZapretKVN-next/" + version;
        async Task<JsonObject> Ask(string url, TimeSpan timeout, CancellationToken ct)
        {
            var text = await Kvn.Services.Updates.ReleaseRoutes.RunAsync(timeout, agent, TunnelProxyPort, http => http.GetStringAsync(url, ct), m => _post(() => Log("INFO", "update", m)));
            return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("the server answered something the program cannot read");
        }
        _watch = new Kvn.Services.Updates.ReleaseWatcher(Kvn.Services.Updates.UpdateSettings.Channel, version, Ask, () => true, () => Kvn.Services.Updates.ScreenState.FullscreenActive(),
            () => new Kvn.Services.Updates.WatchActivity(Kvn.Services.Updates.ScreenState.FullscreenActive() ? "fullscreen" : WindowShown ? "window" : "tray", _conn.State == LinkState.On, Kvn.Services.Updates.ScreenState.CurrentCode()),
            () => Kvn.Services.Updates.UpdateReports.Pending(dir), _ => Kvn.Services.Updates.UpdateReports.Delivered(dir),
            v => _post(() => Updates.OnReleaseSignal(v)), v => { }, m => Log("INFO", "update", m));
        _ = Task.Run(() => Kvn.Services.Updates.ReleaseWatcher.Supervise(c => _watch.RunAsync(c), m => _post(() => Log("INFO", "update", m)), TimeSpan.FromSeconds(30), _watchCts.Token));
    }

    /// RENDER MODE ONLY (`KVN_SHOT_README=1`, pictures for the public README): replaces what is DISPLAYED for every server (name, address, SNI) with placeholders, so a published picture never shows the servers of a real subscription
    /// (owner 2026-12-02: "the addresses need to be removed"). Display strings only: the stored servers and so every connection stay real. Never called by the app itself.
    public void AnonymiseForRender()
    {
        ServerMapper.RenderMask = it =>
        {
            it.Name = $"Server {it.Id} \u00b7 {it.Proto}"; it.Sni = ""; it.LinkText = "";
            it.Address = System.Net.IPAddress.TryParse(it.Address, out _) ? $"192.0.2.{it.Id}" : $"node-{it.Id}.example.com";
        };
        SyncFromLibrary(); Rebuild();
    }
    /// Render mode only: no toast of the run (they carry the stored server's real name) in a picture.
    public void ClearToastsForRender() => Toasts.Items.Clear();
    // ---------- «Найти рабочий» (owner decisions 2026-11-30: direct from this PC, quiet, one check per address, at most three at once, stop after three good, never connects by itself) ----------
    LatencyProbe? _probe; CancellationTokenSource? _findCts; TaskCompletionSource? _findSpeedDone;
    sealed class Direct<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
    public Cmd FindWorkingCmd => Cmd.Async(FindWorkingAsync);
    async Task FindWorkingAsync()
    {
        if (_findCts is not null) { _findCts.Cancel(); return; }
        if (_pinger.Busy || _speed.Busy) { ShowToast("Идёт другая проверка серверов: дождитесь конца или остановите её"); return; }
        var servers = _lib.State.Servers.Where(s => !LineNote.OnlyByHand(s, _lib.State.Subscriptions)).ToList(); if (servers.Count == 0 || _probe is null) { ShowToast("Серверов нет: добавьте подписку или сервер"); return; }
        var cts = _findCts = new CancellationTokenSource(); var ct = cts.Token; var vm = new FindWorkingVM { StopCmd = new Cmd(() => cts.Cancel()) };
        _ = Task.Run(async () =>
        {
            try
            {
                var options = new Kvn.Services.Measurements.DiscoveryOptions();
                var items = new List<(FoundItem Item, string Id)>();
                void Show(Kvn.Services.Measurements.DiscoveryResult f) => _post(() =>
                {
                    if (items.Any(x => x.Id == f.Server.Id)) return;
                    var row = All.FirstOrDefault(x => x.StoredId == f.Server.Id); if (row is null) return; ApplyStability(row); var captured = row;
                    var item = new FoundItem { Name = row.Name, Country = row.Country, Proto = row.Proto, PingText = f.PingMs + " мс", Reused = f.Reused, StabilityText = row.StabilityText, StabilityKind = row.StabilityKind, SpeedText = row.Speed > 0 ? $"{row.Speed:0.0} МБ/с" : "…", ConnectCmd = Cmd.Async(() => { vm.RequestClose?.Invoke(); if (Rows.FirstOrDefault(r => r.Server == captured) is { } shown) SelectedRow = shown; return ConnectToAsync(captured); }, e => ShowToast("Ошибка: " + e.Message)) };
                    vm.Items.Add(item); items.Add((item, f.Server.Id)); OnPingFromSearch(row, f.PingMs); vm.Changed();
                });
                var found = await Kvn.Services.Measurements.Discovery.FindAsync(servers, (s, c) => _probe.ProbeNodeAsync(PlanNode.From(s.ToImported(), s.Id), Cfg.ServerFamilyMode != "v4", c), Book, options,
                    new Direct<Kvn.Services.Measurements.DiscoveryProgress>(p => _post(() => vm.Status = $"Проверено {p.Done} из {p.Total}, рабочих найдено: {p.Good}" + (p.Reused > 0 ? $" (измеренных меньше часа назад: {p.Reused})" : ""))), ct, onFound: Show);
                _post(() =>
                {
                    // the full list, best first (the rows came in as they were found)
                    var order = found.Select((f, i) => (f.Server.Id, i)).ToDictionary(x => x.Id, x => x.i);
                    var sorted = items.OrderBy(x => order.GetValueOrDefault(x.Id, int.MaxValue)).ToList(); items.Clear(); items.AddRange(sorted); vm.Items.Clear(); foreach (var (it, _) in sorted) vm.Items.Add(it);
                    vm.Changed(); vm.Status = found.Count == 0 ? "Рабочих серверов не нашлось" : $"Нашлось рабочих: {found.Count}. Измеряю скорость…";
                    if (found.Count == 0) vm.Note = "Ни один из проверенных серверов не ответил. Проверьте интернет, включите Zapret (вкладка «Zapret») или попробуйте позже: хороший ответ сервера действует час, неудачный десять минут, потом он проверяется заново.";
                });
                if (found.Count > 0)
                {
                    var due = found.Where(f => Book.Due(f.Server.Id, Kvn.Services.Measurements.MeasureKind.Speed)).Take(3).ToList();
                    if (due.Count > 0 && !ct.IsCancellationRequested)
                    {
                        _findSpeedDone = new TaskCompletionSource(); var started = false;
                        _post(() => started = _speed.Start(due.Select(f => (f.Server.Id, PlanNode.From(f.Server.ToImported(), f.Server.Id), All.FirstOrDefault(x => x.StoredId == f.Server.Id)?.Country ?? ""))));
                        await Task.Delay(300); if (started || _speed.Busy) await Task.WhenAny(_findSpeedDone.Task, Task.Delay(TimeSpan.FromSeconds(120), ct));
                    }
                    _post(() => { foreach (var (item, id) in items) { var row = All.FirstOrDefault(x => x.StoredId == id); item.SpeedText = row is { Speed: > 0 } ? $"{row.Speed:0.0} МБ/с" : row is { Speed: < 0 } ? "нет ответа" : "—"; } vm.Status = $"Готово: рабочих серверов {found.Count}. Выберите строку, чтобы подключиться"; });
                }
            }
            catch (OperationCanceledException) { _post(() => { vm.Note = "Поиск остановлен. То, что нашлось до остановки, уже записано и не проверяется заново в течение часа"; vm.Status = vm.Items.Count > 0 ? $"Остановлено: рабочих найдено {vm.Items.Count}" : "Поиск остановлен"; }); }
            catch (Exception e) { _post(() => { vm.Note = "Поиск не удался: " + e.Message; vm.Status = "Ошибка поиска"; Log("ERROR", "find", e.ToString()); }); }
            finally { _post(() => { vm.Busy = false; _findCts = null; _findSpeedDone = null; }); }
        });
        await Dialogs!.Edit("Найти рабочий", vm, "");
        if (_findCts == cts) cts.Cancel();   // the page was closed while the search still ran
    }
    /// Screenshot runs only: the search page drawn with three rows of the list (their stored pings), as it looks when the search has finished.
    public async Task PreviewFindWorking()
    {
        var vm = new FindWorkingVM { Busy = false, Status = "Готово: рабочих серверов 3. Выберите строку, чтобы подключиться", Note = "Проверено 9 из 19, рабочих найдено: 3 (измеренных меньше часа назад: 1)", StopCmd = new Cmd(() => { }) };
        foreach (var row in All.OrderBy(r => r.Ping > 0 && r.Ping < 9999 ? 0 : 1).ThenBy(r => r.Ping).Take(3))
            vm.Items.Add(new FoundItem { Name = row.Name, Country = row.Country, Proto = row.Proto, PingText = row.Ping > 0 && row.Ping < 9999 ? row.Ping + " мс" : "—", Reused = false, StabilityText = row.StabilityText, StabilityKind = row.StabilityKind, SpeedText = row.Speed > 0 ? $"{row.Speed:0.0} МБ/с" : "—", ConnectCmd = new Cmd(() => { }) });
        vm.Changed(); await Dialogs!.Edit("Найти рабочий", vm, "");
    }
    /// A ping the search just took shows in the table like any other.
    void OnPingFromSearch(ServerItem row, int ms) { row.PingViaTunnel = false; row.PingLeg = 0; row.Ping = ms; _lib.SetMeasured(row.StoredId, ms, null); }

    // ---------- everything measured about every server (ping, speed, the round trip to the server, the length of every connection) ----------
    /// Kept in `measurements.json` and shown on the server's page; `Due` enforces «a server is measured at most once an hour».
    public Kvn.Services.Measurements.MeasurementBook Book { get; } Timer? _bookTimer; string? _sessionId; DateTime _sessionStart; string _endReason = "user"; readonly Dictionary<string, DateTime> _rttNoted = new();
    void StartSession() { _sessionId = CurrentServer?.StoredId; _sessionStart = DateTime.UtcNow; _endReason = "user"; }
    void EndSession(string? reason = null)
    {
        if (_sessionId is not { } id) return; var seconds = (DateTime.UtcNow - _sessionStart).TotalSeconds; _sessionId = null;
        if (seconds >= 5) Book.Add(id, Kvn.Services.Measurements.MeasureKind.Session, Math.Round(seconds), true, "", reason ?? _endReason);
        if (All.FirstOrDefault(x => x.StoredId == id) is { } row) ApplyStability(row); _endReason = "user";
    }
    public void ApplyStability(ServerItem row)
    {
        var st = Book.Stability(row.StoredId); row.StabilityKind = st.Kind;
        row.StabilityText = st.Sessions == 0 ? "" : (st.Short > 0 ? "⚠ " : "") + (st.MedianMinutes >= 120 ? $"{st.MedianMinutes / 60:0.#} ч" : $"{st.MedianMinutes:0} мин");   // a warning mark when connections died within minutes; the page of the server says how many
    }
    /// Screenshot runs only: a week of SAMPLE measurements and connections for one server, to see the history page with charts (the shot data folder has no history of its own).
    public void PreviewHistory(ServerItem? s)
    {
        if (s is null) return; var id = s.StoredId; long now = Book.NowUnix; var rnd = new Random(11);
        for (int i = 0; i < 44; i++) { long t = now - (long)((43 - i) * 3.4 * 3600); bool ok = i % 11 != 7; Book.Add(id, new Kvn.Services.Measurements.Sample(t, Kvn.Services.Measurements.MeasureKind.Ping, ok ? 118 + rnd.Next(0, 55) + (i % 9 == 0 ? 60 : 0) : 0, ok, i % 5 == 0 ? "self" : "direct", ok ? "" : "нет ответа за 15 с")); }
        for (int i = 0; i < 7; i++) Book.Add(id, new Kvn.Services.Measurements.Sample(now - (6 - i) * 21 * 3600, Kvn.Services.Measurements.MeasureKind.Speed, i == 4 ? 0 : 2.5 + rnd.NextDouble() * 7, i != 4, "direct", i == 4 ? "тестовый файл не скачался" : ""));
        int[] minutes = { 190, 42, 8, 9, 120, 75, 11, 160 }; string[] why = { "user", "switched", "lost", "lost", "user", "user", "lost", "exit" };
        for (int i = 0; i < minutes.Length; i++) Book.Add(id, new Kvn.Services.Measurements.Sample(now - (7 - i) * 17 * 3600, Kvn.Services.Measurements.MeasureKind.Session, minutes[i] * 60, true, "", why[i]));
        Book.Add(id, new Kvn.Services.Measurements.Sample(now - 3 * 3600, Kvn.Services.Measurements.MeasureKind.ToServer, 121, true, "self")); ApplyStability(s);
    }
    /// Whether this server may be measured now by a batch action (an hour has passed since the last time); the page of one server can always re-check it.
    bool MayMeasure(string id, string kind) => Book.Due(id, kind);

    /// Windows ends the session (shutdown, restart, sign-out): the process is ended without the exit path, so the system proxy goes back now, synchronously, and the settings are written.
    public void OnWindowsSessionEnd() { CloseGuard(StartGuard.Ended); try { _conn.ReleaseProxyForSessionEnd(); } catch (Exception) { } try { FlushSettings(); } catch (Exception) { } }

    public void Shutdown()
    {
        CloseGuard(StartGuard.Ended);
        EndSession("exit"); try { _bookTimer?.Dispose(); Book.Save(); } catch (Exception) { }
        try { _errorTimer?.Dispose(); TakeErrors(); } catch (Exception) { }   // the open window of error signatures goes to disk; the next start sends it
        try { _watchCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { if (_colsSaveTimerField is not null) Cfg.ServerColumns = Columns.Save(); } catch (Exception) { }   // a layout still waiting for its save goes to disk now
        FlushSettings(); try { _lib.Flush(); } catch (AggregateException) { }   // the list of servers is written off the window's thread: what is still on its way goes to disk now
        var clock = System.Diagnostics.Stopwatch.StartNew(); Log("INFO", "app", "Выход: останавливаю приложение");
        CloseDevices(); _logTimer?.Dispose(); _timer.Dispose(); _sched.Dispose(); _linesTimer?.Dispose(); _sup.Dispose(); _pinger.Dispose(); _rtt.Dispose(); _speed.Dispose(); _marks.Dispose(); Stats.Save(true);
        _conn.RestoreSystemProxy();   // first, synchronously: whatever happens next, the user's internet is back
        Log("INFO", "app", $"Выход: системный прокси возвращён ({clock.ElapsedMilliseconds} мс)");
        // two independent chains run side by side, each timed in the journal: the tunnel and winws2 one after another (they share the Zapret release), the update sharing apart (its router search is abandoned at once,
        // but a stuck step must never again hold the closing for its whole wait: the exit of 2026-12-01 waited 6 s for the sharing that was still looking for a router)
        long tunnelMs = -1, sharingMs = -1;
        var tunnel = Task.Run(async () => { try { if (Share.OnExit()) FlushSettings(); } catch (Exception) { } try { await _conn.DisconnectAsync(); } catch (Exception) { } try { await _zapret.DisposeAsync(); } catch (Exception) { } tunnelMs = clock.ElapsedMilliseconds; });
        var sharing = Task.Run(async () => { try { if (_sharing is not null) await _sharing.StopAsync(); } catch (Exception) { } sharingMs = clock.ElapsedMilliseconds; });
        try { Task.WaitAll(new[] { tunnel, sharing }, TimeSpan.FromSeconds(8)); } catch (AggregateException) { }
        Log("INFO", "app", $"Выход: подключение и Zapret — {(tunnelMs >= 0 ? tunnelMs + " мс" : "не успели за 8 с")}; раздача обновлений — {(sharingMs >= 0 ? sharingMs + " мс" : "не успела за 8 с")}");
        Log("INFO", "app", $"Выход: ядра остановлены ({clock.ElapsedMilliseconds} мс)");
        if (_persist) { Problems.Save(); TakeErrors(); }
        if (_persist) Journal.FlushAndWait(TimeSpan.FromSeconds(3));   // the last lines (the whole exit) must be on disk before the process ends: the one place that waits
    }

    /// The cores of the app with the versions the real core manifest of the bundle pins (`sources[].version`), and whether each file is there.
    static IEnumerable<CoreInfo> LoadCores()
    {
        var dir = AppPaths.Discover().CoreDirectory; var versions = new Dictionary<string, string>();
        try
        {
            var mf = Path.Combine(dir, "core-manifest.windows-x64.json");
            if (File.Exists(mf)) foreach (var src in JsonDocument.Parse(File.ReadAllText(mf)).RootElement.GetProperty("sources").EnumerateArray())
                if (src.TryGetProperty("id", out var id) && src.TryGetProperty("version", out var ver)) versions[id.GetString() ?? ""] = (ver.GetString() ?? "").Replace("app/", "");
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        string V(string id) => versions.TryGetValue(id, out var v) && v.Length > 0 ? v : "—";
        foreach (var (name, file, role, ver, glyph) in new[]
        {
            ("sing-box", "sing-box.exe", "Склеивает всё: TUN, маршруты, DNS и защищённые сокеты", V("sing-box-extended"), "\uE774"),
            ("Xray", "xray.exe", "VLESS, VMess, Trojan на любых транспортах", V("xray-core"), "\uE839"),
            ("Hysteria", "hysteria.exe", "Hysteria2 по QUIC", V("hysteria"), "\uE945"),
            ("Amnezia", "zapret-amnezia.exe", "WireGuard и AmneziaWG", V("amnezia"), "\uE72E"),
            ("Naive", "naive.exe", "NaiveProxy: трафик, похожий на обычный Chrome", V("naive"), "\uE8D4"),
        })
        {
            bool there = File.Exists(Path.Combine(dir, file));
            yield return new CoreInfo { Name = name, Version = ver, Role = role, Glyph = glyph, Ok = there, Status = there ? "Установлено" : "Не найдено" };
        }
    }

    // ---------- settings ----------
    public Settings Cfg { get; }
    public ZapretVM Zapret { get; }
    public RoutingVM Routing { get; }
    Settings LoadSettings() { try { if (_persist && File.Exists(_cfgPath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(_cfgPath)) ?? new(); } catch { } return new(); }
    /// Measurement runs only (tools/win10_biglist.ps1): writes the settings to this file as the real app does, so the cost of a change that is saved is part of the measurement.
    public void EnablePersistenceForMeasurement(string path) { _persist = true; _cfgPath = path; }
    // The settings file is written once per burst of changes (a drag of a column used to write the whole file on the window thread at every pointer move).
    Timer? _settingsSaveTimer; Timer? _colsSaveTimerField;
    Timer _colsSaveTimer => _colsSaveTimerField ??= new Timer(_ => _post(() => Cfg.ServerColumns = Columns.Save()), null, Timeout.Infinite, Timeout.Infinite);
    public void FlushSettings() { try { _colsSaveTimerField?.Dispose(); } catch (ObjectDisposedException) { } _colsSaveTimerField = null; if (_settingsDirty) { _settingsDirty = false; WriteSettingsNow(); } }
    bool _settingsDirty;
    void SaveSettings() { if (!_persist) return; _settingsDirty = true; _settingsSaveTimer ??= new Timer(_ => { if (_settingsDirty) { _settingsDirty = false; WriteSettingsNow(); } }, null, Timeout.Infinite, Timeout.Infinite); _settingsSaveTimer.Change(250, Timeout.Infinite); }
    void WriteSettingsNow() { if (!_persist) return; try { Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!); File.WriteAllText(_cfgPath, JsonSerializer.Serialize(Cfg)); } catch { } }

    // ---------- toast ----------
    string _toast = "", _toastAct = ""; bool _toastOn; int _toastGen; Action? _toastAction;
    /// The notifications on screen (the window draws them): the time by level and length of the text, a pause under the mouse and while the window is not active, no stacking of the same one, four at most.
    public ToastQueue Toasts { get; } = new();
    // The live connections of the dashboard: the busiest of the reading of the Clash API that the app already takes every two seconds (no extra request); empty while no tunnel runs.
    readonly Kvn.Services.LiveFlowTracker _flowTracker = new(); readonly object _flowGate = new();
    public IReadOnlyList<Kvn.Services.LiveFlow> Flows { get; private set; } = Array.Empty<Kvn.Services.LiveFlow>();
    public event Action? FlowsChanged;
    void LiveFlowsRead(System.Text.Json.JsonElement root, double seconds) { IReadOnlyList<Kvn.Services.LiveFlow> flows; lock (_flowGate) flows = _flowTracker.Observe(root, seconds); if (WindowVisible) _post(() => { Flows = flows; FlowsChanged?.Invoke(); }); }   // the tracker keeps counting; the scene is fed only while it can be seen
    /// Render runs only (tools/win10_scene_shots.ps1): the live connections of a REAL recorded answer of the Clash API (the file the tests use), run through the real tracker on two consecutive readings so they have speeds, shown as if the tunnel carried them.
    public void ShowRecordedFlowsForRender(string? recordingPath)
    {
        if (string.IsNullOrEmpty(recordingPath) || !System.IO.File.Exists(recordingPath)) return;
        var rec = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(recordingPath))!;
        IReadOnlyList<Kvn.Services.LiveFlow> best = Array.Empty<Kvn.Services.LiveFlow>(); double bestSpeed = -1;   // the pair of consecutive real readings in which the connections moved the most
        for (int i = 1; i < rec.Count; i++)
        {
            var tracker = new Kvn.Services.LiveFlowTracker(); IReadOnlyList<Kvn.Services.LiveFlow> flows = Array.Empty<Kvn.Services.LiveFlow>();
            foreach (var k in new[] { i - 1, i }) { using var doc = System.Text.Json.JsonDocument.Parse(rec[k]!["payload"]!.ToJsonString()); flows = tracker.Observe(doc.RootElement, rec[k]!["at"]!.GetValue<double>()); }
            double sum = flows.Sum(f => f.BytesPerSecond); if (sum > bestSpeed) { bestSpeed = sum; best = flows; }
        }
        Flows = best; FlowsChanged?.Invoke();
    }
    void ClearFlows() { lock (_flowGate) _flowTracker.Reset(); if (Flows.Count == 0) return; Flows = Array.Empty<Kvn.Services.LiveFlow>(); FlowsChanged?.Invoke(); }
    /// Set by the window: a notification does not run out in a window nobody looks at.
    bool _windowActive = true; public bool WindowActive { get => _windowActive; set { bool back = value && !_windowActive; _windowActive = value; if (back) AfterPayment(); } }
    /// Whether the window can be seen (shown and not minimized): the pictures animate only then, whatever the keyboard focus is (`AnimationPolicy`). Set by the window.
    public bool WindowVisible { get; private set; } = true;
    public event Action? WindowVisibleChanged;
    public void SetWindowVisible(bool visible) { if (WindowVisible == visible) return; WindowVisible = visible; WindowVisibleChanged?.Invoke(); Programs?.SetWindowShown(visible); Devices?.SetWindowShown(visible); if (visible) { _sched?.CheckOnOpen(); CatchUpWindow(); } }   // opening the window refetches our own service's list once it is an hour old (s5x6 2026-12-07)
    Timer? _toastTimer;
    /// `LineToast`: what happens to the running connection is one notification that changes its words.
    const string LineToast = "line";
    public void ShowToast(string t, string? actionText = null, Action? action = null, string? level = null, string key = "")
    { using var _span = Kvn.Domain.Tracing.Begin("окно", "ShowToast", detailMs: 15);
        Notify?.Invoke(t); _toastTimer ??= new Timer(_ => { if (Toasts.Items.Count > 0) _post(() => Toasts.Tick(ToastPolicy.TickMs, WindowActive)); }, null, ToastPolicy.TickMs, ToastPolicy.TickMs);   // no toast, no tick (it ticked five times a second forever after the first one)
        Toasts.Show(level ?? ToastLevelOf(t), t, title: "", minMs: actionText is null ? 0 : 7000, actionText: actionText ?? "", action: action, key: key);
    }
    /// The level of a message by how the app words it: failures begin with «Не удалось», a done thing ends in a past participle.
    static string ToastLevelOf(string t) =>
        t.StartsWith("Не удалось", StringComparison.Ordinal) || t.StartsWith("Ошибка", StringComparison.Ordinal) || t.StartsWith("Соединение оборвалось", StringComparison.Ordinal) ? "error"
        : t.StartsWith("Сначала", StringComparison.Ordinal) || t.StartsWith("Внимание", StringComparison.Ordinal) || t.StartsWith("Видео YouTube", StringComparison.Ordinal) || t.StartsWith("Сервер ", StringComparison.Ordinal) && t.Contains("медленный") ? "warning"
        : t.Contains("сохранён") || t.Contains("скопирован") || t.Contains("удалён") || t.Contains("удалена") || t.Contains("добавлен") || t.Contains("обновлен") || t.Contains("закреплён") ? "success" : "info";

    // ---------- connection ----------
    // ---------- the big details window (right-click menu, «⋯» button) ----------
    /// The columns of the server table: width, shown or not; remembered in the settings.
    public ServerColumns Columns { get; } = new();

    // ---- several servers selected at once (Shift / Ctrl + click) ----
    IReadOnlyList<ServerRow> _multi = Array.Empty<ServerRow>();
    public IReadOnlyList<ServerRow> SelectedRows => _multi;
    public int MultiCount => _multi.Count;
    /// The page tells which rows are selected now (headers of groups are not servers and are left out).
    public void SetSelectedRows(IEnumerable<ServerRow> rows) { _multi = rows.Where(r => !r.IsHeader && r.Server is not null).ToList(); Raise(nameof(MultiCount), nameof(PingAllText), nameof(SpeedAllText), nameof(MultiHint)); }
    public string MultiHint => _multi.Count > 1 ? $"Выбрано серверов: {_multi.Count}" : "";
    List<StoredServer> MultiStored() => _multi.Select(r => _lib.State.Servers.FirstOrDefault(x => x.Id == r.Server!.StoredId)).Where(x => x is not null).Select(x => x!).ToList();
    /// Esc: stops whatever check is running (the ping queue, the speed pass, the working-server search). True when something was stopped.
    public bool StopChecks()
    {
        bool any = _pinger.Busy || _speed.Busy || _findCts is not null; if (!any) return false;
        _pinger.Cancel(); _speed.Cancel(); try { _findCts?.Cancel(); } catch (ObjectDisposedException) { } ShowToast("Проверки остановлены"); return true;
    }
    /// The Delete key: asks first (a server added by hand is only its link; removing it cannot be undone).
    public async Task DeleteSelectedConfirmedAsync()
    {
        if (Selected is not { } s || Dialogs is null) return;
        if (await Dialogs.Confirm("Удалить сервер?", $"«{s.Name}» будет убран из списка.", "Удалить")) DeleteCmd.Execute(null);
    }
    public Cmd PingManyCmd => new(() => { var t = MultiStored(); if (t.Count == 0) return; var due = t.Where(x => MayMeasure(x.Id, Kvn.Services.Measurements.MeasureKind.Ping)).ToList(); if (due.Count == 0) { ShowToast("Все выбранные серверы измерены меньше часа назад: их числа оставлены как есть"); return; } int queued = RequestPings(due, announceEach: due.Count <= 8); if (queued > 0) ShowToast($"Проверяю задержку выбранных серверов: {queued}" + (due.Count < t.Count ? $" (ещё {t.Count - due.Count} измерены меньше часа назад)" : "")); });
    public Cmd SpeedManyCmd => Cmd.Async(() => SpeedAsync(_multi.Select(r => r.Server!).ToList()), e => ShowToast("Ошибка: " + e.Message));
    public Cmd FavoriteManyCmd => new(() =>
    {
        var items = _multi.Select(r => r.Server!).ToList(); if (items.Count == 0) return; bool set = items.Any(i => !i.Favorite);   // any not a favourite yet: all become favourites; all already: all are removed
        foreach (var i in items) { i.Favorite = set; _lib.SetFavorite(i.StoredId, set); } Rebuild(); ShowToast(set ? $"В избранное: {items.Count}" : $"Убрано из избранного: {items.Count}");
    });
    public Cmd CopyLinksManyCmd => new(() => { var links = _multi.Select(r => r.Server!.Link).Where(l => !string.IsNullOrEmpty(l)).ToList(); if (links.Count == 0) return; CopyRequested?.Invoke(string.Join("\n", links)); ShowToast($"Скопировано ссылок: {links.Count}"); });
    public Cmd DeleteManyCmd => Cmd.Async(async () =>
    {
        var items = _multi.Select(r => r.Server!).ToList(); if (items.Count == 0) return;
        var own = items.Where(i => i.Manual && !(State != ConnState.Off && i == CurrentServer)).ToList(); int skipped = items.Count - own.Count;
        if (own.Count == 0) { ShowToast("Серверы подписок приходят с сервера подписки: удалите подписку целиком. Подключённый сервер сначала отключите"); return; }
        if (Dialogs is not null && !await Dialogs.Confirm($"Удалить выбранные серверы ({own.Count})?", skipped > 0 ? $"Серверы подписок и подключённый сервер не удаляются: пропущено {skipped}." : "Это нельзя отменить.", "Удалить")) return;
        foreach (var i in own) { _lib.RemoveServer(i.StoredId); All.Remove(i); } Selected = null; SelectedRow = null; _multi = Array.Empty<ServerRow>(); Rebuild(); ShowToast($"Удалено серверов: {own.Count}");
    });

    /// A screenshot aid: the traffic the dashboard picture shows (Mbit/s), without any real traffic.
    public void PreviewTraffic(double downMbps, double upMbps) { _down = downMbps; _up = upMbps; Raise(nameof(DownValue), nameof(UpValue)); }
    public Cmd DetailsCmd => Cmd.Async(async () => { if (Selected is { } s) await ShowServerDetails(s); });
    /// «Проверка пути»: for the chosen server, per address family, a real TCP connection and a real TLS handshake with the server's own name, outside the tunnel. The answer names the exact address and a plain verdict for each family,
    /// so a filtered IPv4 («данные не пришли») and a passing IPv6 can be told apart, and the text can be pasted to whoever helps.
    public Cmd PathCheckCmd => Cmd.Async(async () =>
    {
        if (Selected is not { } s || _lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId) is not { } st) return;
        if (State == ConnState.On && Cfg.Tun) { ShowToast("Проверка пути идёт мимо туннеля, а при включённом TUN её пакеты вошли бы в него. Отключитесь и повторите"); return; }
        ShowToast($"Проверяю путь до «{s.Name}»…"); var started = DateTime.UtcNow;
        var results = await PathProbe.RunAsync(st.Server, st.Port > 0 ? st.Port : 443, _conn.Dns);
        foreach (var r in results) Log(r.Passes ? "INFO" : "WARN", "путь", $"«{s.Name}»: {r.Line}");
        var rows = results.Select(r => new KV(r.Family == 0 ? "Адрес" : $"IPv{r.Family}" + (r.Address.Length > 0 ? " · " + r.Address : ""), r.Verdict + (r.Ms is { } ms ? $" ({ms} мс)" : "") + (r.Detail.Length > 0 ? " — " + r.Detail : ""))).ToList();
        var copy = $"Проверка пути {started:HH:mm:ss} UTC, {(Cfg.Tun ? "TUN" : "прокси")}, VPN {(State == ConnState.On ? "включён" : "выключен")}\n" + string.Join("\n", results.Select(r => r.Line));
        if (Dialogs is not null) await Dialogs.Details(new DetailsVM("Проверка пути · " + s.Name, new[] { new DetailsGroup("Результат по семействам адреса", rows) }, "Копировать результат", copy));
    });
    public Cmd CopySubscriptionAddressCmd => new(() => { if (SelectedSub is { } s && _lib.State.Subscriptions.FirstOrDefault(x => x.Id == s.Id) is { } sub) { CopyRequested?.Invoke(sub.Url); ShowToast("Адрес подписки скопирован"); } });
    public Cmd SubDetailsCmd => Cmd.Async(async () => { if (SelectedSub is { } s) await ShowSubscriptionDetails(s); });
    public Cmd SubSettingsCmd => Cmd.Async(async () => { if (SelectedSub is { } s) await EditSubscriptionAsync(s.Id); });

    /// The settings of one subscription as a page of real fields; on «Сохранить» they are written to the library, and the subscription is refreshed with them when the person asks (a refusal for a missing HWID is fixed by exactly this).
    public async Task EditSubscriptionAsync(string id)
    {
        if (Dialogs is null) return; var sub = _lib.State.Subscriptions.FirstOrDefault(x => x.Id == id); if (sub is null) return;
        var vm = new SubSettingsVM(Kvn.Services.DeviceIds.Hwid(_paths.DataDirectory))
        {
            Name = sub.Name, Url = sub.Url, AutoUpdate = sub.AutoUpdate, SendHwid = sub.SendHwid, Hwid = sub.Hwid, UserAgent = sub.UserAgent,
            ProfileIndex = Math.Max(0, Array.IndexOf(SubSettingsVM.Profiles, sub.ClientProfile)), IntervalIndex = Math.Max(0, Array.IndexOf(SubSettingsVM.IntervalHours, sub.UserIntervalHours)),
        };
        if (!await Dialogs.Edit("Параметры подписки · " + sub.Name, vm, "Сохранить")) return;
        if (!vm.CanSave) { ShowToast("Адрес подписки не заполнен или неверен: параметры не сохранены"); return; }
        _lib.Edit(id, s =>
        {
            s.Name = vm.Name.Trim().Length > 0 ? vm.Name.Trim() : s.Name; s.Url = vm.Url.Trim(); s.AutoUpdate = vm.AutoUpdate; s.SendHwid = vm.SendHwid; s.Hwid = vm.Hwid.Trim(); s.UserAgent = vm.UserAgent.Trim();
            s.ClientProfile = SubSettingsVM.Profiles[vm.ProfileIndex]; s.UserIntervalHours = SubSettingsVM.IntervalHours[vm.IntervalIndex]; s.BackoffUntil = null; s.FailureCount = 0;
        });
        SyncFromLibrary(); ShowToast("Параметры подписки сохранены. Обновляю её с ними…", "Обновить сейчас", () => _ = UpdateSubById(id));
        _ = UpdateSubById(id);
    }
    async Task UpdateSubById(string id) { var item = Subs.FirstOrDefault(x => x.Id == id); if (item is null) return; try { SubBusy = true; await UpdateSub(item); } catch (Exception e) when (e is not OperationCanceledException) { ShowToast("Не удалось обновить подписку: " + e.Message); } finally { SubBusy = false; } }
    public async Task ShowServerDetails(ServerItem s)
    {
        if (Dialogs is null) return; var stored = _lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId); var sub = stored is null || stored.SubscriptionId.Length == 0 ? null : _lib.State.Subscriptions.FirstOrDefault(x => x.Id == stored.SubscriptionId);
        var (mask, _) = MaskingMenuFor(s);
        var row = Rows.FirstOrDefault(r => r.Server == s);
        ServerPageVM? page = null; var quality = QualityOf(s.Service?.Quality, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); var ownBreaks = OwnBreaksOf(s.StoredId);
        page = new ServerPageVM(s, sub is null ? (s.Group.Length > 0 ? s.Group + " · добавлен вручную" : "добавлен вручную") : "подписка «" + sub.Name + "»" + (s.Group.Length > 0 && s.Group != sub.Name ? " · " + s.Group : ""),
            new KV[] { new("Адрес", s.Address), new("Порт", s.Port.ToString()), new("Имя сервера в TLS (SNI)", s.Sni), new("Транспорт", s.Transport) },
            new KV?[] { new("Протокол", s.Proto), new("Схема ссылки", stored?.Scheme ?? ""), new("Ядро, которое ведёт протокол", s.Core), new("Маскировка для этого сервера", mask), (stored?.Scheme ?? "").StartsWith("naive", StringComparison.OrdinalIgnoreCase) ? new("UDP: звонки и игры", stored is not null && LineNote.TakesPackets(stored, _lib.State.Subscriptions) ? "проходит" : "не проходит, только TCP") : null }.OfType<KV>().ToArray(),
            new KV[] { new("Название у провайдера", stored?.ProviderName ?? ""), new("Страна", s.Country == "—" ? "" : s.Country), new("Группа", s.Group), new("Источник", sub is null ? "добавлен вручную" : "подписка «" + sub.Name + "»") })
        {
            History = Kvn.Core.ServerHistoryVM.Build(Book, s.StoredId), QualityWord = s.Ours ? quality.Word : "", QualityKind = quality.Kind, QualityRows = quality.Rows, QualityFrom = quality.From, OwnTitle = ownBreaks.Title, OwnRows = ownBreaks.Rows, LastBreaks = ownBreaks.Last,
            AllBreaksCmd = new Cmd(() => { page?.RequestClose?.Invoke(); HistoryTab = 1; Navigate?.Invoke("history"); }),
            ConnectCmd = Cmd.Async(() => { if (row is not null) SelectedRow = row; page?.RequestClose?.Invoke(); return ConnectToAsync(s); }, e => ShowToast("Ошибка: " + e.Message)),
            PingCmd = Cmd.Async(() => { if (row is not null) SelectedRow = row; return PingOneAsync(s); }, e => ShowToast("Ошибка: " + e.Message)),
            FavoriteCmd = new Cmd(() => { ToggleFavoriteCmd.Execute(s); page?.Refresh(); }),
            CopyCmd = new Cmd(() => { CopyRequested?.Invoke(s.LinkText); ShowToast("Ссылка скопирована"); }),
            ComplainCmd = Cmd.Async(() => { page?.RequestClose?.Invoke(); return ShowComplaint(s); }),
            DeleteCmd = new Cmd(() => { SelectedRow = row; DeleteCmd.Execute(null); page?.RequestClose?.Invoke(); }),
        };
        await Dialogs.Edit(s.Name, page, "");
    }
    public async Task ShowSubscriptionDetails(SubscriptionItem item)
    {
        if (Dialogs is null) return; var sub = _lib.State.Subscriptions.FirstOrDefault(x => x.Id == item.Id); if (sub is null) return;
        string Date(DateTime? t) => t is { } v ? v.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "не было";
        var hours = sub.UserIntervalHours > 0 ? sub.UserIntervalHours : sub.UpdateHours;
        var groups = new List<DetailsGroup>
        {
            new("Подписка", new KV[] { new("Название", sub.Name), new("Сайт", item.Url), new("Серверов", item.Nodes.ToString()), new("Состояние", sub.LastError.Length > 0 ? "ошибка" : "обновлена") }),
            new("Обновление", new KV[] { new("Последнее обновление", Date(sub.UpdatedAt)), new("Последняя проверка", Date(sub.LastCheckedAt)), new("Автообновление", sub.AutoUpdate ? "включено" : "выключено"), new("Интервал, часов", hours > 0 ? hours.ToString() : "по умолчанию"), new("Профиль клиента", sub.ClientProfile) }),
            new("Тариф", new KV[] { new("Трафик", item.Traffic), new("Срок", item.Expires) }),
        };
        if (sub.LastError.Length > 0) groups.Add(new("Последняя ошибка", new KV[] { new("Что произошло", sub.LastError), new("Что делать", "Включите Zapret (вкладка «Zapret») или VPN и нажмите «Обновить»") }));
        if (sub.Warnings.Count > 0 || sub.SkippedCount > 0) groups.Add(new("Разбор подписки", new KV[] { new("Пропущено записей", sub.SkippedCount.ToString()), new("Замечаний", sub.Warnings.Count.ToString()) }.Concat(sub.Warnings.Take(5).Select((w, i) => new KV("Замечание " + (i + 1), w))).ToArray()));
        await Dialogs.Details(new DetailsVM(sub.Name, groups, "Копировать адрес подписки", sub.Url));
    }

    // ---------- Ctrl+V anywhere: a pasted key, link or subscription of any protocol opens the add window at once ----------
    /// Returns true when the text was something to add (the caller then marks the key press handled).
    public async Task<bool> PasteAsync(string? clipboard)
    {
        // our own link and the links of other clients: the address inside
        clipboard = QuickLink.Parse(clipboard) switch { QuickLink.Import i => i.Url, QuickLink.Raw r => r.Text, _ => clipboard };
        var offer = ClipboardImport.Classify(clipboard); if (offer.Kind == ClipboardKind.None || Dialogs is null) return false;
        if (offer.Kind == ClipboardKind.Subscription)
        {
            await OfferSubscription(offer.Text, "", "Добавить подписку"); return true;
        }
        await AddServersFlow(new AddServerVM { Link = offer.Text }, offer.Count == 1 ? "Добавить сервер" : $"Добавить серверы ({offer.Count})"); return true;
    }

    async Task AddServersFlow(AddServerVM vm, string title)
    {
        if (!await Dialogs!.Edit(title, vm, "Добавить") || !vm.Valid) return;
        var lines = Kvn.Import.LinkParser.LooksLikeWireGuardConf(vm.Link) || vm.Link.TrimStart().StartsWith('{') ? new[] { vm.Link } : Kvn.Import.LinkParser.SplitLines(vm.Link).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        int added = 0; string? lastName = null, problem = null; StoredServer? last = null;
        foreach (var line in lines)
        {
            try { last = _lib.AddLink(line); lastName = last.Name; added++; }
            catch (NotPortedException e) { problem = "Этот протокол в Dev-сборке ещё не поддержан: " + e.Message.Replace("not ported yet: ", ""); }
            catch (Exception e) when (e is LinkParseException or ArgumentException or FormatException) { problem = "Не удалось разобрать ссылку: " + e.Message; }
        }
        SyncFromLibrary(); if (last is not null) SelectedRow = Rows.FirstOrDefault(r => r.Server?.StoredId == last.Id);
        ShowToast(added == 1 && problem is null ? $"Добавлен сервер «{lastName}»" : added > 0 ? $"Добавлено серверов: {added}" + (problem is null ? "" : ". " + problem) : problem ?? "Нечего добавлять");
    }

    async Task AddSubscriptionFlow(SubVM vm, string title)
    {
        if (!await Dialogs!.Edit(title, vm, "Добавить") || string.IsNullOrWhiteSpace(vm.Url)) return;
        SubBusy = true; ShowToast("Загружаю подписку…");
        try
        {
            var s = await _lib.AddSubscriptionAsync(vm.Name, vm.Url, TunnelProxyPort, configure: sub => { sub.SendHwid = vm.SendHwid; if (vm.ProfileIndex > 0) sub.ClientProfile = SubSettingsVM.Profiles[Math.Clamp(vm.ProfileIndex, 1, 3)]; }); SyncFromLibrary(); int n = _lib.State.Servers.Count(x => x.SubscriptionId == s.Id);
            ShowToast(n > 0 ? $"Подписка «{s.Name}»: серверов {n}" : $"Подписка сохранена, но не загружена. {(s.LastError.Length > 0 ? s.LastError + ". " : "")}Включите Zapret (вкладка «Zapret») или VPN и нажмите «Обновить»: она загрузится сама, когда появится путь");
        }
        catch (SubscriptionFetchException e) when (e.Message.Contains("HWID", StringComparison.Ordinal) && !vm.SendHwid)
        {   // the provider wants a device identifier: say so and offer to repeat the same request with one, instead of sending the person to a settings page of a subscription that was never saved
            ShowToast(e.Message, "Повторить с HWID", () => { vm.SendHwid = true; _ = AddSubscriptionRetry(vm); });
        }
        catch (SubscriptionFetchException e) { Log("ERROR", "subs", $"Новая подписка не загружена: {e.Message}"); ShowToast(e.Message); } finally { SubBusy = false; }
    }
    async Task AddSubscriptionRetry(SubVM vm)
    {
        SubBusy = true; ShowToast("Загружаю подписку с идентификатором устройства…");
        try
        {
            var s = await _lib.AddSubscriptionAsync(vm.Name, vm.Url, TunnelProxyPort, configure: sub => { sub.SendHwid = true; if (vm.ProfileIndex > 0) sub.ClientProfile = SubSettingsVM.Profiles[Math.Clamp(vm.ProfileIndex, 1, 3)]; }); SyncFromLibrary();
            ShowToast($"Подписка «{s.Name}»: серверов {_lib.State.Servers.Count(x => x.SubscriptionId == s.Id)}");
        }
        catch (SubscriptionFetchException e) { ShowToast(e.Message); } finally { SubBusy = false; }
    }

    /// What the person is told when the app leaves a line by itself (never silent: owner decisions 2026-11-29).
    /// The wait of a silent fresh line as the person set it (the toast names it); the default is the app's own 5 s.
    public static int FreshSecondsForToast { get; set; } = 5;
    public static string SwitchToastText(string why, string toName) =>
        why.StartsWith("линия молчит") ? $"Линия не ответила за {Math.Clamp(FreshSecondsForToast, 2, 30)} с. Подключаюсь к «{toName}»" : why == "сервер не поднимается" ? $"Сервер не ответил. Подключаюсь к «{toName}»" : why == ConnectionSupervisor.SickExitReason ? $"Сервер теряет новые соединения. Перехожу на «{toName}»" : why == ConnectionSupervisor.RestartReason ? $"Прежний сервер скоро перезапустится. Перешли на «{toName}»" : why == ConnectionSupervisor.DropsReason ? $"Перешли на «{toName}»" : why == ConnectionSupervisor.ReturnReason ? $"Ваш сервер «{toName}» снова отвечает: возвращаюсь на него" : "Переключено на «" + toName + "»";
    /// Screenshot runs only: the toast of a silent line left.
    public void PreviewLeftLineToast(string toName) => ShowToast(SwitchToastText("линия молчит: нет ответа через туннель", toName));
    /// Screenshot runs only: the toast of the return to the person's own server.
    public void PreviewReturnToast(string toName) => ShowToast(SwitchToastText(ConnectionSupervisor.ReturnReason, toName));

    // ---------- the family advice: a connection over IPv4 failed and the setting or the network may be why (owner decision 2026-11-29; nothing changes unless the person presses the button) ----------
    FamilyAdviceKind _familyAdvice;
    void SetFamilyAdvice(FamilyAdviceKind kind) { if (_familyAdvice == kind) return; _familyAdvice = kind; Raise(nameof(HasFamilyAdvice), nameof(FamilyAdviceText), nameof(ShowEnableIpv6Button)); }
    /// Screenshot runs only: the advice block drawn with the setting case (true) or cleared (false).
    public void PreviewFamilyAdvice(bool on) => SetFamilyAdvice(on ? FamilyAdviceKind.SwitchOff : FamilyAdviceKind.None);
    public bool HasFamilyAdvice => _familyAdvice != FamilyAdviceKind.None && _state == ConnState.Off;
    public string FamilyAdviceText => HasFamilyAdvice ? FamilyAdvice.TextOf(_familyAdvice) ?? "" : "";
    public bool ShowEnableIpv6Button => HasFamilyAdvice && _familyAdvice == FamilyAdviceKind.SwitchOff;
    public string EnableIpv6ButtonText => FamilyAdvice.ButtonText;
    /// The button of the advice: the setting is switched on BY THE PERSON (the journal says so), then the connection is tried again.
    public Cmd EnableIpv6FirstCmd => new(() => { Cfg.ServerFamilyMode = "auto"; Log("INFO", "family", "«IPv6 к серверу первым» включено пользователем (кнопка под сообщением о сбое)"); SetFamilyAdvice(FamilyAdviceKind.None); ConnectSelectedCmd.Execute(null); });

    // ---------- failure notice (the path check, vpnbot's verdict, the «Отправить отчёт» button) ----------
    FailureReport? _failure;
    /// Screenshot runs only: the failure block of the dashboard (text, «Отправить отчёт», «Проверить соединение») drawn with a sample sentence, to see its layout.
    public void PreviewFailure(string line = "GB 4uka · VLESS gRPC · TLS · V5")
    {
        var ok = DateTime.Now.AddMinutes(-9); var lost = DateTime.Now.AddMinutes(-3);
        PutLineResult(new LineResult("NL Amsterdam · VLESS Reality", ok.ToString("HH:mm"), "работает", "подключено", ok, "NL"));
        PutLineResult(new LineResult("DE Frankfurt · Hysteria2", lost.ToString("HH:mm"), "у вас", "нет интернета у вас: не открывается и обычный сайт мимо VPN. Проверьте подключение к сети.", lost, "DE"));
        var facts = new ReportContract.AttemptFacts(CoreCode: "TARGET_TLS_REJECTED");
        SetFailure(new FailureReport(1, false, null, null, SendStatus.Available, line, FailureNotice.Of(line, facts, new Dictionary<string, Check>(), null)));   // the neutral line first
        // then vpnbot's verdict replaces it (a sample sentence of the service's wording; the real one comes in the reply to the report)
        SetFailure(new FailureReport(1, false, null, null, SendStatus.Sent, line, FailureNotice.Of(line, facts, new Dictionary<string, Check>(), "Сервер не отвечает на порту 443: путь закрыт между вами и сервером.")));
    }
    int _autoSwitchPending;
    string _lastNoticeToast = "";
    /// The cause goes to the notifications at the top right as well (owner 2026-12-03): the neutral line when the line fails, then vpnbot's full error when its verdict replaces it; the same text is not repeated.
    void ToastNotice(FailureReport? f)
    {
        if (HasEnded) return;   // the ended subscription explains it, the panel says so with the buttons
        if (f?.Notice is not { Code: not FailureNotice.None } n || n.Text == _lastNoticeToast) return; _lastNoticeToast = n.Text;
        if (_state == ConnState.On && !SilentShown) return;   // the connection works again: a late word about the past failure stays in the history of the lines
        ShowToast(n.Text, level: n.Code is FailureNotice.ServerSilent ? "warning" : "error", key: LineToast);
    }
    void SetFailure(FailureReport? f) { _failure = f; TellState(); NoteLineResult(f); ToastNotice(f); Raise(nameof(RecentLines), nameof(HasRecentLines), nameof(DiagnosisText), nameof(HasDiagnosis), nameof(ShowReportButton), nameof(ReportButtonText), nameof(CanSendReport), nameof(ReportNote), nameof(HasReportNote)); }
    /// Shown while the app is off AND while it already tries the next line (owner order 2026-12-03: the person sees what broke during the switch, not only after it).
    bool FailureShown => _failure is not null && _state is ConnState.Off or ConnState.Connecting;
    /// The cause in plain words (`FailureNotice`: the local causes at once, otherwise «сервер не ответил, проверяем» until vpnbot's verdict replaces it), and what the app does next.
    public string DiagnosisText
    {
        get
        {
            if (!FailureShown || HasEnded) return "";
            var text = _failure!.Notice?.Text ?? (_failure.Checking ? "Проверяем, где закрыт путь до сервера…" : _failure.DiagnosisText ?? "");
            return _state == ConnState.Connecting && !WaitingShown && CurrentServer is { } next && next.Name != _failure.Line ? text + $"\nПодключаюсь к «{next.Name}»." : text;
        }
    }

    // ---------- the last result of each line tried (owner order 2026-12-03: «your internet / this server / our side» at a glance) ----------
    public sealed record LineResult(string Name, string When, string Side, string Text, DateTime At, string Country = "") { public bool HasFlag => Kvn.Core.Flags.File(Country) != null; }
    readonly List<LineResult> _lineResults = new(); const int LineResultsKept = 6;
    public IReadOnlyList<LineResult> RecentLines { get { lock (_lineResults) return _lineResults.OrderByDescending(r => r.At).ToList(); } }
    public bool HasRecentLines { get { if (HasEnded) return false; lock (_lineResults) return _lineResults.Any(r => r.Side != "работает"); } }
    static string SideOf(string code) => code switch { FailureNotice.NoInternet => "у вас", FailureNotice.CoreFailed => "приложение", FailureNotice.KeyRefused => "ключ", FailureNotice.Verdict => "разбор сервиса", _ => "сервер" };
    void NoteLineResult(FailureReport? f)
    {
        if (f?.Notice is not { } n || f.Line.Length == 0) return; var prefix = $"«{f.Line}»: "; var text = n.Text.StartsWith(prefix, StringComparison.Ordinal) ? n.Text[prefix.Length..] : n.Text;
        PutLineResult(new LineResult(f.Line, DateTime.Now.ToString("HH:mm"), SideOf(n.Code), text, DateTime.Now, All.FirstOrDefault(x => x.Name == f.Line)?.Country ?? ServerMapper.Country(f.Line)));
    }
    void PutLineResult(LineResult r) { lock (_lineResults) { _lineResults.RemoveAll(x => x.Name == r.Name); _lineResults.Add(r); while (_lineResults.Count > LineResultsKept) _lineResults.Remove(_lineResults.MinBy(x => x.At)!); } Raise(nameof(RecentLines), nameof(HasRecentLines)); }
    public bool HasDiagnosis => DiagnosisText.Length > 0;
    public bool ShowReportButton => FailureShown && _failure!.Status is SendStatus.Available or SendStatus.Sending or SendStatus.Queued;
    public string ReportButtonText => FailureShown && _failure!.Status == SendStatus.Sending ? "Отправляем…" : "Отправить отчёт";
    public bool CanSendReport => FailureShown && !_failure!.Checking && _failure.Status != SendStatus.Sending;
    public string ReportNote => !FailureShown ? "" : _failure!.Status switch { SendStatus.Sent => "Отчёт отправлен", SendStatus.Queued => "Отчёт в очереди, отправим при первой связи", _ => "" };
    public bool HasReportNote => ReportNote.Length > 0;
    public Cmd SendReportCmd => Cmd.Async(async () => { await _reporter.ForceReport(); });

    ConnState _state = ConnState.Off; ServerItem? _cur; string _uptime = "00:00:00"; double _down, _up; double _totDown, _totUp; int _ping;
    public ConnState State { get => _state; private set { if (Set(ref _state, value)) Raise(nameof(HasFamilyAdvice), nameof(FamilyAdviceText), nameof(ShowEnableIpv6Button), nameof(StateKey), nameof(StateText), nameof(IsOn), nameof(IsOff), nameof(IsBusy), nameof(NotBusy), nameof(ButtonText), nameof(StateHint), nameof(Connecting), nameof(DiagnosisText), nameof(HasDiagnosis), nameof(ShowReportButton), nameof(ReportButtonText), nameof(CanSendReport), nameof(ReportNote), nameof(HasReportNote), nameof(PingNowText), nameof(ServerPingText), nameof(HasServerPing)); TellState(); } }
    /// The connection is up and its server answers nothing (`ConnectionSupervisor.SilenceChanged`): the window says so instead of «Подключено» (owner's screenshot 2026-12-22).
    bool _noNetwork; bool NoNetworkShown => _noNetwork && _state == ConnState.On && !SilentShown;
    bool _silent; bool SilentShown => _silent && _state == ConnState.On;
    void SetSilent(bool on) { if (_silent == on) return; _silent = on; Raise(nameof(StateKey), nameof(StateText), nameof(StateHint), nameof(TrayTitle), nameof(PingNowText), nameof(ServerPingText), nameof(HasServerPing)); }
    /// Screenshot runs only: the connected window with a silent server.
    /// The server of the running session went silent (its name) or answers again (null): told once each way.
    /// The report keeps the name as the provider wrote it, the screen shows it without the flag letters.
    static FailureReport? Shown(FailureReport? f)
    {
        if (f is null || f.Line.Length == 0) return f; var name = ServerNaming.WithoutFlag(f.Line); return name == f.Line ? f : f with { Line = name, Notice = f.Notice is { } n ? n with { Text = n.Text.Replace(f.Line, name) } : null };
    }

    void TellSilence(string? server)
    {
        bool was = _silent; SetSilent(server is not null); if (was == _silent) return;
        if (server is not null) { Log("ERROR", "vpn", $"Сервер «{server}» не отвечает, VPN не работает. Жду, когда он восстановится"); ShowToast($"VPN не работает: сервер «{server}» не отвечает. Продолжу сам, когда он восстановится, или выберите другой сервер", level: "error", key: LineToast); }
        else if (_conn.State == LinkState.On) { Log("INFO", "vpn", "Сервер снова отвечает, VPN работает"); ShowToast("Сервер снова отвечает, VPN работает", level: "success", key: LineToast); }
    }
    /// The computer lost its network under the running connection, or has it again.
    void TellNetwork(bool lost, bool works)
    {
        if (_noNetwork != lost) { _noNetwork = lost; Raise(nameof(StateKey), nameof(StateText), nameof(StateHint), nameof(TrayTitle)); } if (_state != ConnState.On) return;
        if (lost) ShowToast("У компьютера пропала сеть. Проверьте кабель или Wi-Fi: VPN продолжит сам, когда она вернётся", level: "warning", key: LineToast);
        else if (works) ShowToast("Сеть вернулась, VPN работает", level: "success", key: LineToast);
    }
    /// Screenshot runs only: the connected window of a computer that lost its network.
    public void PreviewNoNetworkWindow(bool on) { if (on) { _since = DateTime.Now; State = ConnState.On; } TellNetwork(on, works: false); if (!on) State = UiState(_conn.State); }
    public void PreviewSilent(bool on) => TellSilence(on ? CurrentServer?.Name ?? "" : null);
    public string StateKey => SilentShown ? "silent" : WaitingShown || NoNetworkShown ? "waiting" : _state.ToString().ToLowerInvariant();   // «waiting» is drawn still by the scene: the wait for the network can last hours
    bool WaitingShown => _waitingNet && _state == ConnState.Connecting && _conn.State == LinkState.Off;
    string _stageText = ""; public string ConnectStageText { get => _stageText; private set { if (Set(ref _stageText, value)) Raise(nameof(StateText), nameof(TrayTitle)); } }
    public string StateText => _state switch { ConnState.Off => "Отключено", ConnState.Connecting when WaitingShown => _waitingServer ? "Восстанавливаю связь…" : "Жду сеть…", ConnState.Connecting => ConnectStageText.Length > 0 ? ConnectStageText + "…" : "Подключение…", ConnState.On when SilentShown => "Сервер не отвечает", ConnState.On when NoNetworkShown => "Жду сеть…", ConnState.On => "Подключено", _ => "Отключение…" };
    /// «по IPv6» / «по IPv4»: the family of the connection to the server as the OS shows it; empty while unknown.
    public string FamilyText => ConnectionFamily.Label(_conn.Family) is { Length: > 0 } f ? "по " + f : "";
    public string StateHint => _state switch { ConnState.Off => "Нажмите на сферу, чтобы подключиться", ConnState.Connecting when WaitingShown => _waitingServer ? "Серверы пока не отвечают, пробую снова сам. Нажмите, чтобы отменить" : "Подключусь сам, когда интернет вернётся. Нажмите, чтобы отменить", ConnState.Connecting => "Запускаю родное ядро и поднимаю TUN", ConnState.On when SilentShown => "VPN сейчас не работает. Проверяю сервер сам, соединение продолжится, когда он ответит. Можно выбрать другой сервер", ConnState.On when NoNetworkShown => "У компьютера нет сети: проверьте кабель или Wi-Fi. VPN продолжит сам, когда она вернётся", ConnState.On => $"Через {CurrentServer?.Name} · ядро {CurrentServer?.Core}{(FamilyText.Length > 0 ? " · " + FamilyText : "")}", _ => "Закрываю соединения" };
    public bool IsOn => _state == ConnState.On; public bool IsOff => _state == ConnState.Off; public bool IsBusy => _state is ConnState.Connecting or ConnState.Stopping; public bool NotBusy => !IsBusy; public bool Connecting => _state == ConnState.Connecting;
    public string ButtonText => _state switch { ConnState.Off => "Подключиться", ConnState.On => "Отключиться", ConnState.Connecting when WaitingShown => "Отменить", _ => "Подождите…" };
    public ServerItem? CurrentServer { get => _cur; set { if (Set(ref _cur, value)) Raise(nameof(CurrentCountry), nameof(CurrentName), nameof(CurrentProto), nameof(CurrentCore), nameof(ServerLine), nameof(StateHint)); RaiseEnded(); } }
    public string CurrentCountry => _cur?.Country ?? "";
    public string CurrentName => _cur?.Name ?? "Сервер не выбран"; public string CurrentProto => _cur?.Proto ?? "—"; public string CurrentCore => _cur?.Core ?? "—";
    /// The facts the hero card of the dashboard shows beside the scene: how the traffic goes (TUN or the system proxy) and the server with its protocol and core.
    /// The local proxy as the programs see it: the real ports while connected, the chosen ones before (they may move by 2 if busy).
    public string ProxySocksText => $"127.0.0.1:{(State != ConnState.Off && _conn.UserSocksPort > 0 ? _conn.UserSocksPort : Cfg.ProxySocksPort)}";
    public string ProxyHttpText => $"127.0.0.1:{(State != ConnState.Off && _conn.UserHttpPort > 0 ? _conn.UserHttpPort : Cfg.ProxyHttpPort)}";
    public string ProxyNote => State == ConnState.On ? "Работает, пока есть соединение. Порты меняются в настройках." : "Откроется при подключении. Порты меняются в настройках.";
    public Cmd SetProxyModeCmd => new(() => Cfg.Tun = false); public Cmd SetTunModeCmd => new(() => Cfg.Tun = true);
    public Cmd CopySocksCmd => new(() => { CopyRequested?.Invoke(ProxySocksText); ShowToast("Скопировано: SOCKS5 " + ProxySocksText); });
    public Cmd CopyHttpCmd => new(() => { CopyRequested?.Invoke(ProxyHttpText); ShowToast("Скопировано: HTTP " + ProxyHttpText); });
    public string ModeText => Cfg.Tun ? "Режим TUN" : Cfg.SystemProxy ? "Системный прокси" : "Прокси без системного";
    /// The caption under the switch says what the switch does NOW (it was a fixed «Выключен: …» under a switch that was on: owner's screenshot 2026-12-06).
    public string SystemProxyHint => Cfg.SystemProxy ? "Включён: пока VPN подключён, Windows направляет программы через туннель" : "Выключен: порты ниже работают, но Windows их сама не использует";
    public string ModeHint => Cfg.Tun ? "Весь трафик компьютера идёт через туннель" : Cfg.SystemProxy ? "Через туннель идут программы с прокси Windows" : "Windows программы не направляет: через туннель идут только программы, где прокси указан вручную";
    public string ServerLine => CurrentServer is null ? "сервер не выбран" : (CurrentProto.Length > 0 ? CurrentProto : CurrentName) + (CurrentCore.Length > 0 && !string.Equals(CurrentCore, CurrentProto, StringComparison.OrdinalIgnoreCase) ? " · " + CurrentCore : "");
    public string Uptime { get => _uptime; private set => Set(ref _uptime, value); }
    public string DownText => Speed(_down); public string UpText => Speed(_up);
    /// The live speed in the unit of the settings (`SpeedFormat`). `SpeedLook` changes when the unit or the dial does: the picture and the chart draw again.
    string Speed(double mbit) => SpeedFormat.Number(mbit, Cfg.SpeedUnitIndex); string SpeedUnitText => SpeedFormat.Unit(Cfg.SpeedUnitIndex); public (bool Dial, int Unit) SpeedLook => (Cfg.SpeedDial, Cfg.SpeedUnitIndex);
    public string DownTitle => $"Загрузка, {SpeedUnitText}"; public string UpTitle => $"Отдача, {SpeedUnitText}"; public string AvgDownSub => $"{SpeedUnitText} · за выбранное окно"; public string AvgUpSub => SpeedUnitText;
    public string TotalDownText => FormatBytes(_totDown); public string TotalUpText => FormatBytes(_totUp);
    public string PingNowText => _state == ConnState.On && _ping > 0 && !SilentShown ? $"{_ping} мс" : "—";
    /// The small line under the server's name on the connection picture: the measured delay while connected, otherwise nothing at all (a lone «—» there read as a stray underscore, owner 2026-12-06).
    public string ServerPingText => _state == ConnState.On && _ping > 0 && !SilentShown ? $"задержка {_ping} мс" : ""; public bool HasServerPing => ServerPingText.Length > 0;
    public double[] DownSeries { get; } = new double[90]; public double[] UpSeries { get; } = new double[90];
    public Cmd ConnectCmd { get; } public Cmd PingAllCmd { get; }
    int _pingDone, _pingTotal; bool _pinging; public string PingAllText => _pinging ? $"Остановить ({_pingDone} из {_pingTotal})" : _multi.Count > 1 ? $"Пинг выбранных ({_multi.Count})" : "Пинг всех";
    /// One server answered (or did not): the row shows it. A server that could not be measured keeps its earlier value, only the log tells why.
    void OnToServer(ServerRttSampler.Sample o)
    {
        if (o.Ms is not { } ms || All.FirstOrDefault(x => x.StoredId == o.Id) is not { } row) return;
        row.ToServer = Math.Max(1, ms); _lib.SetToServer(o.Id, row.ToServer);
        if (!_rttNoted.TryGetValue(o.Id, out var noted) || DateTime.UtcNow - noted > TimeSpan.FromMinutes(10)) { _rttNoted[o.Id] = DateTime.UtcNow; Book.Add(o.Id, Kvn.Services.Measurements.MeasureKind.ToServer, row.ToServer, true, "self"); }   // the passive reading is kept at most every ten minutes
        if (_rttLogged != o.Id) { _rttLogged = o.Id; Log("INFO", "rtt", $"«{row.Name}»: до сервера {ms} мс (по статистике соединения в ядре Windows, без отправки пакетов; соединений: {o.Connections})"); }
    }
    /// Checks THIS server (the one a button names), whatever the table shows: a server in a collapsed group has no row, so it can never be reached through the selection.
    public async Task PingOneAsync(ServerItem s)
    {
        if (State == ConnState.On && s == CurrentServer) { await MeasurePing(); ShowToast($"{s.Name}: {(s.PingText.Length > 0 ? s.PingText : "не измерен")}"); return; }
        if (_lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId) is { } st) { RequestPings(new[] { st }, announceEach: true); }
    }
    // ---- the one door for every ping request (owner 2026-12-01: "fix it architecturally… show the ping right away… each one on its own line right when it finishes checking") ----
    // The owner's journal: six Hysteria2 servers were «checked» with a tunnel up, each waited 10-20 s only to be turned down, and the screen showed nothing. Now the policy (`ProbePolicy`) judges every server FIRST:
    // a server it turns down shows «н/д» in its row at once (reason on hover, a line in the journal) and is never queued; the others show «…» and get their number in their own row the moment their own check ends.
    /// Whether the other servers are checked from inside the running tunnel (the person's setting): the tunnel must be up for that.
    public Func<bool> TunnelProbes { get; set; } = null!;
    /// The tunnel offers a SOCKS port: Hysteria2 and NaiveProxy can then be checked through it by a gasket relay (`LatencyProbe.GasketConfig`).
    public Func<bool> TunnelRelay { get; set; } = () => false;
    bool _announceEach;
    /// Returns how many servers were queued for a real check.
    int RequestPings(IReadOnlyList<StoredServer> servers, bool announceEach)
    {
        bool viaTunnel = TunnelProbes(); var go = new List<StoredServer>(); int refused = 0; string reason = "";
        int skippedFresh = 0;
        foreach (var s in servers)
        {
            var row = All.FirstOrDefault(x => x.StoredId == s.Id);
            // a repeated «Ping all» does not measure again what answered a moment ago (a single, named check always runs)
            if (!announceEach && Book.Last(s.Id, Kvn.Services.Measurements.MeasureKind.Ping) is { } recent && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(recent.T) < PingFreshness.SkipIfMeasuredWithin) { skippedFresh++; continue; }
            var verdict = ProbePolicy.Judge(PlanNode.From(s.ToImported(), s.Id), viaTunnel, TunnelRelay());
            if (verdict.Measurable) { if (row is not null) { row.PingNote = ""; row.PingBusy = true; } go.Add(s); continue; }
            refused++; if (reason.Length == 0) reason = verdict.Reason; string name = row?.Name ?? s.Name;
            if (row is not null) { row.PingBusy = false; row.PingNote = verdict.Reason; }
            Log("INFO", "ping", $"«{name}»: не измерен ({verdict.Reason})"); if (announceEach) ShowToast($"{name}: н/д. {Tip(verdict)}");
        }
        if (refused > 0 && !announceEach) ShowToast($"Не будут измерены: {refused}. {reason}. {Tip(new ProbeVerdict(false, servers.Count > 0 && reason.Contains("через туннель") ? Refusal.UdpViaTunnel : Refusal.ConnectOnly, reason))}");
        if (skippedFresh > 0 && go.Count == 0 && refused == 0) ShowToast($"Все серверы ({skippedFresh}) проверены меньше 10 минут назад: заново не проверяю. Один сервер можно проверить кнопкой в его строке.");
        _announceEach = announceEach && go.Count > 0; if (go.Count > 0) _pinger.Request(go); return go.Count;
    }
    static string Tip(ProbeVerdict v) => v.Why == Refusal.UdpViaTunnel ? $"{v.Reason}. Отключите VPN и повторите." : v.Why == Refusal.ConnectOnly ? $"{v.Reason}: нажмите на сервер и подключитесь." : v.Reason;
    void OnPingMeasured(PingOutcome o)
    {
        var row = All.FirstOrDefault(x => x.StoredId == o.ServerId); if (row is null) return; row.PingBusy = false;
        // Through the live tunnel the number is the check itself; the active line's own trip, measured in the same round, is shown beside it, smaller (owner 2026-12-06, `TunnelPing`).
        int leg = o.Result.ViaTunnel ? o.Result.LegMs ?? 0 : 0;
        if (o.Result.State != ProbeResult.Unmeasured) Book.Add(row.StoredId, Kvn.Services.Measurements.MeasureKind.Ping, o.Result.State == ProbeResult.Ok ? o.Result.PingMs ?? 0 : 0, o.Result.State == ProbeResult.Ok, o.Result.ViaTunnel ? "tunnel" : "direct", o.Result.State == ProbeResult.Ok ? "" : o.Result.Reason);
        if (o.Result.State is ProbeResult.Ok or ProbeResult.NoAnswer && _lib.State.Servers.FirstOrDefault(x => x.Id == row.StoredId) is { } line)
        {   // the red mark: an unanswered check counts only when the internet is known to work (a live connection, or a server name the resolver itself says is gone)
            if (o.Result.State == ProbeResult.NoAnswer && (_conn.State == LinkState.On && !_silent || NetworkProof.Of(o.Result.State, o.Result.Reason))) _marks.InternetWorks();
            _marks.Note(line, o.Result.State == ProbeResult.Ok ? Kvn.Outage.LineSign.Worked : Kvn.Outage.LineSign.NoAnswer);
        }
        if (o.Result.State == ProbeResult.Ok)
        {
            row.PingNote = ""; row.PingViaTunnel = o.Result.ViaTunnel; row.PingLeg = leg; row.Ping = o.Result.PingMs ?? 0; _lib.SetMeasured(row.StoredId, row.Ping, null, o.Result.ViaTunnel, leg);
            if (o.Result.ViaTunnel) Log("INFO", "ping", $"«{row.Name}» через туннель: {row.Ping} мс, текущий сервер в том же проходе {(leg > 0 ? leg + " мс" : "не измерен")}");
            if (_announceEach) ShowToast($"{row.Name}: {row.PingText}");
        }
        else if (o.Result.State == ProbeResult.NoAnswer) { row.PingNote = ""; row.LastGoodNote = LastGoodNoteOf(row.StoredId); row.Ping = 9999; _lib.SetMeasured(row.StoredId, 9999, null); Log("WARN", "ping", $"«{row.Name}»: {o.Result.Reason}"); if (_announceEach) ShowToast($"{row.Name}: нет ответа"); }
        else { row.PingNote = o.Result.Reason; Log("INFO", "ping", $"«{row.Name}»: не измерен ({o.Result.Reason})"); if (_announceEach) ShowToast($"{row.Name}: н/д. {o.Result.Reason}"); }
        RefreshTop();
    }
    readonly Kvn.Services.Servers.LineMarkStore _marks;
    /// The marks on the rows. `forgot`: the PC is in another network, so the timeouts measured in the last one say nothing either.
    void ApplyMarks(bool forgot)
    {
        if (forgot) { Log("INFO", "servers", "Сеть сменилась: прежние отметки «не подключается» сняты"); foreach (var r in All) if (r.Ping >= 9999) { r.Ping = 0; r.LastGoodNote = ""; _lib.SetMeasured(r.StoredId, 0, null); } }
        var marked = _marks.Marked(_lib.State.Servers); foreach (var r in All) r.DeadAt = marked.TryGetValue(r.StoredId, out var at) ? at : null;
    }
    /// Screenshot runs only: the red mark on some rows.
    public void PreviewMarks(params int[] rows) { var shown = Rows.Select(r => r.Server).OfType<ServerItem>().ToList(); foreach (var i in rows) if (i < shown.Count) shown[i].DeadAt = DateTime.UtcNow.AddMinutes(-7); }
    /// «последний ответ 142 мс, 7 мин назад» from the measurement book, or empty.
    string LastGoodNoteOf(string storedId)
    {
        var good = Book.LastGood(storedId, Kvn.Services.Measurements.MeasureKind.Ping); var last = Book.Last(storedId, Kvn.Services.Measurements.MeasureKind.Ping); var now = DateTimeOffset.UtcNow;
        TimeSpan? goodAge = good is null ? null : now - DateTimeOffset.FromUnixTimeSeconds(good.T);
        var failureAge = last is { Ok: false } l ? now - DateTimeOffset.FromUnixTimeSeconds(l.T) : TimeSpan.Zero;
        return PingFreshness.FailureNote(goodAge, failureAge);
    }
    /// At the end of a mass check: servers that answered before and are silent together are told to the person, not left as a column of timeouts.
    void ShowSilentTogetherHint()
    {
        int answering = All.Count(r => r.Ping is > 0 and < 9999); int silentBefore = All.Count(r => r.Ping >= 9999 && Book.LastGood(r.StoredId, Kvn.Services.Measurements.MeasureKind.Ping) is not null);
        var hint = PingFreshness.SilentTogetherHint(silentBefore, answering); if (hint.Length == 0) return;
        Log("WARN", "ping", hint); ShowToast(hint);
    }
    // ---- speed test: one server at a time through its own temporary core, random order, a pause between servers ----
    int _speedDone, _speedTotal; bool _speeding; readonly List<string> _speedSkipped = new();
    public string SpeedAllText => _speeding ? $"Остановить ({_speedDone} из {_speedTotal})" : _multi.Count > 1 ? $"Тест выбранных ({_multi.Count})" : "Тест скорости";
    public Cmd SpeedAllCmd { get; private set; } = null!; public Cmd SpeedSelectedCmd { get; private set; } = null!;
    void OnSpeedMeasured(SpeedOutcome o)
    {
        var row = All.FirstOrDefault(x => x.StoredId == o.ServerId); if (row is null) return;
        if (o.Result.State == ProbeResult.Ok && o.Result.Mbps is { } mbps)
        {
            Book.Add(row.StoredId, Kvn.Services.Measurements.MeasureKind.Speed, mbps, true, "direct"); row.Speed = mbps; _lib.SetMeasured(row.StoredId, null, mbps); Log("INFO", "speed", $"«{row.Name}»: {mbps:0.0} МБ/с");
            if (o.Result.Services is { Count: > 0 } services)
            {
                row.SetServices(ServiceCheck.SummaryText(services.Select(kv => (kv.Key, kv.Value.Code))), ServiceCheck.Services.Where(s => services.ContainsKey(s.Key)).Select(s => new KV(s.Title, services[s.Key].Text)).ToList());
                Log("INFO", "speed", $"«{row.Name}» открывает: {row.ServicesText}");
            }
        }
        else { Book.Add(row.StoredId, Kvn.Services.Measurements.MeasureKind.Speed, 0, false, "direct", o.Result.Reason); row.Speed = -1; _lib.SetMeasured(row.StoredId, null, -1); Log("WARN", "speed", $"«{row.Name}»: {(o.Result.Reason.Length > 0 ? o.Result.Reason : "нет ответа")}"); }
    }
    void OnSpeedProgress(int done, int total, bool finished)
    {
        _speedDone = done; _speedTotal = total; _speeding = !finished; Raise(nameof(SpeedAllText));
        if (!finished) return; _findSpeedDone?.TrySetResult();
        foreach (var row in All) row.SpeedPercent = -1;
        // skipped servers are told once, in one line: one popup per server gave dozens on a list of native servers
        if (_speedSkipped.Count > 0) { var distinct = _speedSkipped.Distinct().ToList(); Log("INFO", "speed", $"Пропущено серверов: {_speedSkipped.Count}. " + string.Join("; ", distinct.Take(3))); ShowToast($"Не измерено через ядро: {_speedSkipped.Count} (причины в журнале)"); _speedSkipped.Clear(); }
    }
    /// Starts a pass over the given servers (all when null); a second press stops it.
    async Task SpeedAsync(IReadOnlyList<ServerItem>? rows)
    {
        if (_speed.Busy) { _speed.Cancel(); ShowToast("Тест скорости остановлен"); return; }
        var targets = (rows ?? All.ToList()).Select(r => (Row: r, Stored: _lib.State.Servers.FirstOrDefault(x => x.Id == r.StoredId))).Where(t => t.Stored is not null).ToList(); if (targets.Count == 0) return;
        if (targets.Count > 1 && !await Dialogs!.Confirm("Проверить скорость всех серверов?", $"Серверов: {targets.Count}. Каждый скачивает тестовый файл несколько секунд, по одному, с паузой 10–20 секунд между серверами, чтобы оператор связи не увидел список серверов разом. Это тратит трафик и время, тест можно остановить.", "Начать")) return;
        if (targets.Count > 1) { var due = targets.Where(t => MayMeasure(t.Row.StoredId, Kvn.Services.Measurements.MeasureKind.Speed)).ToList(); if (due.Count == 0) { ShowToast("Скорость этих серверов измерена меньше часа назад: числа оставлены как есть"); return; } if (due.Count < targets.Count) ShowToast($"Скорость ещё у {targets.Count - due.Count} серверов измерена меньше часа назад: их пропускаю"); targets = due; }
        _speedSkipped.Clear(); foreach (var t in targets) t.Row.SpeedPercent = -1;
        _speed.Start(targets.Select(t => (t.Stored!.Id, PlanNode.From(t.Stored.ToImported(), t.Stored.Id), t.Row.Country)));
    }
    public bool Tun { get => Cfg.Tun; set { Cfg.Tun = value; Raise(); } }
    static string FormatBytes(double mb) => mb >= 1024 ? $"{mb / 1024:0.00} ГБ" : $"{mb:0.0} МБ";

    bool _waitingNet, _waitingServer;
    /// Render only: the dashboard as it looks while the app waits for the network after a failed connect (and the toast it shows).
    public void PreviewWaitingForNetwork(bool on, bool server = false) { _waitingNet = on; _waitingServer = on && server; State = UiState(_conn.State); Raise(nameof(StateKey), nameof(StateText), nameof(StateHint), nameof(ButtonText), nameof(TrayTitle), nameof(DiagnosisText)); if (on) ShowToast(WaitingToast, key: LineToast); }
    string WaitingToast => _sup.WaitingForServer || _waitingServer ? "Связь с сервером потеряна: подключусь сам, как только он ответит" : "Нет интернета: подключусь сам, когда он вернётся";
    ConnState UiState(LinkState s) => s switch { LinkState.Off => _waitingNet ? ConnState.Connecting : ConnState.Off, LinkState.Connecting => ConnState.Connecting, LinkState.On => ConnState.On, _ => ConnState.Stopping };
    async Task ToggleConnect() { if (_state == ConnState.Off) await Connect(); else if (_state == ConnState.On) await Disconnect(); else if (_state == ConnState.Connecting) await _sup.DisconnectAsync(); }
    /// Connects to THIS server (the one a button names), whatever the table shows: a server in a collapsed group or behind a filter has no row, so it can never be reached through the selection (found on the owner's journal 2026-12-01: «Подключиться» on a found server did nothing).
    public Task ConnectToAsync(ServerItem server) => ConnectToAsyncImpl!(server);
    Func<ServerItem, Task>? ConnectToAsyncImpl;
    async Task Connect(ServerItem? chosen = null)
    {
        var s = chosen ?? Selected ?? CurrentServer ?? (_lib.Selected is { } last ? All.FirstOrDefault(x => x.StoredId == last.Id) : null) ?? All.FirstOrDefault(x => !x.OnlyByHand) ?? All.FirstOrDefault();
        if (s == null) { ShowToast("Сначала добавьте подписку или сервер"); Navigate?.Invoke("servers/subs"); return; }
        var stored = _lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId); if (stored == null) { ShowToast("Сервер не найден"); return; }
        CurrentServer = s; _lib.Select(stored.Id); Log("INFO", "core", $"Сервер «{s.Name}»: протокол {s.Proto}, ядро {s.Core}, режим {(Cfg.Tun ? "TUN" : "системный прокси")}");
        try { await _sup.ConnectAsync(stored, Cfg.Tun ? TunnelMode.Tun : TunnelMode.Proxy); }
        catch (OperationCanceledException) { Log("INFO", "core", "Подключение отменено"); }
        catch (SessionException e) { Log("ERROR", "core", e.Message); foreach (var l in e.Tail.TakeLast(6)) Log("ERROR", "core", l); ShowToast(_sup.WaitingForNetwork ? WaitingToast : "Не удалось подключиться: " + e.Message, key: LineToast); }
        catch (Exception e) when (e is CoreMissingException or IOException or InvalidOperationException or ArgumentException or NotPortedException or JsonException or ZapretException) { Log("ERROR", "core", e.Message); ShowToast(_sup.WaitingForNetwork ? WaitingToast : "Не удалось подключиться: " + e.Message, key: LineToast); }
    }
    async Task Disconnect() { await _sup.DisconnectAsync(); }

    /// Open the folder with the file selected (the person saved something to send: they should not have to look for it). Not in a screenshot or test run.
    void RevealInFolder(string file) { if (!_persist) return; try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false, Arguments = "/select,\"" + file + "\"" }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } }

    // ---- which row is the connected one: derived from the service, in ONE place ----
    // The row of the server the link runs through is green, the row of the server being connected to (or switched to) is amber with its line. Both come from `_conn.Current` and the link state, never from flags that
    // each command set by hand: a switch, a restart, a refreshed subscription (new ids) or a rebuilt list used to leave the VPN connected with no row lit (owner, 2026-11-29).
    string? _switchingTo; int _switchSeq; (string Address, int Port, string Proto)? _activeSig;
    void ApplyActive()
    { using var _span = Kvn.Domain.Tracing.Begin("окно", "ApplyActive (какая строка подключена)", detailMs: 15); ShowDrops();
        var stored = _conn.Current; var st = _conn.State; ServerItem? item = null;
        if (stored is not null && st != LinkState.Off)
        {
            item = All.FirstOrDefault(x => x.StoredId == stored.Id);
            if (item is null && _activeSig is { } sig) item = All.FirstOrDefault(x => x.Address == sig.Address && x.Port == sig.Port && x.Proto == sig.Proto);   // the id changed with a refresh: find it by what it is
            if (item is not null) _activeSig = (item.Address, item.Port, item.Proto);
        }
        foreach (var o in All)
        {
            bool mine = item is not null && ReferenceEquals(o, item);
            o.IsCurrent = mine && st == LinkState.On;
            o.IsTarget = (mine && st == LinkState.Connecting) || (_switchingTo is not null && o.StoredId == _switchingTo && !(mine && st == LinkState.On));
        }
        if (item is not null) CurrentServer = item;
        RefreshTop();
    }

    /// A manual switch while connected: hot when the core can (the same session, a moment), otherwise a restart on the new server; the row of the new server shows the real stages either way.
    async Task SwitchToAsync(StoredServer target, ServerItem row)
    {
        int mine = ++_switchSeq; _switchingTo = target.Id; row.ConnectStage = "Переключаю на новый сервер"; row.ConnectProgress = 0.3; ApplyActive();
        var mode = Cfg.Tun ? TunnelMode.Tun : TunnelMode.Proxy;
        try { await _sup.SwitchAsync(target, mode); if (mine == _switchSeq) { row.ConnectProgress = 1; _lib.Select(target.Id); } }
        catch (OperationCanceledException) { Log("INFO", "core", "Переключение отменено: выбран другой сервер"); }   // a later choice took over: only the LAST one is carried out
        catch (Exception e) when (e is SessionException or IOException or InvalidOperationException or ArgumentException or CoreMissingException)
        {   // the attempt on the new server itself failed (the supervisor already restarted onto it): that is the answer, a second try on the same server would only cost the same wait again
            Log("ERROR", "core", e.Message); if (e is SessionException se) foreach (var l in se.Tail.TakeLast(6)) Log("ERROR", "core", l); ShowToast("Не удалось подключиться: " + e.Message, key: LineToast);
        }
        finally { if (mine == _switchSeq) { _switchingTo = null; ApplyActive(); } }
    }

    void OnLinkState(LinkState s)
    { using var _span = Kvn.Domain.Tracing.Begin("окно", "OnLinkState (смена состояния соединения)", detailMs: 15);
        State = UiState(s);
        if (s == LinkState.On && CurrentServer is { } working) PutLineResult(new LineResult(working.Name, DateTime.Now.ToString("HH:mm"), "работает", "подключено", DateTime.Now));
        Raise(nameof(DiagnosisText), nameof(HasDiagnosis));
        Raise(nameof(ProxySocksText), nameof(ProxyHttpText), nameof(ProxyNote));
        if (s == LinkState.On) OnPhonesConnected();
        if (s != LinkState.On) { ClearFlows(); SetSilent(false); ApplyWaits = false; }
        Raise(nameof(TrayTitle), nameof(TraySub));
        if (s == LinkState.Connecting) SetFamilyAdvice(FamilyAdviceKind.None);
        if (s == LinkState.Connecting) { foreach (var o in All) { o.ConnectProgress = 0; o.ConnectStage = ""; } ConnectStageText = ""; } else ConnectStageText = "";
        ApplyActive();   // which row is connected, which is being connected to: derived from the service, nowhere else
        if (s == LinkState.On)
        {
            _since = DateTime.Now; _totDown = _totUp = 0; Rebuild(); StartSession();
            Log("INFO", "core", $"Подключено: {CurrentServer?.Name}"); ShowToast("Подключено · " + CurrentServer?.Name); if (Cfg.SelfPing) StartPingSchedule(); _rttLogged = ""; if (Cfg.PassiveRtt) _rtt.Start();
            _ = _sched.RetryViaTunnelAsync();   // subscriptions that could not load while the VPN was off load now, through it
            _sched.CheckOnOpen();   // our own service's list follows the server: refetched on connect once it is an hour old
        }
        else if (s == LinkState.Off)
        {
            _ = Share.OnDisconnectedAsync(() => _sup.WaitingForNetwork); EndSession(); Rebuild(); _down = _up = 0; Array.Clear(DownSeries); Array.Clear(UpSeries); SeriesChanged?.Invoke(); RaiseSpeeds(); Stats.Save(true);
            StopPingSchedule(); _rtt.Stop(); _ping = 0; Raise(nameof(PingNowText), nameof(ServerPingText), nameof(HasServerPing)); Log("INFO", "core", "Отключено, ядра остановлены"); if (_switchingTo is null && !_sup.WaitingForNetwork) ShowToast("Отключено");
        }
    }

    readonly Kvn.Outage.RepeatFold _repeats = new();
    void OnSessionLog(SessionEvent e)
    {
        if (e.Kind == "log") { var t = e.Text; int i = t.IndexOf(']'); var src = t.StartsWith('[') && i > 0 ? t[1..i] : "core"; var (level, text) = CoreLogLine.Parse(i > 0 ? t[(i + 1)..] : t); bool pass = _repeats.Pass(level, src, text, DateTime.UtcNow, out var over); foreach (var o in over) Log(o.Level, o.Source, o.Text); if (pass) Log(level, src, text); }
        else Log(e.Kind is "failed" && !Kvn.Domain.SessionEnd.Is(e.Text) ? "ERROR" : e.Kind is "warn" ? "WARN" : "INFO", "core", e.Text);
    }

    // The latency of the connected server is NOT measured the moment the tunnel comes up: «a tunnel opened, then at once an extra request to a Google address» is a pattern a filter can learn. The first figure comes after a random
    // 25-70 s, and only once real traffic already flows (the request then hides among what the person is doing); after that every random 5-12 minutes, never on a fixed timer, never while idle. The person's own button measures at once.
    CancellationTokenSource? _pingSched;
    void StartPingSchedule() { StopPingSchedule(); var cts = _pingSched = new CancellationTokenSource(); _ = Task.Run(() => PingScheduleAsync(cts.Token)); }
    void StopPingSchedule() { try { _pingSched?.Cancel(); } catch (ObjectDisposedException) { } _pingSched = null; }
    async Task PingScheduleAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(25, 71)), ct);
            while (!ct.IsCancellationRequested)
            {
                for (int waited = 0; _down + _up < 0.05 && waited < 600; waited += 5) await Task.Delay(5000, ct);   // wait for real traffic (at most ten minutes), then measure inside it
                if (_conn.State != LinkState.On) return;
                if (_down + _up < 0.05) continue;   // still idle after ten minutes: no measurement this round (it measured anyway, against the rule above; audit 2026-12-07)
                var tcs = new TaskCompletionSource(); _post(async () => { try { await MeasurePing(); } finally { tcs.TrySetResult(); } }); await tcs.Task;
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(Math.Max(60, Cfg.SelfPingMinMinutes * 60), Math.Max(Cfg.SelfPingMinMinutes * 60 + 1, Cfg.SelfPingMaxMinutes * 60 + 1))), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// One real request through the tunnel: the latency of the connected server (the only server the app may measure without exposing the others).
    async Task MeasurePing()
    {
        if (_conn.State != LinkState.On || CurrentServer == null || _silent) return;   // a silent server is not measured: its checks have their own pace
        try { if (_conn.State != LinkState.On) return; _ping = await LatencyProbe.WarmRttAsync(_conn.HttpPort); Book.Add(CurrentServer.StoredId, Kvn.Services.Measurements.MeasureKind.Ping, _ping, true, "self"); CurrentServer.PingViaTunnel = false; CurrentServer.PingLeg = 0; CurrentServer.Ping = _ping; _lib.SetMeasured(CurrentServer.StoredId, _ping, null); Raise(nameof(PingNowText), nameof(ServerPingText), nameof(HasServerPing)); RefreshTop(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or SessionException or InvalidOperationException) { Log("WARN", "core", "Проверка задержки через туннель не удалась: " + e.Message); }
    }

    void OnTraffic(TrafficSample t)
    { using var _span = Kvn.Domain.Tracing.Begin("окно", "OnTraffic (счётчики и график)", detailMs: 10);
        if (_state != ConnState.On) return;
        _down = t.DownBps / 1e6; _up = t.UpBps / 1e6; _totDown += _down / 8; _totUp += _up / 8; TellTraffic();
        Stats.Add(new Reading(t.At, _down, _up, _ping)); Array.Copy(DownSeries, 1, DownSeries, 0, 89); DownSeries[89] = _down; Array.Copy(UpSeries, 1, UpSeries, 0, 89); UpSeries[89] = _up;
        if (!WindowVisible) { _trafficStale = true; return; }   // a hidden window gets no numbers (about 240 notifications a minute while minimised, owner 2026-12-07); they come in one go when it is shown
        SeriesChanged?.Invoke(); RaiseSpeeds(); RaiseChanged(nameof(DownValue), nameof(UpValue)); RaiseStats();
    }
    bool _trafficStale;
    void CatchUpWindow()
    {
        if (_trafficStale) { _trafficStale = false; SeriesChanged?.Invoke(); RaiseSpeeds(); RaiseChanged(nameof(DownValue), nameof(UpValue)); RaiseStats(); }
        if (_state == ConnState.On) Tick();
    }
    void RaiseSpeeds() => RaiseChanged(nameof(DownText), nameof(UpText), nameof(TotalDownText), nameof(TotalUpText));

    void Tick() { _tick++; if (_state != ConnState.On) return; var up = DateTime.Now - _since; Uptime = $"{(int)up.TotalHours:00}:{up.Minutes:00}:{up.Seconds:00}"; }
    public void Prefill() { }

    // ---------- diagnostics ----------
    // The checks run at the same time (no pauses between them), every row is listed from the start and fills in as its answer comes; the progress is the share of answered checks.
    public ObservableCollection<DiagStep> DiagSteps { get; } = new(); bool _diagBusy; int _diagProgress; string _diagSummary = "Проверка покажет, на каком шаге возникает проблема.", _diagTitle = "Проверка ещё не запускалась", _diagState = "idle";
    public bool NotDiagBusy => !_diagBusy; public bool DiagRunning => _diagBusy;
    public string DiagSummary { get => _diagSummary; private set => Set(ref _diagSummary, value); }
    public string DiagTitle { get => _diagTitle; private set => Set(ref _diagTitle, value); }
    /// "idle", "running", "ok" or "warn": the colour and the big icon of the page header.
    public string DiagState { get => _diagState; private set { if (Set(ref _diagState, value)) Raise(nameof(DiagGlyph)); } }
    public string DiagGlyph => _diagState switch { "ok" => "\uE73E", "warn" => "\uE7BA", "running" => "\uE895", _ => "\uE9D9" };
    public int DiagProgress { get => _diagProgress; private set { if (Set(ref _diagProgress, value)) Raise(nameof(DiagProgressText)); } }
    public string DiagProgressText => _diagBusy ? $"{_diagProgress}%" : "";
    static readonly string[] RequiredCores = { "sing-box.exe", "xray.exe", "hysteria.exe", "zapret-amnezia.exe", "naive.exe" };
    /// What is checked, in the order of the list. `ok`: true is good, false is a problem, null is "not applicable now" (the VPN is off, so a live check has nothing to look at).
    (string name, Func<(bool? ok, string detail)> run)[] DiagChecks(bool on) => new (string, Func<(bool?, string)>)[]
    {
        ("Ядра приложения", () => { var missing = RequiredCores.Where(f => !File.Exists(Path.Combine(_paths.CoreDirectory, f))).ToList(); return missing.Count == 0 ? (true, $"все {RequiredCores.Length} на месте: {_paths.CoreDirectory}") : (false, "не хватает: " + string.Join(", ", missing) + ". Обновите или переустановите приложение"); }),
        ("Шаблон маршрутов", () => File.Exists(_paths.TemplateFile) || File.Exists(_paths.ShippedTemplate) ? (true, "sing-box default.json") : (false, "шаблон не найден")),
        ("Подписки", () => { var subs = _lib.State.Subscriptions; if (subs.Count == 0) return (null, "подписок нет"); var bad = subs.Where(x => x.LastError.Length > 0).ToList(); return bad.Count == 0 ? (true, $"подписок: {subs.Count}, серверов: {All.Count}") : (false, $"не обновилась: {string.Join(", ", bad.Select(x => x.Name))}. Откройте «Серверы → Подписки»"); }),
        ("Выбранный сервер", () =>
        {
            if (CurrentServer is { } cur) return (true, $"{cur.Name} · {cur.Proto}");
            if (All.Count == 0) return (false, "список пуст: добавьте подписку или сервер");
            if (on) return (null, "соединение идёт через сервер, которого уже нет в списке");
            // nothing chosen is not a fault: the connect button takes the last used server, or the first one of the list
            var next = _lib.Selected is { } last ? All.FirstOrDefault(x => x.StoredId == last.Id) : null; next ??= All.First();
            return (true, $"выбирать не обязательно: подключится «{next.Name}»");
        }),
        (CurrentServer is null ? "Родное ядро" : $"Родное ядро · {CurrentCore}", () => on ? (true, "работает") : (null, "VPN выключен: проверка не применима")),
        (ModeText, () =>
        {
            if (!on) return (null, "VPN выключен: проверка не применима");
            if (Cfg.Tun) return (true, "весь трафик идёт через туннель");
            try { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"); var enabled = k?.GetValue("ProxyEnable") is int i && i == 1; var server = k?.GetValue("ProxyServer") as string ?? ""; return enabled ? (true, "включён в Windows: " + server) : (false, "в Windows выключен: приложения не используют прокси"); }
            catch (Exception e) when (e is System.Security.SecurityException or IOException) { return (null, "не удалось прочитать настройку Windows"); }
        }),
        ("Трафик идёт", () => on ? (true, $"↓ {Speed(_down)} · ↑ {Speed(_up)} {SpeedUnitText}") : (null, "VPN выключен: проверка не применима")),
    };
    public Cmd RunDiagCmd => Cmd.Async(async () =>
    {
        if (_diagBusy) return; _diagBusy = true; Raise(nameof(NotDiagBusy), nameof(DiagRunning)); DiagProgress = 0; DiagState = "running"; DiagTitle = "Проверяю…"; DiagSummary = "Все проверки идут одновременно."; DiagSteps.Clear();
        bool on = IsOn; var checks = DiagChecks(on); foreach (var c in checks) DiagSteps.Add(new DiagStep { Name = c.name, Status = "running", Detail = "…" });
        int finished = 0, problems = 0, skipped = 0;
        await Task.WhenAll(checks.Select(async (c, i) =>
        {
            (bool? ok, string detail) r; try { r = await Task.Run(c.run); } catch (Exception e) { r = (false, "проверка не удалась: " + e.Message); }
            var st = DiagSteps[i]; st.Detail = r.detail; st.Status = r.ok switch { true => "ok", false => "warn", _ => "skip" };
            if (r.ok == false) problems++; else if (r.ok == null) skipped++;
            DiagProgress = ++finished * 100 / checks.Length;
        }));
        DiagState = problems == 0 ? "ok" : "warn";
        DiagTitle = problems == 0 ? (on ? "Всё работает" : "Настройки в порядке") : problems == 1 ? "Найдена 1 проблема" : $"Найдено проблем: {problems}";
        DiagSummary = problems == 0 ? (on ? "Соединение работает, замечаний нет." : "Приложение готово. Проверки живого соединения выполнятся, когда VPN будет включён.") : (on ? "Исправьте отмеченное значком ⚠ и запустите проверку снова." : "Исправьте отмеченное и запустите проверку снова.");
        _diagBusy = false; Raise(nameof(NotDiagBusy), nameof(DiagRunning), nameof(DiagProgressText));
    });

    // ---------- «Проверить соединение»: the path test of the whole connection (owner order 2026-11-29; the port of the Python 0.8.143 and Android 0.6.78 module) ----------
    // By a button ONE selected server; all saved servers only on the explicit tick, one at a time with a 10-20 s pause; the same button stops the pass. The real client step is the stock naive.exe with DUMMY credentials.
    PathTestService? _pathTest; JobObject? _pathJob; CancellationTokenSource? _pathCts; bool _pathNames, _pathAll, _pathRunning; int _pathDone, _pathTotal;
    PathTestService PathTestSvc => _pathTest ??= new(Path.Combine(_paths.DataDirectory, "path-test"), File.Exists(Path.Combine(_paths.CoreDirectory, "naive.exe")) ? Path.Combine(_paths.CoreDirectory, "naive.exe") : null, Version, _pinger.Gate, _pathJob ??= new JobObject(),
        () => State == ConnState.On, PathTestService.DetectNetworkType);
    /// The owner's tick for THIS run: real server names in the log instead of the masks.
    public bool PathTestNames { get => _pathNames; set => Set(ref _pathNames, value); }
    /// The owner's tick: all saved servers (one at a time, with pauses) instead of the one selected.
    public bool PathTestAll { get => _pathAll; set => Set(ref _pathAll, value); }
    public bool PathTestIdle => !_pathRunning;
    public string PathTestButtonText => !_pathRunning ? "Проверить соединение" : _pathTotal > 0 ? $"Остановить · {_pathDone} из {_pathTotal}" : "Остановить проверку";
    public Cmd PathTestCmd => Cmd.Async(async () =>
    {
        if (_pathRunning) { _pathCts?.Cancel(); return; }   // a pass with pauses is long: the same button stops it
        _pathRunning = true; _pathDone = 0; _pathTotal = 0; Raise(nameof(PathTestIdle), nameof(PathTestButtonText)); var cts = _pathCts = new CancellationTokenSource();
        try
        {
            var stored = _lib.State; var names = PathTestNames; var all = PathTestAll;
            if (State == ConnState.On) ShowToast("VPN включён: для чистого замера сети выключите его. Проверка идёт, но её запросы могли пройти через VPN");
            var result = await PathTestSvc.RunAsync(stored.Servers, stored.SelectedServerId, names, all, (done, total) => _post(() => { _pathDone = done; _pathTotal = total; Raise(nameof(PathTestButtonText)); }), cts.Token);
            Log("INFO", "путь", $"Проверка соединения {(result.Cancelled ? "остановлена" : "завершена")}: {string.Join(", ", result.Verdicts.Select(v => v.Target.Control ? "контрольный адрес " + v.Verdict.Ident() : v.Verdict.Ident()))}");
            CopyRequested?.Invoke(result.TextPath); RevealInFolder(result.TextPath);
            if (Dialogs is not null)
            {
                var rows = result.Verdicts.Select(v => new KV((v.Target.Control ? "Контрольный адрес" : names ? v.Target.Host : "Сервер " + v.Target.Ref), PathVerdictRu(v))).ToList();
                var groups = new List<DetailsGroup> { new("Итог по каждому адресу", rows) };
                if (result.Cancelled) groups.Add(new DetailsGroup("Проверка остановлена", new[] { new KV("Что в журнале", "только то, что успели измерить до остановки") }));
                groups.Add(new DetailsGroup("Журнал", new[] { new KV("Файл", result.TextPath), new KV("Как передать", "кнопка ниже копирует весь журнал; он же лежит в архиве «Сохранить диагностику»") }));
                await Dialogs.Details(new DetailsVM("Проверка соединения", groups, "Копировать весь журнал", result.Text));
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { ShowToast("Не удалось выполнить проверку: " + e.Message); Log("WARN", "путь", "Проверка соединения не выполнена: " + e.GetType().Name); }
        finally { _pathRunning = false; _pathCts = null; cts.Dispose(); Raise(nameof(PathTestIdle), nameof(PathTestButtonText)); }
    });
    static string PathVerdictRu(PathHostVerdict v)
    {
        string ratio = v.RealAnswered >= 0 ? $" · клиент ответил {v.RealAnswered} из {v.RealTotal}" : v.PlatformTotal > 0 ? $" · платформенная проверка {v.PlatformAnswered} из {v.PlatformTotal}" : "";
        return v.Verdict switch
        {
            PathVerdict.Ok => "всё доходит" + ratio, PathVerdict.DnsFailed => "имя не находится в DNS", PathVerdict.TcpBlocked => "соединение с сервером не открывается",
            PathVerdict.SilentAfterTcp => "соединение открывается, но сервер молчит на рукопожатие" + ratio, PathVerdict.ResetAfterTcp => "рукопожатие обрывается" + ratio,
            PathVerdict.Intermittent => "отвечает лишь часть попыток (перегрузка или нестабильный путь)" + ratio, PathVerdict.FingerprintDependent => "ответ зависит от вида запроса" + ratio,
            PathVerdict.ControlAlsoFails => "не отвечает и контрольный адрес: проблема в вашей сети, не в сервере", _ => "шаг настоящего клиента не выполнялся (не naive-сервер или клиент не запустился)",
        };
    }

    // ---------- chart, peaks, launches ----------
    int _range = 1; bool _showDown = true, _showUp = true, _chartOpen;
    public string[] ChartRangeNames { get; } = { "1 минута", "5 минут", "15 минут", "1 час" };
    public int ChartRange { get => _range; set { if (Set(ref _range, value)) Raise(nameof(RangeSeconds), nameof(AvgDownText), nameof(AvgUpText)); } }
    public int RangeSeconds => _range switch { 0 => 60, 1 => 300, 2 => 900, _ => 3600 };
    public bool ShowDown { get => _showDown; set => Set(ref _showDown, value); } public bool ShowUp { get => _showUp; set => Set(ref _showUp, value); }
    public bool ChartOpen { get => _chartOpen; private set => Set(ref _chartOpen, value); }
    public Cmd OpenChartCmd => new(() => ChartOpen = true); public Cmd CloseChartCmd => new(() => ChartOpen = false);
    void RaiseStats() => RaiseChanged(nameof(PeakDownLine), nameof(PeakUpLine), nameof(PeakDownSub), nameof(PeakUpSub), nameof(SessionDownText), nameof(SessionUpText), nameof(LaunchesLine), nameof(PeakDownText), nameof(PeakUpText), nameof(PeakDownWhen), nameof(PeakUpWhen), nameof(AvgDownText), nameof(AvgUpText), nameof(SessionText), nameof(SessionPeakText), nameof(LaunchesText), nameof(LaunchesSince), nameof(TotalText));
    public string PeakDownSub => $"{SpeedUnitText} · {Stats.PeakDownWhen}"; public string PeakUpSub => $"{SpeedUnitText} · {Stats.PeakUpWhen}";
    public string SessionDownText => $"↓ {TrafficStats.Bytes(Stats.SessionDownMb)}"; public string SessionUpText => $"↑ {TrafficStats.Bytes(Stats.SessionUpMb)}";
    public string PeakDownLine => $"Пик {Speed(Stats.PeakDown)} · {Stats.PeakDownWhen}"; public string PeakUpLine => $"Пик {Speed(Stats.PeakUp)} · {Stats.PeakUpWhen}";
    public string LaunchesLine => $"Запусков приложения: {Stats.Launches} · с {Stats.FirstLaunch:dd.MM.yyyy}";
    public string PeakDownText => Speed(Stats.PeakDown); public string PeakUpText => Speed(Stats.PeakUp); public string PeakDownWhen => Stats.PeakDownWhen; public string PeakUpWhen => Stats.PeakUpWhen;
    public string AvgDownText => Speed(Stats.Average(RangeSeconds).down); public string AvgUpText => Speed(Stats.Average(RangeSeconds).up);
    public string SessionText => $"↓ {TrafficStats.Bytes(Stats.SessionDownMb)}  ↑ {TrafficStats.Bytes(Stats.SessionUpMb)}"; public string SessionPeakText => $"Пик сеанса: ↓ {Speed(Stats.SessionPeakDown)}  ↑ {Speed(Stats.SessionPeakUp)}";
    public string LaunchesText => Stats.Launches.ToString(); public string LaunchesSince => $"с {Stats.FirstLaunch:dd.MM.yyyy}"; public string TotalText => $"↓ {TrafficStats.Bytes(Stats.TotalDownMb)}  ↑ {TrafficStats.Bytes(Stats.TotalUpMb)}";
    public double DownValue => _down; public double UpValue => _up;

    // ---------- servers ----------
    public List<ServerItem> All { get; }
    readonly HashSet<string> _collapsed = new();
    /// Writes the collapsed groups to the settings (the file is saved a moment later, once): the paths are made of the group values, so they stay the same after a refresh and a restart. At most 500 are kept.
    void SaveCollapsed() { Cfg.CollapsedGroups = _collapsed.OrderBy(p => p, StringComparer.Ordinal).Take(500).ToList(); SaveSettings(); }
    string _search = ""; int _protoFilter; bool _favOnly; string _srcFilter = "", _countryFilter = "", _coreFilter = "", _statusFilter = ""; ServerItem? _sel; ServerRow? _selRow;
    string _count = "";
    /// One collection for the life of the page: a rebuild applies only the inserts, moves and removals (see `Rebuild`), so the table keeps its rows, selection and scroll position.
    public BulkRows Rows { get; } = new();
    readonly Dictionary<ServerItem, ServerRow> _serverRows = new(); readonly Dictionary<string, ServerRow> _headerRows = new();
    // ---- folders view ----
    readonly List<string> _trail = new();   // the paths of the folders that are open, outermost first
    public ObservableCollection<GroupCard> Cards { get; } = new(); public ObservableCollection<Crumb> Crumbs { get; } = new(); public bool HasCards => Cards.Count > 0;
    public Cmd OpenGroupCmd => new(p => { if (p is GroupCard c) { _trail.Add(c.Path); Rebuild(); } });
    /// A click on a crumb goes back to that folder («Все серверы» = the top).
    public Cmd GoCrumbCmd => new(p => { if (p is Crumb c) { int at = c.Path.Length == 0 ? -1 : _trail.IndexOf(c.Path); _trail.RemoveRange(at + 1, _trail.Count - at - 1); Rebuild(); } });
    public Cmd UpCmd => new(() => { if (_trail.Count > 0) { _trail.RemoveAt(_trail.Count - 1); Rebuild(); } });
    /// A folder is open (Esc and the back button close it first).
    public bool InFolder => Cfg.IsPages && _trail.Count > 0;
    public bool GoUp() { if (!InFolder) return false; _trail.RemoveAt(_trail.Count - 1); Rebuild(); return true; }
    // ---- the filters that are on, as chips above the list ----
    public ObservableCollection<FilterChip> Chips { get; } = new(); public bool HasChips => Chips.Count > 0;
    void RefreshChips()
    {
        var now = new List<(string Text, Action Clear)>();
        if (_countryFilter.Length > 0) now.Add(("Страна: " + CountryNames.Title(_countryFilter), () => CountryFilter = ""));
        if (_srcFilter.Length > 0) now.Add(("Подписка: " + _srcFilter, () => SourceFilter = ""));
        if (_coreFilter.Length > 0) now.Add(("Ядро: " + _coreFilter, () => CoreFilter = ""));
        if (_statusFilter.Length > 0) now.Add(("Состояние: " + _statusFilter switch { "alive" => "отвечают", "dead" => "не отвечают", _ => "не проверялись" }, () => StatusFilter = ""));
        if (_protoFilter != 0) now.Add(("Протокол: " + ProtoNames[_protoFilter], () => ProtoFilter = 0));
        if (_favOnly) now.Add(("Только избранные", () => FavOnly = false));
        if (_search.Length > 0) now.Add(("Поиск: " + _search, () => Search = ""));
        if (Chips.Select(c => c.Text).SequenceEqual(now.Select(n => n.Text))) return;
        Chips.Clear(); foreach (var (text, clear) in now) Chips.Add(new FilterChip(text, new Cmd(clear))); Raise(nameof(HasChips));
    }
    public string CountText { get => _count; private set => Set(ref _count, value); }
    public string Search { get => _search; set { if (Set(ref _search, value)) Rebuild(); } }
    public int ProtoFilter { get => _protoFilter; set { if (Set(ref _protoFilter, value)) Rebuild(); } }
    /// A click on a column header: the list is sorted by that column alone (a second click turns it around); with Ctrl held the column joins the keys instead (`SortKey.Click`).
    public Cmd SortCmd => new(p =>
    {
        var column = (p as string ?? "ping") switch { "group" => "source", "proto" => "protocol", var c => c };
        Cfg.SortBy = SortKey.Join(SortKey.Click(SortKey.Parse(Cfg.SortBy), column, CtrlDown()));
    });
    /// Whether Ctrl is held at the moment of a header click; the window fills it (the view model knows no keyboard).
    public Func<bool> CtrlDown { get; set; } = () => false;
    string Mark(string column) { var keys = SortKey.Parse(Cfg.SortBy); int i = keys.ToList().FindIndex(k => k.Column == column); if (i < 0) return ""; return (keys[i].Descending ? "▼" : "▲") + (i == 0 ? "" : "\u2002" + (i + 1)); }   // an en space before the sort level: the triangle glyph comes from a symbol font whose ink is wider than its advance, a digit right after it overlapped the arrow
    public string MarkName => Mark("name"); public string MarkGroup => Mark("source"); public string MarkProto => Mark("protocol"); public string MarkCore => Mark("core"); public string MarkCountry => Mark("country"); public string MarkPing => Mark("ping"); public string MarkSpeed => Mark("speed");
    void RaiseMarks() => RaiseChanged(nameof(MarkName), nameof(MarkGroup), nameof(MarkProto), nameof(MarkCore), nameof(MarkCountry), nameof(MarkPing), nameof(MarkSpeed));
    // ---- the other filters of the list (every one optional; "" = any) ----
    public string SourceFilter { get => _srcFilter; set { if (Set(ref _srcFilter, value ?? "")) { Rebuild(); Raise(nameof(HasFilter)); } } }
    public string CountryFilter { get => _countryFilter; set { if (Set(ref _countryFilter, value ?? "")) { Rebuild(); Raise(nameof(HasFilter)); } } }
    public string CoreFilter { get => _coreFilter; set { if (Set(ref _coreFilter, value ?? "")) { Rebuild(); Raise(nameof(HasFilter)); } } }
    /// "" any, "alive" answered the last ping, "dead" timed out, "unknown" never measured.
    public string StatusFilter { get => _statusFilter; set { if (Set(ref _statusFilter, value ?? "")) { Rebuild(); Raise(nameof(HasFilter)); } } }
    public bool HasFilter => _srcFilter.Length + _countryFilter.Length + _coreFilter.Length + _statusFilter.Length > 0 || _favOnly || _protoFilter != 0 || _search.Length > 0;
    public Cmd ClearFiltersCmd => new(() => { _srcFilter = _countryFilter = _coreFilter = _statusFilter = ""; _search = ""; _protoFilter = 0; _favOnly = false; Raise(nameof(SourceFilter), nameof(CountryFilter), nameof(CoreFilter), nameof(StatusFilter), nameof(Search), nameof(ProtoFilter), nameof(FavOnly), nameof(HasFilter)); Rebuild(); });
    /// The values the filters offer, read from the list as it is.
    public IReadOnlyList<string> SourceOptions { get; private set; } = Array.Empty<string>(); public IReadOnlyList<string> CountryOptions { get; private set; } = Array.Empty<string>(); public IReadOnlyList<string> CoreOptions { get; private set; } = Array.Empty<string>();
    void RefreshFilterOptions() { SourceOptions = All.Select(x => x.Group).Distinct().OrderBy(x => x).ToList(); CountryOptions = All.Select(x => x.Country).Where(x => x.Length > 0).Distinct().OrderBy(x => x).ToList(); CoreOptions = All.Select(x => x.Core).Where(x => x.Length > 0).Distinct().OrderBy(x => x).ToList(); Raise(nameof(SourceOptions), nameof(CountryOptions), nameof(CoreOptions)); }
    public bool FavOnly { get => _favOnly; set { if (Set(ref _favOnly, value)) { Rebuild(); Raise(nameof(HasFilter)); } } }
    public string[] ProtoNames => ProtocolFilter.Names;
    public string[] SortNames { get; } = { "По пингу", "По имени", "По провайдеру" };
        public ServerItem? Selected { get => _sel; private set { if (Set(ref _sel, value)) Raise(nameof(HasSelected), nameof(NoSelected), nameof(SelectedDetails)); } }
    public bool HasSelected => _sel != null; public bool NoSelected => _sel == null; public IReadOnlyList<KV> SelectedDetails => _sel?.Details ?? Array.Empty<KV>();
    public ServerRow? SelectedRow { get => _selRow; set { if (Set(ref _selRow, value)) Selected = value?.Server; } }
    ServerFacts FactsOf(ServerItem s) => new(s.Name, s.Group, s.Country.Length > 0 ? s.Country : "—", s.Proto, s.Core, s.ProviderServer, s.Address, s.Favorite, s.Ping, s.Speed);
    GroupNode<ServerItem>? _lastRoot;
    bool ProtoMatch(ServerItem s) => ProtocolFilter.Matches(_protoFilter, s.Proto);
    public void Rebuild()
    {
        var facts = All.ToDictionary(x => x, FactsOf); var filter = new ServerFilter(Text: _search, Source: _srcFilter, Country: _countryFilter, Core: _coreFilter, FavoritesOnly: _favOnly, Status: _statusFilter);
        var list = ServerSort.Sort(All.Where(s => ProtoMatch(s) && filter.Matches(facts[s])), s => facts[s], SortKey.Parse(Cfg.SortBy)).ToList(); var rows = new List<ServerRow>(list.Count + 16);
        var usedServers = new Dictionary<ServerItem, ServerRow>(); var usedHeaders = new Dictionary<string, ServerRow>();
        ServerRow RowOf(ServerItem x, int depth) { if (!_serverRows.TryGetValue(x, out var r)) r = new ServerRow { Server = x }; r.Depth = depth; usedServers[x] = r; return r; }
        ServerRow HeaderOf(string path, string title, int count, bool expanded, int depth, Action toggle) { if (!_headerRows.TryGetValue(path, out var h)) h = new ServerRow { IsHeader = true }; h.Title = title.Length > 0 ? title : "Без значения"; h.Count = count; h.Expanded = expanded; h.Depth = depth; h.ToggleCmd = new Cmd(toggle); usedHeaders[path] = h; return h; }
        // the connected server stays in its own place of the list with the green tint and the dot (owner 2026-11-29: a separate «Подключено» folder was a duplicate of that and did not go away)
        // the groups: the levels the user chose, in their order; a collapsed group keeps its header only
        var root = ServerGrouping.Build(list, GroupLevels.Parse(Cfg.GroupBy), Cfg.GroupSmart, (s, l) => facts[s].Value(l)); _lastRoot = root;
        if (Cfg.IsPages)
        {
            // folders: the rows are the servers of the folder that is open, the cards are its sub-folders; a folder that no longer exists (a filter removed it) closes
            var node = root; var crumbs = new List<Crumb> { new("Все серверы", "", false) };
            for (int t = 0; t < _trail.Count; t++) { var next = node.Children.FirstOrDefault(c => c.Path == _trail[t]); if (next is null) { if (All.Count > 0) _trail.RemoveRange(t, _trail.Count - t); break; } node = next; crumbs.Add(new(next.Level == GroupLevel.Country ? CountryNames.Title(next.Value == "—" ? "" : next.Value) : next.Value.Length > 0 ? next.Value : "Без значения", next.Path, false)); }
            crumbs[^1] = crumbs[^1] with { IsLast = true };
            Cfg.OpenFolder = string.Join("\n", _trail);
            string Title(GroupNode<ServerItem> n) => n.Level == GroupLevel.Country ? CountryNames.Title(n.Value == "—" ? "" : n.Value) : n.Value.Length > 0 ? n.Value : "Без значения";
            IEnumerable<ServerItem> Leaves(GroupNode<ServerItem> n) => n.Items.Concat(n.Children.SelectMany(Leaves));
            var cards = node.Children.Select(c =>
            {
                var all = Leaves(c).ToList(); var alive = all.Where(x => x.Ping is > 0 and < 9999).ToList();
                var summary = alive.Count == 0 ? "ещё не проверялись" : $"отвечают {alive.Count} из {all.Count} · лучший {alive.Min(x => x.Ping)} мс";
                return new GroupCard { Path = c.Path, Title = Title(c), Count = c.Count, LevelTitle = GroupLevels.Title(c.Level), FlagCode = c.Level == GroupLevel.Country && c.Value != "—" ? c.Value : "", Summary = summary, HasConnected = all.Any(x => x.IsCurrent) };
            }).ToList();
            Cards.Clear(); foreach (var c in cards) Cards.Add(c); Crumbs.Clear(); foreach (var c in crumbs) Crumbs.Add(c);
            foreach (var item in node.Items) rows.Add(RowOf(item, 0));
            _serverRows.Clear(); foreach (var kv in usedServers) _serverRows[kv.Key] = kv.Value; _headerRows.Clear();
            SyncRows(rows); CountText = $"{node.Count} из {All.Count}" + (node.Children.Count > 0 ? $" · папок: {node.Children.Count}" : ""); if (_sel != null) _selRow = Rows.FirstOrDefault(r => r.Server == _sel); Raise(nameof(SelectedRow), nameof(HasCards)); RefreshTop(); RefreshChips();
            return;
        }
        if (Cards.Count > 0) { Cards.Clear(); Crumbs.Clear(); Raise(nameof(HasCards)); }
        foreach (var (header, item, depth) in ServerGrouping.Flatten(root, _collapsed))
        {
            if (header is not null) { var path = header.Path; rows.Add(HeaderOf(path, header.Level == GroupLevel.Country ? CountryNames.Title(header.Value == "—" ? "" : header.Value) : header.Value, header.Count, !_collapsed.Contains(path), header.Depth, () => { if (!_collapsed.Add(path)) _collapsed.Remove(path); SaveCollapsed(); Rebuild(); })); }
            else rows.Add(RowOf(item!, depth));
        }
        _serverRows.Clear(); foreach (var kv in usedServers) _serverRows[kv.Key] = kv.Value; _headerRows.Clear(); foreach (var kv in usedHeaders) _headerRows[kv.Key] = kv.Value;
        SyncRows(rows); CountText = list.Count == All.Count ? $"{All.Count}" : $"{list.Count} из {All.Count}"; if (_sel != null) _selRow = Rows.FirstOrDefault(r => r.Server == _sel); Raise(nameof(SelectedRow)); RefreshTop(); RefreshChips();
    }
    /// Make `Rows` equal `target` with the fewest changes: rows that stay are left alone (no reload, no flicker), a server that moves is moved, only new rows are inserted.
    void SyncRows(List<ServerRow> target)
    { using var _span = Kvn.Domain.Tracing.Begin("таблица", "SyncRows (обновление таблицы серверов)", detailMs: 15);
        // The few changes of a click (a server moves to the top, a header appears) are applied one by one, so the table keeps its rows, selection and scroll position.
        // A big change (a new sort, other groups, a filter) would send thousands of single notifications to the list control: it gets ONE.
        var ops = new List<(char Kind, int At, int To)>(); var work = new List<ServerRow>(Rows); var keep = new HashSet<ServerRow>(target);
        for (int i = work.Count - 1; i >= 0; i--) if (!keep.Contains(work[i])) { work.RemoveAt(i); ops.Add(('r', i, 0)); if (ops.Count > BulkRows.OneByOneLimit) break; }
        for (int i = 0; i < target.Count && ops.Count <= BulkRows.OneByOneLimit; i++)
        {
            if (i < work.Count && ReferenceEquals(work[i], target[i])) continue;
            int at = -1; for (int j = i + 1; j < work.Count; j++) if (ReferenceEquals(work[j], target[i])) { at = j; break; }
            if (at >= 0) { var row = work[at]; work.RemoveAt(at); work.Insert(i, row); ops.Add(('m', at, i)); } else { work.Insert(i, target[i]); ops.Add(('i', i, 0)); }
        }
        if (ops.Count > BulkRows.OneByOneLimit) { Rows.ReplaceAll(target); return; }
        // `ops` were found on a copy that started like `Rows`: replay them in the same order
        foreach (var (kind, at, to) in ops) { if (kind == 'r') Rows.RemoveAt(at); else if (kind == 'm') Rows.Move(at, to); else Rows.Insert(at, target[at]); }
    }
    public void FocusServer(ServerItem s) { Search = s.Name; SelectedRow = Rows.FirstOrDefault(r => r.Server == s); }
    /// Switch to this server (the tray menu): select its row and connect.
    public Cmd ConnectToCmd => new(p => { if (p is ServerItem s) { SelectedRow = Rows.FirstOrDefault(r => r.Server == s); ConnectSelectedCmd.Execute(null); } });
    /// The two lines at the top of the tray menu.
    public string TrayTitle => State switch { ConnState.On when SilentShown => "Сервер не отвечает", ConnState.On when NoNetworkShown => "Жду сеть…", ConnState.On => "Подключено", ConnState.Connecting when WaitingShown => _waitingServer ? "Восстанавливаю связь…" : "Жду сеть…", ConnState.Connecting => ConnectStageText.Length > 0 ? ConnectStageText + "…" : "Подключение…", ConnState.Stopping => "Отключение…", _ => "Отключено" };
    public string TraySub => CurrentServer is null ? "Сервер не выбран" : CurrentServer.Name + (State == ConnState.On ? "  ·  " + CurrentServer.PingText : "");
    /// The star of a row: toggles the favourite of THAT server (not only of the selected one) and saves it.
    public Cmd ToggleFavoriteCmd => new(p => { if (p is ServerItem s) { s.Favorite = !s.Favorite; _lib.SetFavorite(s.StoredId, s.Favorite); Rebuild(); } });
    public Cmd ConnectSelectedCmd { get; } public Cmd PingSelectedCmd { get; } public Cmd FavoriteCmd { get; } public Cmd DeleteCmd { get; } public Cmd EditCmd { get; }
    public Cmd AddServerCmd { get; } public Cmd CopyLinkCmd { get; } public Cmd ImportCmd { get; } public Cmd ExpandAllCmd { get; } public Cmd CollapseAllCmd { get; }
    public IReadOnlyList<ServerItem> Top { get; private set; } = Array.Empty<ServerItem>();
    void RefreshTop() { Top = All.Where(s => s.Favorite || s.IsCurrent).OrderByDescending(s => s.IsCurrent).ThenBy(s => s.Name).Take(5).ToList(); Raise(nameof(Top)); TellState(); }

    /// The list on screen is always rebuilt from the saved library: one source of truth, nothing kept twice.
    public void SyncFromLibrary()
    {
        var pings = All.ToDictionary(s => s.StoredId, s => s.Ping); var subName = Kvn.Services.Subscriptions.SubscriptionLabels.Unique(_lib.State.Subscriptions.Select(x => (x.Id, x.Name))); string? curId = CurrentServer?.StoredId; var prevCurrent = CurrentServer;
        LogRedactor.Shared.Registry.RegisterServers(_lib.State.Servers.Select(x => (x.Id, x.Server)));   // from now on a server's address is masked in the file journal
        All.Clear(); int n = 0;
        foreach (var st in _lib.State.Servers)
        {
            var item = ServerMapper.From(st, st.SubscriptionId.Length > 0 && subName.TryGetValue(st.SubscriptionId, out var sn) ? sn : st.Group.Length > 0 ? st.Group : "Свои", ++n); item.Ping = st.PingMs; item.PingViaTunnel = st.PingViaTunnel; item.PingLeg = st.PingViaTunnel ? st.PingLegMs : 0; item.ToServer = st.ToServerMs; item.Speed = st.SpeedMbps; if (pings.TryGetValue(st.Id, out var p) && p != 0) item.Ping = p; if (item.Ping >= 9999) item.LastGoodNote = LastGoodNoteOf(st.Id);   // what was measured is remembered with the server, a fresher value of this run wins; a timeout keeps the last real answer in its hover text
            ApplyStability(item); item.Note = LineNote.Of(st, _lib.State.Subscriptions); All.Add(item);
        }
        ApplyLines();
        CurrentServer = curId != null ? All.FirstOrDefault(s => s.StoredId == curId) : (_lib.Selected is { } sel ? All.FirstOrDefault(s => s.StoredId == sel.Id) : null);
        // The list was rebuilt (a subscription refresh gives the servers new ids, or the server left the subscription) while the VPN runs through a server: find it again by what it is,
        // and if it is gone from the list keep showing it as the connected one: the connection is alive, so the app must not claim «no server selected».
        if (CurrentServer is null && prevCurrent is not null && State != ConnState.Off) CurrentServer = All.FirstOrDefault(s => s.Address == prevCurrent.Address && s.Port == prevCurrent.Port && s.Proto == prevCurrent.Proto) ?? prevCurrent;
        ApplyActive(); ApplyMarks(false);
        Columns.FitName(All.Select(x => x.Name)); Columns.FitAll(All);   // the name column is as wide as the usual names of THIS list need
        string? selId = SelectedSub?.Id; Subs.Clear();
        foreach (var sub in _lib.State.Subscriptions) { var item = ServerMapper.From(sub, _lib.State.Servers.Count(x => x.SubscriptionId == sub.Id)); item.Renew = RenewSubscription; item.Check = id => _ = CheckRenewed(id); Subs.Add(item); }
        RaiseEnded();
        SelectedSub = Subs.FirstOrDefault(s => s.Id == selId) ?? Subs.FirstOrDefault();
        Selected = null; _selRow = null; RefreshFilterOptions(); Rebuild();
        Services?.Refresh();   // the Services page names its pinned servers from this list: it was built before the list existed
    }

    // ---------- subscriptions ----------
    public ObservableCollection<SubscriptionItem> Subs { get; } public SubscriptionItem? SelectedSub { get => _selSub; set { if (Set(ref _selSub, value)) Raise(nameof(HasSub)); } } SubscriptionItem? _selSub; public bool HasSub => _selSub != null;
    public Cmd AddSubCmd { get; } public Cmd RemoveSubCmd { get; } public Cmd UpdateAllCmd { get; } public Cmd UpdateSubCmd { get; }
    bool _subBusy; public bool SubBusy { get => _subBusy; private set { Set(ref _subBusy, value); Raise(nameof(SubIdle)); } } public bool SubIdle => !_subBusy;
    /// The HTTP port of the connected tunnel (the second route of a subscription request), 0 when there is none.
    int TunnelProxyPort => _conn.State == LinkState.On ? _conn.HttpPort : 0;
    /// One route on the person's word (owner via vpnbot 2026-12-11: the old app's row menu had «Обновить напрямую / через прокси», the new one only the automatic order). Through the VPN needs a connected
    /// tunnel: without one the person is told, nothing is fetched.
    public Cmd UpdateSubViaVpnCmd => Cmd.Async(() => UpdateSelectedSubBy(FetchMode.Proxy));
    public Cmd UpdateSubDirectCmd => Cmd.Async(() => UpdateSelectedSubBy(FetchMode.Direct));
    async Task UpdateSelectedSubBy(FetchMode mode)
    {
        if (SelectedSub is not { } s) return;
        if (mode == FetchMode.Proxy && TunnelProxyPort == 0) { ShowToast("VPN не подключён: подключитесь, чтобы обновить подписку через VPN"); return; }
        SubBusy = true; try { await UpdateSub(s, mode); SyncFromLibrary(); } finally { SubBusy = false; }
    }
    async Task UpdateSub(SubscriptionItem s, FetchMode mode = FetchMode.Auto)
    {
        s.Status = "Обновляется…";
        try
        {
            if (mode != FetchMode.Auto) Log("INFO", "subs", $"Подписка «{s.Name}»: обновление {(mode == FetchMode.Proxy ? "только через VPN" : "только напрямую")} (выбрано в меню)");
            var r = await _lib.UpdateSubscriptionAsync(s.Id, TunnelProxyPort, mode); s.Status = r.NotModified ? "Не изменилась" : "Обновлено";
            Log("INFO", "subs", r.NotModified ? $"Подписка «{s.Name}»: не изменилась" : $"Подписка «{s.Name}»: {r.Message}, добавлено {r.Added}, обновлено {r.Updated}, убрано {r.Removed}, пропущено {r.Skipped}");
            TellLostRow(r);
            foreach (var w in (r.Warnings ?? Array.Empty<string>()).Take(5)) Log("WARN", "subs", w);
        }
        catch (SubscriptionEndedException e) { s.Status = RenewalWords.Title; Log("WARN", "subs", $"Подписка «{s.Name}»: {e.Message}"); ShowToast(e.Message); }
        catch (SubscriptionFetchException e) { s.Status = "Ошибка"; Log("ERROR", "subs", $"Подписка «{s.Name}»: {e.Message}"); ShowToast(e.Message); }
    }
    /// Screenshot runs only: the card states of the subscriptions page (a plan that ends in two days, a card being updated, one that failed), with the real plans seen on the owner's screen on 2026-11-30.
    public void PreviewSubscriptionCards()
    {
        Subs.Clear();
        Subs.Add(new SubscriptionItem { Id = "p1", Name = "vpnbot-naive", Url = "url.lines.example/…", Nodes = 12, Updated = "30.11 22:56", Traffic = "—", Expires = "бессрочно", SupportUrl = "https://telegram.me/zapretvpns_bot?start=subscription_app", WebPageUrl = "https://lk.zapret.moe" });   // the links of vpnbot's live reply of 2026-12-18
        Subs.Add(new SubscriptionItem { Id = "p2", Name = "Смугли", Url = "m-eecfe96398.netlify.app/…", Nodes = 7, Updated = "29.11 22:20", Traffic = "0 МБ из 3.0 ГБ", HasTraffic = true, TrafficPercent = 0, Expires = "до 02.12.2026", ExpiresNote = "осталось 2 дн.", ExpiresSoon = true });
        Subs.Add(new SubscriptionItem { Id = "p3", Name = "ALL VPN", Url = "allvsub.cc/…", Nodes = 198, Updated = "обновляется", Traffic = "6.4 ГБ из 10.0 ГБ", HasTraffic = true, TrafficPercent = 64, Expires = "до 02.12.2026", ExpiresNote = "осталось 2 дн.", ExpiresSoon = true, Status = "Обновляется…" });
        Subs.Add(new SubscriptionItem { Id = "p4", Name = "Старая подписка", Url = "example.invalid/…", Nodes = 0, Updated = "27.11 19:32", Traffic = "9.8 ГБ из 10.0 ГБ", HasTraffic = true, TrafficPercent = 98, Expires = "до 30.11.2026", ExpiresNote = "заканчивается сегодня", ExpiresSoon = true, Status = "Ошибка" });
        Subs.Add(new SubscriptionItem { Id = "p5", Name = "Zapret VPN", Url = "url.lines.example/…", Nodes = 34, Updated = "25.12 22:56", Traffic = "—", Expires = "до 25.12.2026", ExpiresNote = "срок истёк", ExpiresSoon = true, Status = RenewalWords.Title, Ended = true });
    }

    /// Every subscription is asked at the same time: they are different servers, and one after another a slow or blocked one (up to 30 s) made the whole button wait for it.
    async Task UpdateAllSubs()
    {
        SubBusy = true; var clock = System.Diagnostics.Stopwatch.StartNew();
        try { await Task.WhenAll(Subs.ToList().Select(s => UpdateSub(s))); SyncFromLibrary(); Log("INFO", "subs", $"Все подписки обновлены за {clock.ElapsedMilliseconds} мс"); ShowToast("Подписки обновлены"); } finally { SubBusy = false; }
    }
    static string RouteWords(string route) => route switch { "tunnel" => "через туннель", "bypass" => "в обход блокировки", _ => "напрямую" };

    // ---------- logs ----------
    readonly List<LogLine> _logs = new(); string _logQ = ""; int _logLvl; bool _logPause;
    // The journal can speak hundreds of lines a second (a core that fails in a loop). One collection that grows by the new lines and loses its oldest, flushed four times a second, keeps the window alive: a new list per line made the list rebuild every row each time and froze the app.
    readonly LogLines _visible = new(); readonly List<LogLine> _pendingVisible = new(); System.Threading.Timer? _logTimer;
    const int LogWindow = 300, LogOneByOne = 40;
    public IReadOnlyList<LogLine> LogVisible => _visible;
    public string[] LevelNames { get; } = { "Все уровни", "INFO и выше", "WARN и выше", "Только ERROR" };
    public int LogLevel { get => _logLvl; set { if (Set(ref _logLvl, value)) RefreshLogs(); } } public string LogQuery { get => _logQ; set { if (Set(ref _logQ, value)) RefreshLogs(); } }
    public bool LogPaused { get => _logPause; set { if (Set(ref _logPause, value) && !value) RefreshLogs(); } }
    public Cmd ClearLogCmd { get; } public Cmd SaveLogCmd { get; } public Cmd SaveDiagnosticsCmd { get; }
    public void Log(string level, string src, string text)
    {
        var line = new LogLine { Time = DateTime.Now.ToString("HH:mm:ss"), Level = level, Source = src, Text = text }; _logs.Add(line); AddRecent(line); if (_logs.Count > 600) _logs.RemoveRange(0, 100);
        if (!_logPause && Passes(line)) _pendingVisible.Add(line);
        if (_persist) { Journal.Enqueue(DateTime.Now, line); NoteLiveLine(DateTime.Now, level, src, text); }
        _logWork = 1; _logTimer ??= new System.Threading.Timer(_ => PostFlushIfWork(), null, 250, 250);
    }

    /// The flush is posted to the window only when something waits (a line, a traced line, a dashboard event, the file queue): it used to post four times a second forever, also while the window was hidden.
    int _logWork;
    void PostFlushIfWork() { if (Volatile.Read(ref _logWork) == 0 && _traceQueue.IsEmpty && _recentIn.IsEmpty && !(_persist && Journal.Pending)) return; _post(FlushLogs); }

    bool Passes(LogLine l) { int min = _logLvl switch { 1 => 1, 2 => 2, 3 => 3, _ => 0 }; return Rank(l.Level) >= min && (_logQ.Length == 0 || l.Text.Contains(_logQ, StringComparison.OrdinalIgnoreCase) || l.Source.Contains(_logQ, StringComparison.OrdinalIgnoreCase)); }

    /// On the window thread, four times a second: the new lines go to the list, the list keeps the last `LogWindow`, and the lines wait in the file queue for the writer.
    readonly System.Collections.Concurrent.ConcurrentQueue<LogLine> _traceQueue = new();
    /// Measurement runs only (tools/win10_biglist.ps1): one flush of the journal queue, timed.
    public void FlushLogsNow() => FlushLogs();
    void FlushLogs()
    {
        Interlocked.Exchange(ref _logWork, 0);
        FlushFile();
        ShowProblems();
        DrainRecent();
        while (_traceQueue.TryDequeue(out var traced)) { _logs.Add(traced); AddRecent(traced); if (!_logPause && Passes(traced)) _pendingVisible.Add(traced); }
        if (_logs.Count > 600) _logs.RemoveRange(0, 100);
        if (_pendingVisible.Count == 0) return;
        var batch = _pendingVisible.ToList(); _pendingVisible.Clear();
        // a big batch (a burst of core output) replaces the list in one change instead of one per added and per dropped line
        if (batch.Count > LogOneByOne) { _visible.ReplaceAll(_visible.Concat(batch).TakeLast(LogWindow).ToList()); return; }
        foreach (var l in batch) _visible.Add(l);
        while (_visible.Count > LogWindow) _visible.RemoveAt(0);
    }

    /// The journal also goes to `logs\app.log` (two files of up to 2 MB), so a problem can be examined after the window is gone. Core output is already redacted. Lines wait in a queue and are written in batches by `FlushFile` on a thread-pool thread:
    /// the redaction and the file work of every line used to run on the window thread.
    JournalWriter? _journal;
    JournalWriter Journal => _journal ??= new JournalWriter(_paths.LogDirectory, text => LogRedactor.Shared.Registry.Redact(text));
    void FlushFile() { if (_persist && Journal.Pending) _ = Journal.Flush(); }   // starts the write and goes on: the window thread never waits for the disk
    readonly DiagnosticsExport _diag = new(LogRedactor.Shared);

    /// The archive for support (`diagnostics-<time>.zip` in the logs folder): the redacted state, the journal, the install/start logs. Secrets and server addresses never enter it.
    string ExportDiagnostics()
    {
        var stored = _lib.State;
        var state = new System.Text.Json.Nodes.JsonObject
        {
            ["schema"] = 1, ["settings"] = JsonSerializer.SerializeToNode(Cfg), ["selected_server_id"] = stored.SelectedServerId,
            ["subscriptions"] = JsonSerializer.SerializeToNode(stored.Subscriptions),
            ["servers"] = new System.Text.Json.Nodes.JsonArray(stored.Servers.Select(x => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = x.Id, ["name"] = x.Name, ["scheme"] = x.Scheme, ["server"] = x.Server, ["port"] = x.Port, ["group"] = x.Group, ["subscription_id"] = x.SubscriptionId, ["favorite"] = x.Favorite, ["link"] = x.Link,
                ["outbound"] = System.Text.Json.Nodes.JsonNode.Parse(x.OutboundJson),
            }).ToArray()),
        };
        var runtime = new System.Text.Json.Nodes.JsonObject { ["schema"] = 1, ["connected"] = State == ConnState.On, ["state"] = State.ToString(), ["tun"] = Cfg.Tun, ["servers"] = stored.Servers.Count };
        Directory.CreateDirectory(_paths.LogDirectory);
        var zip = Path.Combine(_paths.LogDirectory, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        var lines = _logs.Select(l => $"{l.Time} {l.Level,-5} {l.Source,-6} {l.Text}").ToList();
        _diag.Write(zip, state, stored.Servers.Select(x => (x.Id, x.Server)), lines, JournalNode(), runtime, Version);
        _diag.AppendSupportFiles(zip, _paths.LogDirectory, Version);
        _diag.AppendFiles(zip, PathTestSvc.LastEntries());   // the last «Проверить соединение» log rides in the archive
        return zip;
    }
    /// The journal of core errors as `runtime_errors.json` has it in the Python archive: one object per record, the failure's fields in snake case, then the times and the count.
    System.Text.Json.Nodes.JsonArray JournalNode() => new(_conn.ErrorJournal.Snapshot().Select(r => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
    {
        ["failure"] = new System.Text.Json.Nodes.JsonObject { ["component"] = r.Failure.Component, ["stage"] = r.Failure.Stage, ["message"] = r.Failure.Message, ["code"] = r.Failure.Code, ["action"] = r.Failure.Action, ["session_generation"] = r.Failure.SessionGeneration, ["target_generation"] = r.Failure.TargetGeneration, ["target_id"] = r.Failure.TargetId },
        ["first_seen"] = r.FirstSeen, ["last_seen"] = r.LastSeen, ["occurrences"] = r.Occurrences,
    }).ToArray());
    static int Rank(string l) => l switch { "ERROR" => 3, "WARN" => 2, "INFO" => 1, _ => 0 };
    // The list is NOT starved while its page is closed (measured 2026-12-07 on win10: lines into a detached list cost 11 ms per 120, and a catch-up on opening is a Reset that rebuilds every row:
    // opening went from 75 to 172 ms). A filter change replaces it in one change.
    void RefreshLogs() { _pendingVisible.Clear(); _visible.ReplaceAll(_logs.Where(Passes).TakeLast(LogWindow).ToList()); }
    /// «Последние события» of the dashboard: the last few things a person cares about (connected, disconnected, errors, subscription and update news), newest first, kept live. The measuring lines of the journal (start timeline, stages with milliseconds,
    /// freezes, the per-minute summary, the core's own output) belong to the Журнал page, not here.
    public ObservableCollection<LogLine> Recent { get; } = new(); public bool NoRecent => Recent.Count == 0;
    static readonly HashSet<string> TechnicalSources = new(StringComparer.Ordinal) { "perf", "запуск", "подключение", "пинг", "окно", "команда", "ui", "таблица", "картинка", "подписки", "путь", "sing-box", "naive", "xray", "hysteria", "amnezia", "winws2", "youtube", "core-error", "share", "report" };
    void AddRecent(LogLine line)
    {
        if (TechnicalSources.Contains(line.Source) || line.Level == "DEBUG" || line.Source.StartsWith("naive-", StringComparison.Ordinal) || line.Source.Contains("-slot-", StringComparison.Ordinal)) return;   // every helper of a core is the core's own output too
        if (line.Source == "core" && (line.Text.StartsWith("Подключаюсь к серверу", StringComparison.Ordinal) || line.Text.StartsWith("sing-box запущен", StringComparison.Ordinal) || line.Text.EndsWith(" запущен", StringComparison.Ordinal) || line.Text.StartsWith("соединение поднято", StringComparison.Ordinal) || line.Text.StartsWith("К серверу по", StringComparison.Ordinal) || line.Text.StartsWith("стоп:", StringComparison.Ordinal))) return;
        _recentIn.Enqueue(line);   // the bound list is changed in ONE place, on the window thread (the owner's PC reported `ArgumentException` in `AddRecent` for versions 0.9.0.34, .35 and .36: the list was changed from a nested notification and from other threads)
    }
    readonly System.Collections.Concurrent.ConcurrentQueue<LogLine> _recentIn = new();
    /// Applies the lines that arrived since the last flush to the five shown (newest first), once, never from inside a change notification of the same list.
    bool _recentBusy;
    void DrainRecent()
    {
        if (_recentBusy || _recentIn.IsEmpty) return; _recentBusy = true;
        try
        {
            var arrived = new List<LogLine>(); while (_recentIn.TryDequeue(out var l)) arrived.Add(l);
            var next = arrived.AsEnumerable().Reverse().Concat(Recent).Take(5).ToList(); if (next.SequenceEqual(Recent)) return;
            for (int i = 0; i < next.Count; i++) { if (i < Recent.Count) { if (!ReferenceEquals(Recent[i], next[i])) Recent[i] = next[i]; } else Recent.Add(next[i]); }
            while (Recent.Count > next.Count) Recent.RemoveAt(Recent.Count - 1);
            Raise(nameof(NoRecent));
        }
        finally { _recentBusy = false; }
    }

    // ---------- about ----------
    public ObservableCollection<CoreInfo> Cores { get; } public CoreInfo? SelectedCore { get => _selCore; set => Set(ref _selCore, value); } CoreInfo? _selCore;
    public Cmd ResetCmd { get; }
    public string VersionLine => $"Версия {Version} · Windows x64";
}
