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
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) Raise(nameof(ProgressPercent), nameof(ProgressText), nameof(ProgressDetail)); } } public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Raise(nameof(Idle)); RaiseState(); FunnyTick(value); } } } public bool Idle => !_busy;
    public bool HasOffer => _offer is not null;
    /// «Скачать и установить» only while there is something to download: once the update is staged the button is «Перезапустить и обновить».
    public bool ShowInstall => _offer is not null && !_staged;
    /// The state of the page for the big icon and its colour: "busy" (checking or downloading: the arrows turn), "offer" (a new version waits), "ok" (up to date), "idle" (not checked yet or failed).
    public string StateKey => _busy ? "busy" : _offer is not null ? "offer" : _status.Contains("последняя", StringComparison.Ordinal) ? "ok" : "idle";
    public string StateGlyph => StateKey switch { "busy" => "\uE895", "offer" => "\uE896", "ok" => "\uE73E", _ => "\uE777" };
    /// A colour name the shared status brush converter knows: blue while working, amber when something waits for the person, green when up to date.
    public string StateColor => StateKey switch { "busy" => "running", "offer" => "warn", "ok" => "ok", _ => "idle" };
    /// «2,1 МБ из 7,8 МБ» under the percent while files are downloaded by the file-level update.
    public string ProgressDetail => _busy && _progress > 0 && (_plan is { UseInstaller: false } p && p.FetchBytes > 0 || _previewBytes > 0) ? $"{FormatMb((long)((_plan?.FetchBytes ?? _previewBytes) * _progress))} из {FormatMb(_plan?.FetchBytes ?? _previewBytes)}" : "";

    // ---- a light line under the status instead of a face: it follows the state (looking, downloading, checking, done, up to date, offer, failed) and changes every few seconds while the program works ----
    // The voice is that of the project's other app (ZapretGUI «весёлые фразы»): TSPU, the banhammer, RKN-tan and Ban-tan, with no real harm to anybody.
    static readonly Dictionary<string, string[]> Funny = new()
    {
        ["checking"] = new[] {
            "РКН-тян вышла на пост. Мы тихонько стучимся на сервер выпусков", "Ищем новую версию, пока ТСПУ пьёт чай. Надолго ли?", "«Кто тут ходит по ночам?» — РКН-тян. «Просто смотрим обновления», — отвечаем",
            "Бан-тян точит банхаммер, а мы проверяем подпись. У кого острее?", "Спрашиваем у GitHub, не вышло ли чего нового. Не ответит — пойдём в обход, план Б у нас есть", "ТСПУ, мы просто смотрим на номер версии. Честно-честно, без пакетов-обманок",
            "Подпись выпуска проверяем сами: РКН-тян подделки не подписывает, она их только блокирует", "Стучимся в несколько дверей сразу: вдруг РКН-тян закрыла не все", "Бан-тян листает реестр: «Обновления? Не, такого там не было… вроде»",
            "Сервер выпусков закрыт? Идём в обход по имени. Ничего личного, ТСПУ", "Версию ищем, банить никого не планируем. Это у нас в другом отделе", "Спрашиваем интернет про новости. Интернет отвечает: «Смотря у кого»" },
        ["downloading"] = new[] {
            "Качаем только изменившееся. Бан-тян недовольна: банить нечего", "Таскаем байты мимо РКН-тян: она как раз засмотрелась на очередной список", "Каждый файл с подписью, как гражданин с пропуском. Самозванцев — под банхаммер",
            "ТСПУ щурится на пакеты. Пакеты делают вид, что они просто обновление", "Бан-тян: «А что это у вас столько скачивается?» — «Новая версия». — «Ну ладно»", "Файл не сойдётся со списком — вылетит быстрее, чем сайт из реестра. Наоборот почему-то не бывает",
            "РКН-тян считает наши байты. Сбилась на втором. Считает заново", "Тянем кусочки вместо всего архива. Бан-тян просит не дразнить её лимитами", "Пока качается, РКН-тян пишет очередное письмо провайдеру. Мы быстрее",
            "Пакеты идут стройной колонной. ТСПУ пытается их пересчитать и теряется", "«Это не VPN, это обновление», — говорят байты на проходной. Охрана верит", "Тянем файлы, как рыбак: терпеливо и без банхаммера",
            "Остальное уже на месте. Один и тот же файл дважды РКН-тян не поймает", "Пока качается, можно заварить чай. Но РКН-тян успеет заблокировать чайник" },
        ["verifying"] = new[] {
            "Сверяем каждый файл с подписью. РКН-тян сверяет только свой список, у нас точнее", "Финальная проверка: бан-тян ставит печать «годен»", "Собираем папку целиком, чтобы запуск был с первого раза. Не как у ТСПУ с блокировками",
            "Почти готово. Остался последний файл и последняя проверка суммы" },
        ["done"] = new[] {
            "Готово! Бан-тян прячет банхаммер, РКН-тян вздыхает: «Опять обновились»", "Всё скачано и проверено. Осталось перезапуститься, пока РКН-тян не заметила", "Новая версия ждёт на пороге. ТСПУ, посторонись" },
        ["uptodate"] = new[] {
            "Всё свежее. РКН-тян ищет, к чему придраться, и не находит", "Новых версий нет. Бан-тян скучает и полирует банхаммер", "У вас последняя версия. ТСПУ может расслабиться, мы-то точно", "Обновлений нет. РКН-тян зевает, мы тоже" },
        ["offer"] = new[] {
            "Новая версия вышла! Бан-тян недовольна: банить в ней нечего", "Есть обновление. Жмите, пока РКН-тян не придумала закрыть ещё что-нибудь", "Новенькое подъехало. ТСПУ пока не в курсе" },
        ["failed"] = new[] {
            "Сеть закрыта? Подозреваем РКН-тян. Включите VPN, повторим в обход", "Сервер выпусков не отвечает. Банхаммер, видимо, опустился не туда", "ТСПУ сегодня особенно бдит. Попробуйте ещё раз или подключите VPN",
            "Что-то пошло не так, но мы не сдаёмся. Бан-тян сочувственно кивает" },
        ["idle"] = new[] {
            "Пока тихо. РКН-тян спит на посту, самое время проверить обновления", "Нажмите «Проверить». Бан-тян обещает не подглядывать", "Всё спокойно, но мало ли: вдруг вышла новая версия" },
    };
    readonly Random _funnyRng = new(); Timer? _funnyTimer; string _funny = "", _lastFunny = "", _funnyPool = "";
    public string FunnyLine { get => _funny; private set => Set(ref _funny, value); }
    string FunnyPoolNow() => _failed ? "failed" : _staged ? "done" : _busy ? (_progress >= 0.97 ? "verifying" : _progress > 0 ? "downloading" : "checking") : _offer is not null ? "offer" : StateKey == "ok" ? "uptodate" : "idle";
    /// A new line when the state changes (or when `force` says the timer has ticked): never the same line twice in a row.
    void PickFunny(bool force = true)
    {
        var pool = FunnyPoolNow(); if (!force && pool == _funnyPool && _funny.Length > 0) return; _funnyPool = pool; var lines = Funny[pool]; string next;
        do next = lines[_funnyRng.Next(lines.Length)]; while (lines.Length > 1 && next == _lastFunny); _lastFunny = next; FunnyLine = next;
    }
    void FunnyTick(bool on)
    {
        if (on) { PickFunny(); _funnyTimer ??= new Timer(_ => _post(() => { if (_busy) PickFunny(); }), null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4)); }
        else { _funnyTimer?.Dispose(); _funnyTimer = null; PickFunny(false); }
    }

    public double ProgressPercent => _progress * 100; public string ProgressText => _busy && _progress > 0 ? $"{_progress * 100:0}%" : "";
    void RaiseState() { Raise(nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(ProgressText), nameof(ShowInstall), nameof(IconHint)); PickFunny(false); }
    /// How the update will travel: by files (how much instead of how much) or by the installer.
    public string PlanLine { get => _planLine; private set => Set(ref _planLine, value); }
    public FileUpdater Files => _files;
    public Cmd CheckCmd { get; } public Cmd InstallCmd { get; }

    void Fail(Exception e)
    {
        Busy = false; var text = e switch { ManifestException m when m.Code == "nosig" => "В этом выпуске нет подписанного списка: он не предлагается как обновление", ManifestException m => "Выпуск не прошёл проверку: " + m.Message, UpdateException u => "Обновление не загружено: " + u.Message, UpdateNetworkException n => n.Message, UnauthorizedAccessException or IOException => "Не удалось подготовить файлы обновления: их держит запущенная программа или защита Windows. Закройте приложение и откройте снова: оно доустановит обновление при запуске. (" + e.Message + ")", OperationCanceledException => "Загрузка остановилась: сервер выпусков не отвечает", HttpRequestException h => "Сервер выпусков не отвечает: " + h.Message, _ => "Ошибка обновления: " + e.Message };
        _failed = true; RaiseState(); Status = text; _log(text); if (!_auto) _toast(text);
    }

    async Task CheckAsync() { try { await CheckCoreAsync(); } finally { _post(TakeSignal); } }

    /// The check itself, shared by the button and the automatic run. Returns what it found so a caller never waits on the posted state.
    async Task<(UpdateOffer? Offer, UpdatePlan? Plan)> CheckCoreAsync()
    {
        _failed = false; Busy = true; Status = "Проверяю…"; _offer = null; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(ShowInstall)); Notes = "";
        // the search, the signature check of the pointer (Ed25519 on BigInteger: about 200 ms, seen on the window thread in a trace on win10 2026-12-05) and the file plan run on the thread pool; only the result is posted
        var (offer, bad, plan) = await Task.Run(async () =>
        {
            var found = await FindOfferAsync(); bool refused = found is not null && _files.IsBad(found.Version); if (refused) found = null;
            return (found, refused, found is not null && _files.Available ? _files.Plan(found.Manifest) : null);
        });
        _post(() =>
        {
            _offer = offer; _plan = plan; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(ShowInstall)); Notes = offer?.Notes ?? ""; Busy = false;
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
    /// Screenshot runs only: the page as it looks while files are downloaded (`progress` 0 = still looking), with a size for the «МБ из МБ» line.
    long _previewBytes;
    public void PreviewBusy(double progress, long bytes = 7_800_000) { _previewBytes = bytes; _staged = false; Busy = true; Progress = progress; Status = progress <= 0 ? "Проверяю…" : "Скачиваю изменившиеся файлы…"; PickFunny(); }
    public void PreviewStaged() { Busy = false; Progress = 1; _staged = true; Raise(nameof(Staged), nameof(ShowInstall)); PickFunny(false); Status = "Версия 0.9.0.15 скачана и проверена: применится при следующем запуске"; PickFunny(); }

    static string FormatMb(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} КБ" : $"{bytes / 1048576.0:0.#} МБ";

    Task InstallAsync()
    {
        if (_offer is not { } offer) return Task.CompletedTask;
        if (_staged && _stagedVersion == offer.Version) { _files.RequestRestart(); _exit(); return Task.CompletedTask; }   // already downloaded and checked: nothing to stage again, only restart into it
        return InstallNowAsync(offer);
    }
    async Task InstallNowAsync(UpdateOffer offer) { try { await InstallCoreAsync(offer, _plan, true); } finally { _post(TakeSignal); } }

    /// By files: fetch what changed, verify, stage; `restart` also restarts into it now, otherwise the launcher swaps it at the next start of the program. Otherwise the installer.
    bool _installing;
    async Task InstallCoreAsync(UpdateOffer offer, UpdatePlan? plan, bool restart)
    {
        if (_installing) return;   // a second press, or the automatic update while the button's one runs: the running one does the work
        _installing = true; try { await InstallCoreOnceAsync(offer, plan, restart); } finally { _installing = false; }
    }

    async Task InstallCoreOnceAsync(UpdateOffer offer, UpdatePlan? plan, bool restart)
    {
        Busy = true; _failed = false;
        if (plan is { UseInstaller: false } && offer.Signed is { } signed)
        {
            if (_staged) { _staged = false; _stagedVersion = ""; StagedAt = null; Raise(nameof(Staged), nameof(ShowInstall)); }   // a newer version replaces the one that waits: nothing is ready to restart into until it is complete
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
            _post(() => { _staged = true; _stagedVersion = offer.Version; StagedAt = DateTime.UtcNow; Busy = false; Progress = 1; Raise(nameof(Staged), nameof(ShowInstall)); PickFunny(false); Status = $"Версия {offer.Version} скачана и проверена: применится при следующем запуске"; _toast($"Обновление {offer.Version} скачано, применится при следующем запуске программы"); });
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
    /// The big round icon of the page is the one button: it checks, installs the offered version or restarts into the staged one, depending on what the page says now.
    public Cmd IconCmd => new(() => { if (_staged) RestartNowCmd.Execute(null); else if (ShowInstall) InstallCmd.Execute(null); else CheckCmd.Execute(null); });
    public string IconHint => _staged ? "Перезапустить и обновить" : ShowInstall ? "Установить обновление" : "Проверить обновления";
    public bool Staged => _staged; public Cmd RestartNowCmd => new(() => { _files.RequestRestart(); _exit(); });
    /// When the waiting update was downloaded and checked (null: none waits).
    public DateTime? StagedAt { get; private set; }
    public string StagedVersion => _stagedVersion;
    /// The silent update (owner 2026-12-07: «update the app silently, even if traffic is coming through»): restart into the downloaded version hidden in the tray, connecting again when the VPN was on.
    public void RestartSilently(bool reconnect) { if (!_staged) return; _files.RequestRestart(silent: true, reconnect: reconnect); _exit(); }

    public void StartAuto() { _autoTimer ??= new Timer(_ => _post(() => { _autoRan = true; if (AutoEnabled() && !_busy && !_staged) _ = AutoAsync(); }), null, TimeSpan.FromSeconds(60), TimeSpan.FromHours(6)); }

    /// The server's word that this install may take `version` (`ReleaseWatcher`; it is said ONCE per version). Until 1.0.10 it only pressed «Проверить»: the version was found and never downloaded, and the next try of the program itself was up to six hours away
    /// (the owner's PC, 2026-12-23: 1.0.7 was allowed at 02:35:50, its files were compared at 02:35:56 and nothing more happened until the PC was switched off). In the first minute the check of `StartAuto` is still to come and does the same.
    public void OnReleaseSignal(string version)
    {
        if (!AutoEnabled() || _autoTimer is not null && !_autoRan) return;
        if (_busy || _auto) { _signal = version; return; }   // taken up when the running check or download ends
        if (_staged && ReleaseManifest.CompareVersions(_stagedVersion, version) >= 0) return;
        _log($"update: v{version} is allowed: it is taken now"); _ = AutoAsync();
    }
    string _signal = ""; bool _autoRan;
    void TakeSignal() { if (_signal is not { Length: > 0 } v) return; _signal = ""; OnReleaseSignal(v); }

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
        catch (Exception e) { _autoTimer?.Change(TimeSpan.FromMinutes(30), TimeSpan.FromHours(6)); _post(() => { _log("update (background): " + e.GetType().Name + ": " + e.Message + " | " + string.Join(" < ", (e.StackTrace ?? "").Split('\n').Take(6).Select(l => l.Trim()))); Fail(e); }); }
        finally { _post(() => { _auto = false; TakeSignal(); }); }
    }

    Task<T> NetAsync<T>(TimeSpan timeout, Func<HttpClient, Task<T>> work) => ReleaseRoutes.RunAsync(timeout, "ZapretKVN-Next/" + CurrentVersion, ProxyPort(), work, _log, _bypass);
}
