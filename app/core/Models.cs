namespace Kvn.Core;

public sealed record KV(string Key, string Value);

public sealed class ServerItem : Obs
{
    public int Id { get; init; }
    public string Name { get; set; } = "";
    public string Country { get; set; } = "";
    public string City { get; set; } = "";
    public string Group { get; set; } = "";
    public string Proto { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = 443;
    public string Sni { get; set; } = "";
    public string Transport { get; set; } = "tcp";
    public string Uuid { get; set; } = "";
    int _ping; bool _fav, _cur;
    public int Ping { get => _ping; set { if (Set(ref _ping, value)) Raise(nameof(PingText), nameof(PingKind)); } }
    public bool Favorite { get => _fav; set { if (Set(ref _fav, value)) Raise(nameof(Star)); } }
    public bool IsCurrent { get => _cur; set { if (Set(ref _cur, value)) Raise(nameof(CurrentMark)); } }
    public string PingText => _ping <= 0 ? "—" : _ping >= 9999 ? "таймаут" : $"{_ping} мс";
    public string PingKind => _ping <= 0 ? "none" : _ping >= 9999 ? "bad" : _ping < 90 ? "good" : _ping < 220 ? "mid" : "bad";
    public string Star => _fav ? "" : "";
    public string CurrentMark => _cur ? "●" : "";
    public string Core => Proto switch
    {
        "VLESS Reality" or "VLESS XHTTP" or "VMess" or "Trojan" => "Xray",
        "Hysteria2" => "Hysteria",
        "WireGuard" or "AmneziaWG" => "Amnezia",
        "Naive" => "Naive",
        _ => "sing-box",
    };
    public string Link => Proto.StartsWith("VLESS") ? $"vless://{Uuid}@{Address}:{Port}?security=reality&sni={Sni}&type={Transport}#{Name}"
        : Proto == "Hysteria2" ? $"hysteria2://{Uuid}@{Address}:{Port}/?sni={Sni}#{Name}"
        : Proto == "Trojan" ? $"trojan://{Uuid}@{Address}:{Port}?sni={Sni}#{Name}"
        : $"{Proto.ToLowerInvariant()}://{Address}:{Port}#{Name}";
    public IReadOnlyList<KV> Details => new KV[]
    {
        new("Протокол", Proto), new("Родное ядро", Core), new("Адрес", $"{Address}:{Port}"),
        new("Провайдер", Group), new("Локация", $"{City}, {Country}"), new("SNI", string.IsNullOrEmpty(Sni) ? "—" : Sni),
        new("Транспорт", Transport), new("Ключ", "••••••••-••••-••••"),
    };
    public void Touch() => Raise(nameof(Name), nameof(Proto), nameof(Details), nameof(Core), nameof(Link));
}

public sealed class ServerRow : Obs
{
    public bool IsHeader { get; init; }
    public string Title { get; init; } = "";
    public int Count { get; init; }
    public ServerItem? Server { get; init; }
    bool _exp = true;
    public bool Expanded { get => _exp; set { if (Set(ref _exp, value)) Raise(nameof(Chevron)); } }
    public string Chevron => _exp ? "" : "";
    public bool NotHeader => !IsHeader;
    public Cmd? ToggleCmd { get; set; }
}

public sealed class SubscriptionItem : Obs
{
    string _status = "Обновлено"; bool _auto = true; string _updated = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public int Nodes { get; set; }
    public string Traffic { get; set; } = "";
    public string Expires { get; set; } = "";
    public string Updated { get => _updated; set => Set(ref _updated, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool Auto { get => _auto; set => Set(ref _auto, value); }
}

public sealed class RuleItem : Obs
{
    bool _on = true;
    public bool Enabled { get => _on; set { if (Set(ref _on, value)) Raise(nameof(Dim)); } }
    public double Dim => _on ? 1.0 : 0.45;
    public string Kind { get; set; } = "Домен";
    public string Match { get; set; } = "";
    public string Action { get; set; } = "Прокси";
    public string Summary => $"{Kind}: {Match}";
}

public sealed class PresetItem : Obs
{
    bool _run;
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public string Engine { get; set; } = "winws2";
    public bool Running { get => _run; set { if (Set(ref _run, value)) Raise(nameof(State), nameof(ButtonText)); } }
    public string State => _run ? "Обход включён" : "Выключено";
    public string ButtonText => _run ? "Остановить" : "Запустить";
}

public sealed class ServiceItem : Obs
{
    ServerItem? _pin;
    public string Title { get; set; } = "";
    public string Domains { get; set; } = "";
    public string Glyph { get; set; } = "";
    public ServerItem? Pinned { get => _pin; set { if (Set(ref _pin, value)) Raise(nameof(ServerText), nameof(IsPinned)); } }
    public bool IsPinned => _pin != null;
    public string ServerText => _pin == null ? "Сервер: Авто" : "Закреплён: " + _pin.Name;
}

public sealed class LogLine
{
    public string Time { get; init; } = "";
    public string Level { get; init; } = "INFO";
    public string Source { get; init; } = "";
    public string Text { get; init; } = "";
}

public sealed class HistoryItem
{
    public string Date { get; init; } = "";
    public string Server { get; init; } = "";
    public string Mode { get; init; } = "TUN";
    public string Duration { get; init; } = "";
    public string Down { get; init; } = "";
    public string Up { get; init; } = "";
    public DateTime When { get; init; }
}

public sealed class ProcStat
{
    public string Name { get; init; } = "";
    public string Route { get; init; } = "Прокси";
    public string Traffic { get; init; } = "";
    public double Share { get; init; }
}

public sealed class ClientItem
{
    public string Time { get; init; } = "";
    public string Address { get; init; } = "";
    public string Who { get; init; } = "";
    public string Size { get; init; } = "";
    public string Result { get; init; } = "";
}

public sealed class CoreInfo : Obs
{
    string _status = "Актуально"; int _progress; bool _busy;
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Role { get; set; } = "";
    public string Status { get => _status; set => Set(ref _status, value); }
    public int Progress { get => _progress; set => Set(ref _progress, value); }
    public bool Busy { get => _busy; set => Set(ref _busy, value); }
}

// ---- dialog view-models ----
public sealed class AddServerVM : Obs
{
    string _link = "", _name = "", _addr = "", _sni = "";
    int _proto, _port = 443;
    public static readonly string[] Protos = { "VLESS Reality", "VLESS XHTTP", "Hysteria2", "VMess", "Trojan", "WireGuard", "Shadowsocks", "TUIC", "Naive" };
    public string Link { get => _link; set { if (Set(ref _link, value)) Parse(); } }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Address { get => _addr; set => Set(ref _addr, value); }
    public string PortText { get => _port.ToString(); set { if (int.TryParse(value, out var p)) { _port = p; Raise(); } } }
    public int Port => _port;
    public string Sni { get => _sni; set => Set(ref _sni, value); }
    public int ProtoIndex { get => _proto; set => Set(ref _proto, value); }
    public string[] ProtoNames => Protos;
    void Parse()
    {
        var l = _link.Trim();
        if (!Uri.TryCreate(l, UriKind.Absolute, out var u)) return;
        ProtoIndex = u.Scheme switch { "vless" => 0, "hysteria2" or "hy2" => 2, "vmess" => 3, "trojan" => 4, "wireguard" => 5, "ss" => 6, "tuic" => 7, "naive+https" => 8, _ => _proto };
        if (!string.IsNullOrEmpty(u.Host)) Address = u.Host;
        if (u.Port > 0) { _port = u.Port; Raise(nameof(PortText)); }
        if (!string.IsNullOrEmpty(u.Fragment)) Name = Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
        var q = System.Web.HttpUtility.ParseQueryString(u.Query); if (q["sni"] is { Length: > 0 } s) Sni = s;
    }
    public bool Valid => !string.IsNullOrWhiteSpace(_addr);
}

public sealed class SubVM : Obs
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "https://";
}

public sealed class RuleVM : Obs
{
    public static readonly string[] Kinds = { "Домен", "Суффикс домена", "IP / CIDR", "Процесс", "Набор правил", "Порт" };
    public static readonly string[] Actions = { "Прокси", "Напрямую", "Блок" };
    public string[] KindNames => Kinds; public string[] ActionNames => Actions;
    public int KindIndex { get; set; }
    public string Match { get; set; } = "";
    public int ActionIndex { get; set; }
}

public sealed class TuneVM : Obs
{
    public string Preset { get; set; } = "";
    double _ttl = 6, _split = 2, _rep = 6;
    public double FakeTtl { get => _ttl; set { if (Set(ref _ttl, Math.Round(value))) Raise(nameof(FakeTtlText)); } }
    public double SplitPos { get => _split; set { if (Set(ref _split, Math.Round(value))) Raise(nameof(SplitText)); } }
    public double Repeats { get => _rep; set { if (Set(ref _rep, Math.Round(value))) Raise(nameof(RepeatsText)); } }
    public string FakeTtlText => $"Фейковый TTL: {_ttl}"; public string SplitText => $"Позиция разделения: {_split}"; public string RepeatsText => $"Повторов: {_rep}";
    public bool Autottl { get; set; } = true;
}

public sealed class PickServerVM : Obs
{
    readonly IReadOnlyList<ServerItem> _all; string _q = ""; ServerItem? _sel;
    public PickServerVM(IReadOnlyList<ServerItem> all) { _all = all; Items = all.Take(200).ToList(); }
    public IReadOnlyList<ServerItem> Items { get; private set; }
    public string Query { get => _q; set { if (Set(ref _q, value)) { Items = _all.Where(s => s.Name.Contains(value, StringComparison.OrdinalIgnoreCase) || s.Group.Contains(value, StringComparison.OrdinalIgnoreCase) || s.Proto.Contains(value, StringComparison.OrdinalIgnoreCase)).Take(200).ToList(); Raise(nameof(Items)); } } }
    public ServerItem? Selected { get => _sel; set => Set(ref _sel, value); }
}

public sealed class Settings : Obs
{
    int _theme, _subInt = 1, _logLvl = 1, _stack = 2, _dns = 0, _group = 1;
    bool _auto, _min, _tray = true, _notif = true, _autoConn, _tun = true, _sysp, _kill = true, _quic = true, _ru, _warp, _zAuto;
    string _mtu = "1400";
    public int ThemeIndex { get => _theme; set => Set(ref _theme, value); }
    public bool AutoStart { get => _auto; set => Set(ref _auto, value); }
    public bool StartMinimized { get => _min; set => Set(ref _min, value); }
    public bool CloseToTray { get => _tray; set => Set(ref _tray, value); }
    public bool Notifications { get => _notif; set => Set(ref _notif, value); }
    public bool AutoConnect { get => _autoConn; set => Set(ref _autoConn, value); }
    public int SubUpdateIndex { get => _subInt; set => Set(ref _subInt, value); }
    public int LogLevelIndex { get => _logLvl; set => Set(ref _logLvl, value); }
    public int TunStackIndex { get => _stack; set => Set(ref _stack, value); }
    public int DnsIndex { get => _dns; set => Set(ref _dns, value); }
    public string Mtu { get => _mtu; set => Set(ref _mtu, value); }
    public bool Tun { get => _tun; set => Set(ref _tun, value); }
    public bool SysProxy { get => _sysp; set => Set(ref _sysp, value); }
    public bool KillSwitch { get => _kill; set => Set(ref _kill, value); }
    public bool BlockQuic { get => _quic; set => Set(ref _quic, value); }
    public bool BypassRu { get => _ru; set => Set(ref _ru, value); }
    public bool WarpHop { get => _warp; set => Set(ref _warp, value); }
    public bool ZapretAuto { get => _zAuto; set => Set(ref _zAuto, value); }
    public int GroupMode { get => _group; set => Set(ref _group, value); }
}

public sealed class DiagStep : Obs
{
    string _status = "pending", _detail = "";
    public string Name { get; set; } = "";
    public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(Glyph)); } }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string Glyph => _status switch { "ok" => "\uE73E", "warn" => "\uE7BA", "running" => "\uE895", _ => "\uE739" };
}
