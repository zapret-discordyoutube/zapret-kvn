using Kvn.Services;
namespace Kvn.Core;

/// The settings of ONE subscription (owner 2026-11-29: the error said «включите отправку HWID в настройках подписки» and there were no settings): its name and address, how often it is refreshed, which client it imitates, and the device identifier (HWID) it sends.
/// The fields are real fields with a label, a hint and a check; the form is read back by `MainVM.EditSubscriptionAsync`.
public sealed class SubSettingsVM : Obs
{
    public static readonly string[] Profiles = { "zapret", "happ", "incy", "v2raytun", "custom" };
    public static readonly int[] IntervalHours = { 0, 1, 3, 6, 12, 24, 72 };
    readonly string _stableHwid;
    string _name = "", _url = "", _userAgent = "", _hwid = ""; bool _auto = true, _sendHwid; int _profile, _interval;

    public SubSettingsVM(string stableHwid) { _stableHwid = stableHwid; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Url { get => _url; set { if (Set(ref _url, value)) Raise(nameof(UrlProblem), nameof(CanSave)); } }
    public bool AutoUpdate { get => _auto; set { if (Set(ref _auto, value)) Raise(nameof(IntervalEnabled)); } }
    public bool IntervalEnabled => _auto;
    /// 0 = the provider's interval (or a day), then 1, 3, 6, 12, 24, 72 hours.
    public int IntervalIndex { get => _interval; set => Set(ref _interval, Math.Clamp(value, 0, IntervalHours.Length - 1)); }
    public int ProfileIndex { get => _profile; set { if (Set(ref _profile, Math.Clamp(value, 0, Profiles.Length - 1))) Raise(nameof(ProfileHint), nameof(UserAgentHint)); } }
    public string UserAgent { get => _userAgent; set => Set(ref _userAgent, value); }
    public bool SendHwid { get => _sendHwid; set { if (Set(ref _sendHwid, value)) Raise(nameof(HwidEnabled), nameof(HwidHint), nameof(HwidWarning), nameof(HasHwidWarning)); } }
    public bool HwidEnabled => _sendHwid;
    public string Hwid { get => _hwid; set { if (Set(ref _hwid, value)) Raise(nameof(HwidHint), nameof(HwidWarning), nameof(HasHwidWarning)); } }
    public string StableHwid => _stableHwid;

    public string ProfileHint => Profiles[_profile] switch
    {
        "zapret" => "Обычный запрос приложения. Подходит большинству подписок.",
        "happ" => "Запрос в виде клиента Happ: нужен подпискам, которые отдают серверы только Happ.",
        "incy" => "Запрос в виде клиента INCY.",
        "v2raytun" => "Запрос в виде клиента v2rayTun.",
        _ => "Свой User-Agent, указанный ниже.",
    };
    public string UserAgentHint => Profiles[_profile] == "custom" ? "Обязательно для профиля «Свой»." : "Необязательно: пусто — строка выбранного профиля.";
    public string HwidHint => !_sendHwid ? "Если провайдер ограничивает число устройств или пишет «требуется HWID», включите отправку."
        : _hwid.Trim().Length == 0 ? $"Пусто — используется постоянный идентификатор этой установки: {_stableHwid}" : "Будет отправлен этот идентификатор.";
    public string HwidWarning => _sendHwid && _hwid.Trim().Length > 0 && !SubscriptionHttp.IsPanelCompatibleHwid(_hwid) ? "Панели с лимитом устройств принимают только латиницу, цифры, «-» и «=» длиной от 10 до 64 знаков: другой идентификатор они молча игнорируют, и лимит перестанет работать." : "";
    public bool HasHwidWarning => HwidWarning.Length > 0;
    public string UrlProblem => _url.Trim().Length == 0 ? "" : Uri.TryCreate(_url.Trim(), UriKind.Absolute, out var u) && (u.Scheme is "http" or "https" || _url.Trim().Contains("://")) ? "" : "Это не похоже на адрес подписки: он начинается с https://";
    public bool CanSave => _url.Trim().Length > 0 && UrlProblem.Length == 0;
}
