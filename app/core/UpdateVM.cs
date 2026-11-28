using Kvn.Services.Updates;
namespace Kvn.Core;

/// The page «Обновления»: check the signed release feed, show what is new, download the installer, verify it against the signed list and start it. Only shows and sequences: every decision is in `UpdateClient`.
public sealed class UpdateVM : Obs
{
    readonly string _installDir; readonly Action<string> _toast, _log; readonly Action<Action> _post; readonly Action _exit; UpdateOffer? _offer; string _status = "Проверка ещё не запускалась"; string _notes = ""; double _progress; bool _busy;
    public UpdateVM(string installDir, Action<string> toast, Action<string> log, Action<Action> post, Action exit) { _installDir = installDir; _toast = toast; _log = log; _post = post; _exit = exit; CheckCmd = Cmd.Async(CheckAsync, e => Fail(e)); InstallCmd = Cmd.Async(InstallAsync, e => Fail(e)); }
    public string CurrentVersion => UpdateSettings.InstalledVersion();
    public string Status { get => _status; private set => Set(ref _status, value); } public string Notes { get => _notes; private set => Set(ref _notes, value); }
    public double Progress { get => _progress; private set => Set(ref _progress, value); } public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) Raise(nameof(Idle)); } } public bool Idle => !_busy;
    public bool HasOffer => _offer is not null;
    public Cmd CheckCmd { get; } public Cmd InstallCmd { get; }

    void Fail(Exception e)
    {
        Busy = false; var text = e switch { ManifestException m when m.Code == "nosig" => "В этом выпуске нет подписанного списка: он не предлагается как обновление", ManifestException m => "Выпуск не прошёл проверку: " + m.Message, UpdateException u => "Обновление не загружено: " + u.Message, HttpRequestException h => "Сервер выпусков не отвечает: " + h.Message, _ => "Ошибка обновления: " + e.Message };
        Status = text; _log(text); _toast(text);
    }

    async Task CheckAsync()
    {
        Busy = true; Status = "Проверяю…"; _offer = null; Raise(nameof(HasOffer)); Notes = "";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + CurrentVersion);
        var offer = await new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).CheckAsync(UpdateSettings.FeedUrl, UpdateSettings.InstalledVersion());
        _post(() => { _offer = offer; Raise(nameof(HasOffer)); Status = offer is null ? "Установлена последняя версия" : $"Доступна версия {offer.Version}"; Notes = offer?.Notes ?? ""; Busy = false; });
    }

    async Task InstallAsync()
    {
        if (_offer is not { } offer) return; Busy = true; Status = "Загружаю установщик…";
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + CurrentVersion);
        var path = await new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).DownloadAsync(offer, Path.Combine(Path.GetTempPath(), "kvn-update"), new Progress<double>(p => _post(() => Progress = p)));
        _post(() => { Status = "Установщик проверен по подписанному списку, запускаю обновление…"; UpdateSettings.LaunchInstaller(path, _installDir); _exit(); });
    }
}
