namespace Kvn.Services.Sharing;

/// What is being connected on the page «Устройства»: a device with Zapret KVN («phone», the word of older settings), a device without it over the Wi-Fi of this PC («wifi»), or one that is given an address by hand (iPhone, computer, TV).
public static class ShareKinds { public const string Phone = "phone", Wifi = "wifi", IPhone = "iphone", Computer = "computer", Tv = "tv", Dns = "dns"; public static readonly string[] All = { Phone, Wifi, IPhone, Computer, Tv, Dns }; }

/// What the page knows when it writes the steps: is the PC connected, is its Wi-Fi hotspot possible and on, does the TUN mode carry the hotspot's traffic, are the ports without a password open, and does the setting «Пароль для локального прокси» ask for one there after all.
public sealed record ShareFacts(bool Connected, bool Tun, bool HotspotPossible, bool HotspotOn, bool OpenPorts, bool PortPassword = false, bool Door = false);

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
        ShareKinds.Wifi => new[]
        {
            f.HotspotOn ? "Точка доступа включена: этот компьютер раздаёт свою сеть Wi-Fi." : "Нажмите «Включить точку доступа». Компьютер начнёт раздавать свою сеть Wi-Fi.",
            "На телевизоре, приставке или консоли откройте настройки сети и выберите сеть Wi-Fi с именем с этого экрана.",
            "Введите пароль сети с этого экрана.",
            f.Tun ? "Готово. Всё устройство работает через VPN, прокси на нём настраивать не нужно." : "Готово. Интернет на устройстве появится сразу, а через VPN оно пойдёт, когда на этом компьютере включён режим TUN.",
        },
        ShareKinds.Tv => new[]
        {
            "Подключите телевизор, приставку или консоль к той же сети, что и этот компьютер.",
            f.OpenPorts ? "Доступ без пароля включён: такие устройства не умеют вводить пароль прокси." : "Нажмите «Включить доступ без пароля»: такие устройства не умеют вводить пароль прокси.",
            "На устройстве откройте настройки сети, найдите пункт «Прокси» и выберите «Вручную».",
            "Впишите адрес и порт с этого экрана и сохраните. Если пункта «Прокси» нет, выберите на этой странице «Телевизор, где есть только DNS».",
        },
        ShareKinds.Dns => new[]
        {
            "Подключите телевизор к той же сети, что и этот компьютер. Пока вы смотрите, компьютер должен быть включён.",
            f.Door ? "Вход для телевизора включён." : "Нажмите «Включить вход для телевизора».",
            "На телевизоре откройте настройки сети и найдите «DNS». Часто он спрятан в пункте «Дополнительно» или «Настройка IP». Выберите «Вручную».",
            "Впишите адрес с этого экрана. Если полей DNS два, впишите его в оба, и сохраните.",
            "Выключите телевизор из розетки на несколько секунд и включите снова. Сайты и видео пойдут через VPN этого компьютера, а звонки и сетевые игры так не работают.",
        },
        _ => new[]
        {
            "Установите Zapret KVN на телефон и подключите его к той же сети Wi-Fi, что и этот компьютер. Подписка на телефоне не нужна.",
            "Нажмите «Показать QR-код» на этом экране.",
            "На телефоне откройте «Настройки», затем «Устройства», нажмите «Сканировать QR-код» и наведите камеру на код.",
            "Готово: телефон и компьютер включают VPN и меняют серверы друг у друга.",
            "Нужен VPN компьютера на телефоне? Включите на телефоне «Выходить в интернет через этот компьютер».",
        },
    };

    /// What stops the sharing right now, in words with the way out; empty = nothing does.
    public static string Obstacle(string kind, ShareFacts f, bool hasAddress) =>
        !hasAddress && kind != ShareKinds.Wifi ? "Этот компьютер не подключён к домашней сети: другим устройствам не к чему подключаться."
        : kind == ShareKinds.Phone ? ""   // pairing and control work without the VPN
        : kind == ShareKinds.Dns && !f.Connected ? "VPN на этом компьютере выключен. Телевизор выходит в интернет мимо него."
        : !f.Connected ? "VPN на этом компьютере выключен. Подключите его: без него устройства останутся без интернета через этот компьютер."
        : NeedsTun(kind, f) ? "Точка доступа раздаёт VPN только в режиме TUN, а сейчас включён режим прокси."
        : kind == ShareKinds.Tv && f.OpenPorts && f.PortPassword ? "На порты прокси поставлен пароль, а телевизор его не введёт. Выключите в настройках «Пароль для локального прокси» и подключитесь заново."
        : "";

    /// The access point carries the VPN only in the TUN mode: the page offers the switch beside the words.
    public static bool NeedsTun(string kind, ShareFacts f) => kind == ShareKinds.Wifi && f.Connected && !f.Tun;

    /// Why there is nothing to type yet and what to do; empty = the fields or the buttons are there. A card is never left empty.
    public static string Missing(string kind, ShareFacts f, bool on, bool hasAddress) =>
        kind is ShareKinds.Phone or ShareKinds.Wifi ? ""
        : kind == ShareKinds.Tv && !f.OpenPorts ? "Телевизоры, приставки и консоли не умеют вводить пароль прокси. Им нужен доступ без пароля: он работает только в вашей домашней сети. Не включайте его в чужой сети: в гостинице, кафе, общежитии."
        : kind == ShareKinds.Dns ? f.Door ? !hasAddress ? "Адрес появится, когда этот компьютер подключится к домашней сети" : "" : "Для телевизоров, где нет ни прокси, ни своих программ, например Hisense с VIDAA. Компьютер ответит на вопросы телевизора о сайтах и откроет их через VPN."
        : !on ? "Компьютер откроет вход для устройств вашей домашней сети и покажет адрес и пароль."
        : !hasAddress ? "Адрес появится, когда этот компьютер подключится к домашней сети" : "";

    /// «только что», «5 мин назад», «3 ч назад».
    public static string Ago(TimeSpan passed) => passed < TimeSpan.FromMinutes(1) ? "только что" : passed < TimeSpan.FromHours(1) ? $"{(int)passed.TotalMinutes} мин назад" : $"{(int)passed.TotalHours} ч назад";

    public static string WayText(LanDeviceWay way) => way switch { LanDeviceWay.Phone => "телефон с Zapret KVN", LanDeviceWay.Login => "по логину и паролю", LanDeviceWay.Hotspot => "через точку доступа", LanDeviceWay.Dns => "по адресу DNS", _ => "без пароля" };
}
