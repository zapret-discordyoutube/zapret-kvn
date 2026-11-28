using Kvn.Services.Sharing;
using Kvn.Services.Updates;
namespace Kvn.Core;

/// The page «Обновления»: check the signed release feed, show what is new and install it. A copy laid out like a package updates by FILES (only what changed is downloaded, the launcher swaps the folders, a build that does not start is rolled back: docs/design/updater.md);
/// any other copy, or a release where nearly everything changed, updates by the installer. Only shows and sequences: every decision is in `UpdateClient`, `UpdatePlan`, `PackFetcher`, `AppSwap`.
public sealed class UpdateVM : Obs
{
    readonly string _installDir; readonly FileUpdater _files; readonly Func<string, IReadOnlyList<Neighbour>> _neighbours; UpdatePlan? _plan; string _planLine = ""; readonly Action<string> _toast, _log; readonly Action<Action> _post; readonly Action _exit; UpdateOffer? _offer; string _status = "Проверка ещё не запускалась"; string _notes = ""; double _progress; bool _busy;
    public UpdateVM(string installDir, string dataDir, Func<string, IReadOnlyList<Neighbour>> neighbours, Action<string> toast, Action<string> log, Action<Action> post, Action exit) { _installDir = installDir; _files = new FileUpdater(installDir, dataDir); _neighbours = neighbours; _toast = toast; _log = log; _post = post; _exit = exit; CheckCmd = Cmd.Async(CheckAsync, e => Fail(e)); InstallCmd = Cmd.Async(InstallAsync, e => Fail(e)); }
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
    void RaiseState() => Raise(nameof(StateKey), nameof(StateGlyph), nameof(StateColor), nameof(ProgressText));
    /// How the update will travel: by files (how much instead of how much) or by the installer.
    public string PlanLine { get => _planLine; private set => Set(ref _planLine, value); }
    public FileUpdater Files => _files;
    public Cmd CheckCmd { get; } public Cmd InstallCmd { get; }

    void Fail(Exception e)
    {
        Busy = false; var text = e switch { ManifestException m when m.Code == "nosig" => "В этом выпуске нет подписанного списка: он не предлагается как обновление", ManifestException m => "Выпуск не прошёл проверку: " + m.Message, UpdateException u => "Обновление не загружено: " + u.Message, HttpRequestException h => "Сервер выпусков не отвечает: " + h.Message, _ => "Ошибка обновления: " + e.Message };
        Status = text; _log(text); _toast(text);
    }

    async Task CheckAsync()
    {
        Busy = true; Status = "Проверяю…"; _offer = null; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor)); Notes = "";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + CurrentVersion);
        var offer = await new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).CheckAsync(UpdateSettings.FeedUrl, UpdateSettings.InstalledVersion());
        bool bad = offer is not null && _files.IsBad(offer.Version); if (bad) offer = null;
        UpdatePlan? plan = null; if (offer is not null && _files.Available) plan = await Task.Run(() => _files.Plan(offer.Manifest));
        _post(() =>
        {
            _offer = offer; _plan = plan; Raise(nameof(HasOffer), nameof(StateKey), nameof(StateGlyph), nameof(StateColor)); Notes = offer?.Notes ?? ""; Busy = false;
            Status = bad ? "Эта версия не запустилась на этом компьютере и откатилась: повторно не предлагается" : offer is null ? "Установлена последняя версия" : $"Доступна версия {offer.Version}";
            PlanLine = plan is null ? (offer is null ? "" : "Обновление установщиком целиком") : plan.UseInstaller ? $"Обновление установщиком целиком ({plan.Reason})" : plan.Fetch.Count == 0 ? "Скачивать нечего: нужные файлы уже есть" : $"По файлам: {FormatMb(plan.FetchBytes)} вместо {FormatMb(offer!.Manifest.Installer?.Size ?? plan.PackBytes)}";
        });
    }

    /// Screenshot runs only: shows the given release note (a real one, from a file) as if an update offered it.
    public void PreviewNotes(string markdown) { Notes = markdown; }

    static string FormatMb(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} КБ" : $"{bytes / 1048576.0:0.#} МБ";

    async Task InstallAsync()
    {
        if (_offer is not { } offer) return; Busy = true;
        if (_plan is { UseInstaller: false } plan && offer.Signed is { } signed)
        {
            Status = "Скачиваю изменившиеся файлы…"; using var fileHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) }; fileHttp.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + CurrentVersion);
            var near = await Task.Run(() => _neighbours(offer.Version));   // the neighbours that already run the new version
            await _files.StageAsync(signed, plan, fileHttp, near, new Progress<double>(p => _post(() => Progress = p)));
            _post(() => { Status = "Новая версия собрана и проверена по подписанному списку, перезапускаю…"; _log($"update {offer.Version}: staged by files, {FormatMb(plan.FetchBytes)} downloaded"); _files.RequestRestart(); _exit(); });
            return;
        }
        Status = "Загружаю установщик…";
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + CurrentVersion);
        var path = await new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).DownloadAsync(offer, Path.Combine(Path.GetTempPath(), "kvn-update"), new Progress<double>(p => _post(() => Progress = p)));
        _post(() => { Status = "Установщик проверен по подписанному списку, запускаю обновление…"; UpdateSettings.LaunchInstaller(path, _installDir); _exit(); });
    }
}
