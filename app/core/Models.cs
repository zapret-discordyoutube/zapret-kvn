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
    int _ping; bool _fav, _cur;
    public int Ping { get => _ping; set { if (Set(ref _ping, value)) Raise(nameof(PingText), nameof(PingKind)); } }
    public bool Favorite { get => _fav; set { if (Set(ref _fav, value)) Raise(nameof(Star)); } }
    public bool IsCurrent { get => _cur; set { if (Set(ref _cur, value)) Raise(nameof(CurrentMark)); } }
    public string PingText => _ping <= 0 ? "—" : _ping >= 9999 ? "таймаут" : $"{_ping} мс";
    public string PingKind => _ping <= 0 ? "none" : _ping >= 9999 ? "bad" : _ping < 90 ? "good" : _ping < 220 ? "mid" : "bad";
    public string Star => _fav ? "" : "";
    public string CurrentMark => _cur ? "●" : "";
    /// The native core that owns the protocol (decided by the runtime layer, not by the label).
    public string Core { get; set; } = "";
    public string StoredId { get; set; } = "";
    public bool Manual { get; set; }
    public string LinkText { get; set; } = "";
    public string Link => LinkText;
    public IReadOnlyList<KV> Details => new KV[]
    {
        new("Протокол", Proto), new("Родное ядро", Core), new("Адрес", $"{Address}:{Port}"),
        new("Подписка", string.IsNullOrEmpty(Group) ? "—" : Group), new("Страна", string.IsNullOrEmpty(Country) || Country == "—" ? "—" : Country.ToUpperInvariant()),
        new("SNI", string.IsNullOrEmpty(Sni) ? "—" : Sni), new("Транспорт", Transport),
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
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// Only the host: the full address is a secret (it carries the user's key).
    public string Url { get; set; } = "";
    public int Nodes { get; set; }
    public string Traffic { get; set; } = "";
    public string Expires { get; set; } = "";
    public string Updated { get => _updated; set => Set(ref _updated, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool Auto { get => _auto; set => Set(ref _auto, value); }
}

public sealed class LogLine
{
    public string Time { get; init; } = "";
    public string Level { get; init; } = "INFO";
    public string Source { get; init; } = "";
    public string Text { get; init; } = "";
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
    string _link = "";
    public string Link { get => _link; set => Set(ref _link, value); }
    public bool Valid => !string.IsNullOrWhiteSpace(_link);
}

public sealed class SubVM : Obs
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class Settings : Obs
{
    int _theme, _group = 1; bool _min, _tray = true, _notif = true, _autoConn, _tun = true;
    public int ThemeIndex { get => _theme; set => Set(ref _theme, value); }
    public bool StartMinimized { get => _min; set => Set(ref _min, value); }
    public bool CloseToTray { get => _tray; set => Set(ref _tray, value); }
    public bool Notifications { get => _notif; set => Set(ref _notif, value); }
    public bool AutoConnect { get => _autoConn; set => Set(ref _autoConn, value); }
    /// true: TUN (the whole system goes through the tunnel); false: system proxy.
    public bool Tun { get => _tun; set => Set(ref _tun, value); }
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
