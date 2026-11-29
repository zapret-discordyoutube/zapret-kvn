using Kvn.Services.Sharing;
using Kvn.Services.Updates;
namespace Kvn.Core;

/// The page «Обновления»: check the signed release feed, show what is new and install it. A copy laid out like a package updates by FILES (only what changed is downloaded, the launcher swaps the folders, a build that does not start is rolled back: docs/design/updater.md);
/// any other copy, or a release where nearly everything changed, updates by the installer. Only shows and sequences: every decision is in `UpdateClient`, `UpdatePlan`, `PackFetcher`, `AppSwap`.
public sealed class UpdateVM : Obs
{
    readonly Kvn.Services.SubscriptionHttp _bypass = new(UpdateSettings.InstalledVersion());
    readonly string _installDir, _dataDir; readonly FileUpdater _files; readonly Func<string, IReadOnlyList<Neighbour>> _neighbours; UpdatePlan? _plan; string _planLine = ""; readonly Action<string> _toast, _log; readonly Action<Action> _post; readonly Action _exit; UpdateOffer? _offer; string _status = "Проверка ещё не запускалась"; string _notes = ""; double _progress; bool _busy;
    public UpdateVM(string installDir, string dataDir, Func<string, IReadOnlyList<Neighbour>> neighbours, Action<string> toast, Action<string> log, Action<Action> post, Action exit) { _installDir = installDir; _dataDir = dataDir; _files = new FileUpdater(installDir, dataDir); _neighbours = neighbours; _toast = toast; _log = log; _post = post; _exit = exit; CheckCmd = Cmd.Async(CheckAsync, e => Fail(e)); InstallCmd = Cmd.Async(InstallAsync, e => Fail(e)); }
    public string CurrentVersion => UpdateSettings.InstalledVersion();
    public string Status { get => _status; private set { if (Set(ref _status, value)) RaiseState(); } } public string Notes { get => _notes; private set { if (Set(ref _notes, value)) Raise(nameof(HasNotes)); } } public bool HasNotes => _notes.Length > 0;
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) Raise(nameof(ProgressPercent), nameof(ProgressText)); } } public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Raise(nameof(Idle)); RaiseState(); } } } public bool Idle => !_busy;
    public bool HasOffer => _offer is not null;
    /// The state of the page for the big icon and its colour: "busy" (checking or downloading: the arrows turn), "offer" (a new version waits), "ok" (up to date), "idle" (not checked yet or failed).
    public string StateKey => _busy ? "busy" : _offer is not null ? "offer" : _status.Contains("последняя", StringComparison.Ordinal) ? "ok" : "idle";
    public string StateGlyph => StateKey switch { "busy" => "\uE895", "offer" => "\uE896", "ok" => "\uE73E", _ => "\uE777" };
    /// A colour name the shared status brush converter knows: blue while working, amber when something waits for the person, green when up to date.
    public string StateColor => StateKey switch { "busy" => "running", "offer" => "warn", "ok" => "ok", _ => "idle" };
    public double ProgressPercent => _progress * 100; public string ProgressText => _busy && _progress > 0 ? $"{_progress * 100:0}%" : "";
    void RaiseState() => Raise(nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(ProgressText), nameof(Face));
    /// How the update will travel: by files (how much instead of how much) or by the installer.
    public string PlanLine { get => _planLine; private set => Set(ref _planLine, value); }
    public FileUpdater Files => _files;
    public Cmd CheckCmd { get; } public Cmd InstallCmd { get; }

    void Fail(Exception e)
    {
        Busy = false; var text = e switch { ManifestException m when m.Code == "nosig" => "В этом выпуске нет подписанного списка: он не предлагается как обновление", ManifestException m => "Выпуск не прошёл проверку: " + m.Message, UpdateException u => "Обновление не загружено: " + u.Message, UpdateNetworkException n => n.Message, OperationCanceledException => "Загрузка остановилась: сервер выпусков не отвечает", HttpRequestException h => "Сервер выпусков не отвечает: " + h.Message, _ => "Ошибка обновления: " + e.Message };
        _failed = true; RaiseState(); Status = text; _log(text); if (!_auto) _toast(text);
    }

    Task CheckAsync() => CheckCoreAsync();

    /// The check itself, shared by the button and the automatic run. Returns what it found so a caller never waits on the posted state.
    async Task<(UpdateOffer? Offer, UpdatePlan? Plan)> CheckCoreAsync()
    {
        _failed = false; Busy = true; Status = "Проверяю…"; _offer = null; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(Face)); Notes = "";
        var offer = await FindOfferAsync();
        bool bad = offer is not null && _files.IsBad(offer.Version); if (bad) offer = null;
        UpdatePlan? plan = null; if (offer is not null && _files.Available) plan = await Task.Run(() => _files.Plan(offer.Manifest));
        _post(() =>
        {
            _offer = offer; _plan = plan; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(Face)); Notes = offer?.Notes ?? ""; Busy = false;
            Status = bad ? "Эта версия не запустилась на этом компьютере и откатилась: повторно не предлагается" : offer is null ? "Установлена последняя версия" : $"Доступна версия {offer.Version}";
PlanLine = plan is null ? (offer is null ? "" : "Обновление установщиком целиком") : plan.UseInstaller ? $"Обновление установщиком целиком ({plan.Reason})" : plan.Fetch.Count == 0 ? "Скачивать нечего: нужные файлы уже есть" : $"По файлам: {FormatMb(plan.FetchBytes)} вместо {FormatMb(offer!.Manifest.Installer?.Size ?? plan.PackBytes)}";
        });
        return (offer, plan);
    }

    /// The channel POINTER first (docs/design/update-system-v2.md: no release list, no API limit); the old list reader only while no pointer has been published or no source answers it.
    async Task<UpdateOffer?> FindOfferAsync()
    {
        var state = UpdateState.Load(StatePath); var installed = UpdateSettings.InstalledVersion();
        try
        {
            var check = await NetAsync(TimeSpan.FromSeconds(40), http => new ChannelClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).CheckAsync(UpdateSettings.PointerSources, installed, state.LastIssued, InstallId()));
            foreach (var problem in check.Problems) _log("update: pointer: " + problem);
            if (check.Pointer is { } p && check.Verdict != PointerVerdict.OlderPointer) new UpdateState(p.Issued, p.Version, check.Verdict.ToString()).Save(StatePath);
            if (check.Verdict == PointerVerdict.NotInRollout) _log($"update: {check.Pointer!.Version} is out, but this install is not in its share ({check.Pointer.Rollout} %) yet");
            return ChannelClient.OfferOf(check, UpdateSettings.IsTrustedUrl);
        }
        catch (Exception e) when (e is UpdateNetworkException or HttpRequestException or UpdateException or ManifestException)
        {
            _log("update: no channel pointer (" + e.Message + "); reading the release list instead");
            return await NetAsync(TimeSpan.FromSeconds(40), http => new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).CheckAsync(UpdateSettings.FeedUrl, installed));
        }
    }

    /// Screenshot runs only: shows the given release note (a real one, from a file) as if an update offered it.
    public void PreviewNotes(string markdown) { Notes = markdown; }

    static string FormatMb(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} КБ" : $"{bytes / 1048576.0:0.#} МБ";

    Task InstallAsync() => _offer is { } offer ? InstallCoreAsync(offer, _plan, true) : Task.CompletedTask;

    /// By files: fetch what changed, verify, stage; `restart` also restarts into it now, otherwise the launcher swaps it at the next start of the program. Otherwise the installer.
    async Task InstallCoreAsync(UpdateOffer offer, UpdatePlan? plan, bool restart)
    {
        Busy = true; _failed = false;
        if (plan is { UseInstaller: false } && offer.Signed is { } signed)
        {
            Status = "Скачиваю изменившиеся файлы…"; Progress = 0;
            var near = await Task.Run(() => _neighbours(offer.Version));   // the neighbours that already run the new version
            // A download that makes no progress for 75 s is a dead one (a blocked host looks exactly like that): it is cut and, with a tunnel up, tried again through it.
            await NetAsync(TimeSpan.FromMinutes(10), async http =>
            {
                // `Progress<T>` hands its reports to the UI thread LATER: the last one arrives after the download is over, so the watchdog must never be touched once it is gone
                var stall = new CancellationTokenSource(TimeSpan.FromSeconds(75)); var over = false;
                void Alive() { if (over) return; try { stall.CancelAfter(TimeSpan.FromSeconds(75)); } catch (ObjectDisposedException) { } }
                try { await _files.StageAsync(signed, plan, http, near, new Progress<double>(p => { Alive(); _post(() => Progress = p); }), stall.Token, restart ? "" : Mode() == "login" ? Kvn.Swap.AppSwap.ApplyAtLogin : ""); }
                finally { over = true; stall.Dispose(); }
                return 0;
            });
            _log($"update {offer.Version}: staged by files, {FormatMb(plan.FetchBytes)} downloaded");
            if (restart) { _post(() => { Status = "Новая версия собрана и проверена по подписанному списку, перезапускаю…"; _files.RequestRestart(); _exit(); }); return; }
            _post(() => { _staged = true; _stagedVersion = offer.Version; Busy = false; Progress = 1; Raise(nameof(Staged)); Status = $"Версия {offer.Version} скачана и проверена: применится при следующем запуске"; _toast($"Обновление {offer.Version} скачано, применится при следующем запуске программы"); });
            return;
        }
        Status = "Загружаю установщик…";
        var path = await NetAsync(Timeout.InfiniteTimeSpan, http => new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).DownloadAsync(offer, Path.Combine(Path.GetTempPath(), "kvn-update"), new Progress<double>(p => _post(() => Progress = p))));
        _post(() => { Status = "Установщик проверен по подписанному списку, запускаю обновление…"; UpdateSettings.LaunchInstaller(path, _installDir); _exit(); });
    }

    // ---- automatic updating: a quiet check after the start and every six hours, a file-level update is staged in the background ----
    /// The local HTTP port of the running connection, or 0: a network that blocks the release host directly is reached through the tunnel.
    public Func<int> ProxyPort { get; set; } = () => 0;
    public Func<bool> AutoEnabled { get; set; } = () => true;
    /// `next` | `now` | `login` | `check` (Settings.UpdateMode): when a downloaded update is switched on, or "only look".
    public Func<string> Mode { get; set; } = () => "next";
    string StatePath => Path.Combine(_dataDir, "update-state.json");
    /// The install id the client reports use (it decides the rollout share); a copy without one gets its own, kept in the update state folder.
    string InstallId()
    {
        try { var v = File.ReadAllText(Path.Combine(_dataDir, "client-reports", "install-id")).Trim(); if (v.Length is >= 8 and <= 64) return v; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var own = Path.Combine(_dataDir, "update-install-id");
        try { var v = File.ReadAllText(own).Trim(); if (v.Length >= 8) return v; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var fresh = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(); try { Directory.CreateDirectory(_dataDir); File.WriteAllText(own, fresh); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } return fresh;
    }
    bool _auto, _staged, _failed; string _stagedVersion = ""; Timer? _autoTimer;
    public bool Staged => _staged; public Cmd RestartNowCmd => new(() => { _files.RequestRestart(); _exit(); });
    /// A face for the state of the page: it follows the work, the way a person reacts while waiting.
    public string Face => _failed ? "(╥﹏╥)" : _staged ? "ヽ(´▽`)/" : _busy ? (_progress <= 0 ? "(・_・ )?" : _progress < 0.34 ? "(｀・ω・´)" : _progress < 0.67 ? "ᕕ( ᐛ )ᕗ" : "٩(◕‿◕)۶") : _offer is not null ? "(๑•̀ㅂ•́)و✧" : StateKey == "ok" ? "(｡•̀ᴗ-)✧" : "(・ω・)";

    public void StartAuto() { _autoTimer ??= new Timer(_ => _post(() => { if (AutoEnabled() && !_busy && !_staged) _ = AutoAsync(); }), null, TimeSpan.FromSeconds(60), TimeSpan.FromHours(6)); }

    async Task AutoAsync()
    {
        _auto = true;
        try
        {
            var (offer, plan) = await CheckCoreAsync(); if (offer is null) return;
            var mode = Mode();
            if (mode == "check") _post(() => _toast($"Доступна версия {offer.Version}: откройте «Обновления»"));   // «Только проверять»: nothing is downloaded behind the person's back
            else if (plan is { UseInstaller: false }) await InstallCoreAsync(offer, plan, mode == "now");
            else _post(() => _toast($"Доступна версия {offer.Version}: откройте «Обновления»"));   // a whole installer is not downloaded behind the person's back
        }
        catch (Exception e) { _post(() => { _log("update (background): " + e.GetType().Name + ": " + e.Message + " | " + string.Join(" < ", (e.StackTrace ?? "").Split('\n').Take(6).Select(l => l.Trim()))); Fail(e); }); }
        finally { _auto = false; }
    }

    Task<T> NetAsync<T>(TimeSpan timeout, Func<HttpClient, Task<T>> work) => ReleaseRoutes.RunAsync(timeout, "ZapretKVN-Next/" + CurrentVersion, ProxyPort(), work, _log, _bypass);
}
