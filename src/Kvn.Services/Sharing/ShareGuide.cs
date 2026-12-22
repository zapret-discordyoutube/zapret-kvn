namespace Kvn.Services.Sharing;

/// The kinds of device on the «Раздать VPN» page.
public static class ShareKinds { public const string Phone = "phone", IPhone = "iphone", Computer = "computer", Tv = "tv"; public static readonly string[] All = { Phone, IPhone, Computer, Tv }; }

/// What the page knows when it writes the steps: is the PC connected, is its Wi-Fi hotspot possible and on, does the TUN mode carry the hotspot's traffic, are the ports without a password open, and does the setting «Пароль для локального прокси» ask for one there after all.
public sealed record ShareFacts(bool Connected, bool Tun, bool HotspotPossible, bool HotspotOn, bool OpenPorts, bool PortPassword = false);

/// The steps for a person who has never typed a proxy address (owner 2026-12-21: «инструкция в приложении, понятная новичку»): one action a step, in the words that stand on the screen of that device. Pure text rules.
public static class ShareGuide
{
    public static IReadOnlyList<string> Steps(string kind, ShareFacts f) => kind switch
    {
        ShareKinds.IPhone => new[]
        {
            "Подключите iPhone или iPad к той же сети Wi-Fi, что и этот компьютер.",
            "Откройте «Настройки», затем «Wi-Fi», и нажмите на букву «i» в кружке рядом со своей сетью.",
            "Пролистайте вниз до «Настройка прокси» и выберите «Вручную».",
            "Впишите сервер и порт с этого экрана. Включите «Аутентификация», впишите логин и пароль.",
            "Нажмите «Сохранить» и откройте любой сайт. Через VPN пойдут браузер и большинство программ, но не звонки и не некоторые игры.",
        },
        ShareKinds.Computer => new[]
        {
            "Подключите второй компьютер к той же сети, что и этот.",
            "Windows: «Параметры», «Сеть и Интернет», «Прокси», пункт «Использовать прокси-сервер». macOS: «Системные настройки», «Сеть», «Подробнее», «Прокси», пункты «Веб-прокси (HTTP)» и «Защищённый веб-прокси (HTTPS)».",
            "Впишите адрес и порт с этого экрана и сохраните.",
            "Откройте браузер. Он один раз спросит логин и пароль: впишите их с этого экрана.",
        },
        ShareKinds.Tv when f.HotspotPossible => new[]
        {
            f.HotspotOn ? "Точка доступа включена: этот компьютер раздаёт свою сеть Wi-Fi." : "Нажмите «Включить точку доступа». Компьютер начнёт раздавать свою сеть Wi-Fi.",
            "На телевизоре, приставке или консоли откройте настройки сети и выберите сеть Wi-Fi с именем с этого экрана.",
            "Введите пароль сети с этого экрана.",
            "Готово. Всё устройство работает через VPN, прокси на нём настраивать не нужно.",
        },
        ShareKinds.Tv => new[]
        {
            "Подключите телевизор, приставку или консоль к той же сети, что и этот компьютер.",
            f.OpenPorts ? "Доступ без пароля включён: такие устройства не умеют вводить пароль прокси." : "Нажмите «Включить доступ без пароля»: такие устройства не умеют вводить пароль прокси.",
            "На устройстве откройте настройки сети, найдите пункт «Прокси» и выберите «Вручную».",
            "Впишите адрес и порт с этого экрана и сохраните. Если пункта «Прокси» нет, устройству нужна точка доступа: её может раздать компьютер с Wi-Fi.",
        },
        _ => new[]
        {
            "Установите на телефон Zapret KVN. Подписка и ключи на телефоне не нужны.",
            "Подключите телефон к той же сети Wi-Fi, что и этот компьютер.",
            "Нажмите «Добавить телефон»: появится код.",
            "На телефоне откройте Zapret KVN, вкладку «Подписки», нажмите «Добавить», затем «QR», и наведите камеру на код.",
            "Выберите этот компьютер в списке серверов и подключитесь.",
        },
    };

    /// What stops the sharing right now, in words with the way out; empty = nothing does.
    public static string Obstacle(string kind, ShareFacts f, bool hasAddress) =>
        !hasAddress ? "Этот компьютер не подключён к домашней сети: другим устройствам не к чему подключаться."
        : !f.Connected ? "VPN на этом компьютере выключен. Подключите его: без него устройства останутся без интернета через этот компьютер."
        : kind == ShareKinds.Tv && f.HotspotPossible && !f.Tun ? "Точка доступа раздаёт VPN только в режиме TUN. Включите его в настройках и подключитесь заново."
        : kind == ShareKinds.Tv && !f.HotspotPossible && f.OpenPorts && f.PortPassword ? "На порты прокси поставлен пароль, а телевизор его не введёт. Выключите в настройках «Пароль для локального прокси» и подключитесь заново."
        : "";

    /// Why there is nothing to type yet and what to do; empty = the fields or the buttons are there. A card is never left empty.
    public static string Missing(string kind, ShareFacts f, bool on, bool hasAddress) =>
        kind == ShareKinds.Phone || kind == ShareKinds.Tv && f.HotspotPossible ? ""
        : kind == ShareKinds.Tv && !f.OpenPorts ? "Телевизоры, приставки и консоли не умеют вводить пароль прокси. Им нужен доступ без пароля: он работает только в вашей домашней сети. Не включайте его в чужой сети: в гостинице, кафе, общежитии."
        : !on ? "Включите раздачу справа вверху: появятся адрес и пароль"
        : !hasAddress ? "Адрес появится, когда этот компьютер подключится к домашней сети" : "";

    /// «только что», «5 мин назад», «3 ч назад».
    public static string Ago(TimeSpan passed) => passed < TimeSpan.FromMinutes(1) ? "только что" : passed < TimeSpan.FromHours(1) ? $"{(int)passed.TotalMinutes} мин назад" : $"{(int)passed.TotalHours} ч назад";

    public static string WayText(LanDeviceWay way) => way switch { LanDeviceWay.Phone => "телефон с Zapret KVN", LanDeviceWay.Login => "по логину и паролю", LanDeviceWay.Hotspot => "через точку доступа", _ => "без пароля" };
}
