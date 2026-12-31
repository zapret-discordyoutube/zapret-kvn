namespace Kvn.Core;

public sealed record KV(string Key, string Value);

/// One section of a details window and the rows in it.
public sealed record DetailsGroup(string Title, IReadOnlyList<KV> Rows);

/// What the big details window of a server or a subscription shows. Nothing here is edited; `CopyText` (the link or the address, which hold personal keys) is only copied on request, never shown.
public sealed class DetailsVM(string title, IReadOnlyList<DetailsGroup> groups, string copyLabel = "", string copyText = "")
{
    public string Title { get; } = title; public IReadOnlyList<DetailsGroup> Groups { get; } = groups; public string CopyLabel { get; } = copyLabel; public string CopyText { get; } = copyText;
}

/// The page of one server (owner 2026-11-28: a proper window, designed from scratch): who it is (flag, name, chips), what it measures (ping, speed: live, from the same `ServerItem` the list uses), what to do with it (connect, ping, favourite, copy the link, delete)
/// and the facts in three groups. The actions are given by `MainVM`; the page only shows them.
public sealed class ServerPageVM(ServerItem server, string subtitle, IReadOnlyList<KV> connection, IReadOnlyList<KV> protocol, IReadOnlyList<KV> source) : Obs, IClosable
{
    public ServerItem Server { get; } = server; public string Subtitle { get; } = subtitle;
    public IReadOnlyList<KV> ConnectionRows { get; } = connection; public IReadOnlyList<KV> ProtocolRows { get; } = protocol; public IReadOnlyList<KV> SourceRows { get; } = source;
    public Action? RequestClose { get; set; }
    public Cmd ConnectCmd { get; init; } = null!; public Cmd PingCmd { get; init; } = null!; public Cmd FavoriteCmd { get; init; } = null!; public Cmd CopyCmd { get; init; } = null!; public Cmd DeleteCmd { get; init; } = null!; public Cmd ComplainCmd { get; init; } = null!;
    /// How the server does with everybody (the service's numbers) and what the person had on it (`MainVM.Breaks`).
    public string QualityWord { get; init; } = ""; public string QualityKind { get; init; } = "none"; public IReadOnlyList<KV> QualityRows { get; init; } = Array.Empty<KV>(); public string QualityFrom { get; init; } = ""; public bool HasQuality => QualityWord.Length > 0;
    public string OwnTitle { get; init; } = ""; public IReadOnlyList<KV> OwnRows { get; init; } = Array.Empty<KV>(); public IReadOnlyList<BreakRow> LastBreaks { get; init; } = Array.Empty<BreakRow>(); public bool HasBreaks => LastBreaks.Count > 0; public Cmd AllBreaksCmd { get; init; } = null!;
    /// Every measurement of this server and the charts of them, built when the page opens (`ServerHistoryVM.Build`).
    public ServerHistoryVM History { get; init; } = new();
    public string FavoriteText => Server.Favorite ? "Убрать из избранного" : "В избранное";
    public string FavoriteGlyph => Server.Favorite ? "\uE735" : "\uE734";
    public string ConnectText => Server.IsCurrent ? "Отключиться" : "Подключиться";
    public void Refresh() => Raise(nameof(FavoriteText), nameof(FavoriteGlyph), nameof(ConnectText));
}

public sealed class ServerItem : Obs
{
    public int Id { get; init; }
    string _name = "", _providerServer = "";
    public string Name { get => _name; set { _name = value; _providerServer = ""; } }
    /// The provider's own name of the server, read from `Name` once (the grouping and the sort ask for it on every rebuild).
    public string ProviderServer => _providerServer.Length > 0 ? _providerServer : _providerServer = Kvn.Services.ServerNaming.Parse(_name).Server;
    /// The star of the row: a command that belongs to the item itself, so the row needs no binding to the page's view-model. The view-model sets what it does once (`FavoriteToggler`).
    public static Action<ServerItem>? FavoriteToggler;
    Cmd? _toggle; public Cmd ToggleCmd => _toggle ??= new Cmd(() => FavoriteToggler?.Invoke(this));
    public string Country { get; set; } = "";
    public string City { get; set; } = "";
    public string Group { get; set; } = "";
    public string Proto { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = 443;
    public string Sni { get; set; } = "";
    public string Transport { get; set; } = "tcp";
    int _ping; bool _fav, _cur;
    public int Ping { get => _ping; set { if (Set(ref _ping, value)) Raise(nameof(PingText), nameof(PingKind), nameof(HasPing), nameof(PingBig), nameof(PingWords), nameof(AddressSpan), nameof(PingSubText), nameof(HasPingSub)); } }
    /// How many columns the address may take: its own and, while this row has no ping, no «До сервера» and no speed (owner 2026-11-30: «if we don't have a ping there, nothing needs to be cut off»), the three empty ones beside it.
    public int AddressSpan => _ping > 0 || _pingBusy || _pingNote.Length > 0 || _toServer > 0 || _speed != 0 || _speedPct >= 0 ? 1 : 4;
    /// The last ping was taken THROUGH the tunnel that was up (another server, checked from inside it): the number includes the leg to the connected server, and the cell says so.
    bool _pingVia; public bool PingViaTunnel { get => _pingVia; set { if (Set(ref _pingVia, value)) Raise(nameof(PingText), nameof(PingSubText), nameof(HasPingSub), nameof(PingBig), nameof(PingWords)); } }
    /// With `PingViaTunnel`: the active line's own trip to the same target, measured in the same round (owner 2026-12-06: two real numbers, the check itself bigger); 0 = not measured.
    int _pingLeg; public int PingLeg { get => _pingLeg; set { if (Set(ref _pingLeg, value)) Raise(nameof(PingSubText), nameof(HasPingSub), nameof(PingBig), nameof(PingWords)); } }
    /// The small line under the ping of a server checked through the tunnel.
    public string PingSubText => !_pingVia || _pingBusy || _ping <= 0 || _ping >= 9999 ? "" : Kvn.Cores.TunnelPing.SubText(_pingLeg);
    public bool HasPingSub => PingSubText.Length > 0;
    public string PingMethod => Kvn.Cores.TunnelPing.Method;
    public bool Favorite { get => _fav; set { if (Set(ref _fav, value)) Raise(nameof(Star)); } }
    bool _target;
    public bool IsCurrent { get => _cur; set { if (Set(ref _cur, value)) Raise(nameof(CurrentMark), nameof(RowState)); } }
    /// The server the VPN is being connected to right now (the moment of a switch).
    double _connProgress; string _connStage = "";
    /// While this server is being connected to: how far the real attempt has come (0..1) and what it is doing now. The underline of its row grows with it and never goes back.
    public double ConnectProgress { get => _connProgress; set => Set(ref _connProgress, value); } public string ConnectStage { get => _connStage; set => Set(ref _connStage, value); }
    public bool IsTarget { get => _target; set { if (Set(ref _target, value)) Raise(nameof(RowState)); } }
    /// "current" (connected), "target" (connecting) or "": what the colour of the row says.
    public string RowState => _cur ? "current" : _target ? "target" : "";
    /// A cell with nothing measured stays EMPTY (owner 2026-11-30: a row of dashes is noise); the details page says «не измерялась» in words.
    public string PingText => _pingBusy ? "…" : _ping <= 0 ? (_pingNote.Length > 0 ? "н/д" : "") : _ping >= 9999 ? "таймаут" : $"{_ping} мс";
    // The state of a check, shown in the row at once: «…» while it is queued or running, «н/д» (with the reason on hover) when the policy turned the server down, the value the moment it ends.
    bool _pingBusy; string _pingNote = "";
    public bool PingBusy { get => _pingBusy; set { if (Set(ref _pingBusy, value)) Raise(nameof(PingText), nameof(PingKind), nameof(PingBig), nameof(PingWords), nameof(AddressSpan), nameof(PingSubText), nameof(HasPingSub)); } }
    /// Why the last check was not made; empty when it was (or none was asked).
    public string PingNote { get => _pingNote; set { if (Set(ref _pingNote, value ?? "")) Raise(nameof(PingText), nameof(PingKind), nameof(PingBig), nameof(PingWords), nameof(AddressSpan)); } }
    string _stabText = "", _stabKind = "none";
    /// «42 мин»: the median length of the connections to this server in the last week; empty until it has been connected to. `StabilityKind` is none, good, mid or bad.
    public string StabilityText { get => _stabText; set { if (Set(ref _stabText, value)) { } } } public string StabilityKind { get => _stabKind; set => Set(ref _stabKind, value); }
    public bool HasPing => _ping > 0; /// The server page: the number in large type, the words about it under it in small type (in one large line they did not fit beside the name).
    public string PingBig => _pingBusy || _ping <= 0 ? "—" : PingText; public string PingWords => _pingBusy ? "проверяется…" : _ping <= 0 ? (_pingNote.Length > 0 ? "не измерена: " + _pingNote : "не измерялась") : _ping >= 9999 && _lastGoodNote.Length > 0 ? _lastGoodNote : PingSubText;
    /// A timeout keeps the last real answer with its age in the hover text: a failed re-check must not erase what the server did answer.
    string _lastGoodNote = ""; public string LastGoodNote { get => _lastGoodNote; set { if (Set(ref _lastGoodNote, value ?? "")) Raise(nameof(PingBig), nameof(PingWords)); } }
    public string PingKind => _pingBusy || _ping <= 0 ? "none" : _ping >= 9999 ? "bad" : _ping < 90 ? "good" : _ping < 220 ? "mid" : "bad";
    int _toServer;
    /// «До сервера»: the last round trip to the server read from the kernel's statistics of the tunnel's own connection (ms; 0 = never read).
    public int ToServer { get => _toServer; set { if (Set(ref _toServer, value)) Raise(nameof(ToServerText), nameof(AddressSpan)); } }
    public string ToServerText => _toServer <= 0 ? "" : $"{_toServer} мс";
    double _speed; int _speedPct = -1;
    /// Last measured speed, MB/s (0 = never measured, -1 = the test could not get a download through this server).
    public double Speed { get => _speed; set { if (Set(ref _speed, value)) Raise(nameof(SpeedText), nameof(SpeedKind), nameof(AddressSpan)); } }
    /// Progress of a running test of this server, 0..100; -1 = none.
    public int SpeedPercent { get => _speedPct; set { if (Set(ref _speedPct, value)) Raise(nameof(SpeedText), nameof(AddressSpan)); } }
    public string SpeedText => _speedPct is >= 0 and < 100 ? $"{_speedPct}%" : _speed == 0 ? "" : _speed < 0 ? "нет ответа" : $"{_speed:0.0} МБ/с";
    public string SpeedKind => _speed == 0 ? "none" : _speed < 0 ? "bad" : _speed >= 5 ? "good" : _speed >= 1 ? "mid" : "bad";
    string _services = ""; IReadOnlyList<KV> _serviceDetails = Array.Empty<KV>();
    /// What opens through this server (the last manual speed test): a mark and the name of every service.
    public string ServicesText { get => _services; private set => Set(ref _services, value); }
    public IReadOnlyList<KV> ServiceDetails { get => _serviceDetails; private set { _serviceDetails = value; Raise(); } }
    public void SetServices(string summary, IReadOnlyList<KV> details) { ServicesText = summary; ServiceDetails = details; Raise(nameof(HasServices)); }
    public bool HasServices => _services.Length > 0;
    public string Star => _fav ? "" : "";
    public string CurrentMark => _cur ? "●" : "";
    /// The red mark (owner 2026-12-22): this line does not connect from this PC, by the app's own attempts and checks (`LineMarkStore`); when the last of them was, null = no mark.
    DateTime? _deadAt; public DateTime? DeadAt { get => _deadAt; set { if (Set(ref _deadAt, value)) Raise(nameof(IsDead), nameof(DeadNote)); } }
    public bool IsDead => _deadAt is not null;
    public string DeadNote => _deadAt is { } at ? $"Не подключается с этого компьютера, последняя попытка {PingFreshness.Ago(DateTime.UtcNow - at)}. Программа сама её не выберет, вручную можно. Отметка снимется после первого удачного подключения или проверки" : "";
    /// A line of our service that the intake takes complaints about: the menu has «Сообщить о проблеме».
    bool _ours; public bool Ours { get => _ours; set => Set(ref _ours, value); }
    /// Where the line leads, in the words of the service (`LineNote`): grey, because it is no trouble. A line `OnlyByHand` is never chosen by the app.
    Kvn.Services.LineNote? _note; public Kvn.Services.LineNote? Note { get => _note; set { if (_note == value) return; _note = value; Raise(nameof(Note), nameof(NoteShort), nameof(NoteFull), nameof(HasNote), nameof(HasNoteFull), nameof(OnlyByHand)); } }
    public string NoteShort => _note?.Short ?? ""; public bool HasNote => NoteShort.Length > 0; public string NoteFull => _note is null ? "" : _note.Full.Length > 0 ? _note.Full : _note.Short; public bool HasNoteFull => NoteFull.Length > 0; public bool OnlyByHand => _note is { ByHand: true };
    /// What the service itself says about this line (owner 2026-12-25); null = nothing. Not the red mark above, which is this PC's own experience.
    Kvn.Services.Reports.LineState? _service;
    public Kvn.Services.Reports.LineState? Service { get => _service; set { if (_service is null && value is null) return; _service = value; Raise(nameof(Service), nameof(HasServiceMark), nameof(HasService), nameof(ServiceWord), nameof(ServiceKind), nameof(ServiceNote), nameof(ServiceState), nameof(ServiceStateKind), nameof(ServiceChecked)); } }
    static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// The row shows a word only when there is something to say: a trouble, or that the server will be taken away.
    public bool HasServiceMark => _service is { Marks.Count: > 0 } or { Leaving: not null }; public bool HasService => _service is not null;
    /// Every trouble with its own word, the worst first, and then that the server goes away: «Теряет пакеты · Скоро уйдёт, 29.12».
    public string ServiceWord => _service is null ? "" : string.Join(" · ", _service.Marks.Select(m => m.Word).Concat(_service.Leaving is { } l ? new[] { l.Text(NowMs) } : Array.Empty<string>()));
    public string ServiceKind => !HasServiceMark || _service is not { } s ? "none" : s.Marks.Any(m => m.Code == Kvn.Services.Reports.LineMark.Down.Code) ? "bad" : "mid";
    /// A line that is only on its way out has no state: nobody calls it good.
    public string ServiceState => !HasServiceMark ? "Хорошо" : _service is { Known: true, Marks.Count: 0 } ? "Хорошо · " + ServiceWord : ServiceWord; public string ServiceStateKind => HasServiceMark ? ServiceKind : "good";
    public string ServiceChecked => _service is null ? "" : _service.Old(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) ? "По данным сервиса от " + Kvn.Services.Reports.LineMark.Moment(_service.CheckedAt, DateTimeOffset.Now)
        : "По данным сервиса, проверено " + PingFreshness.Ago(DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(_service.CheckedAt));
    public string ServiceNote => HasServiceMark ? ServiceWord + ". " + (_service?.Leaving is { } leaves ? leaves.Advice(NowMs) + ". " : "") + ServiceChecked + ". Нажмите, чтобы сообщить о проблеме" : "";
    /// The native core that owns the protocol (decided by the runtime layer, not by the label).
    public string Core { get; set; } = "";
    /// A server a service may use: AmneziaWG has no helper for services yet (NaiveProxy has had one since 0.9.7).
    public bool SlotCapable => Core is not ("amnezia" or "Amnezia");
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

/// The lines of the Журнал page: an observable list that can be replaced in ONE change notification. Clearing and re-adding the last 300 lines sent 301 notifications, each handled by the list
/// on the window thread (owner 2026-12-07: 0.2-0.7 s hitches when the page opened).
public sealed class LogLines : System.Collections.ObjectModel.ObservableCollection<LogLine>
{
    public void ReplaceAll(IEnumerable<LogLine> lines) { CheckReentrancy(); Items.Clear(); foreach (var l in lines) Items.Add(l); OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count")); OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]")); OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset)); }
}

/// The rows of the server table: an ordinary observable list that can also be replaced in ONE change notification (a re-sort of thousands of servers must not send thousands of them).
public sealed class BulkRows : System.Collections.ObjectModel.ObservableCollection<ServerRow>
{
    /// More single changes than this and the list is replaced at once.
    public const int OneByOneLimit = 40;
    public void ReplaceAll(IReadOnlyList<ServerRow> rows) { CheckReentrancy(); Items.Clear(); foreach (var r in rows) Items.Add(r); OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count")); OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]")); OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset)); }
}

public sealed class ServerRow : Obs
{
    public bool IsHeader { get; init; }
    string _title = ""; int _count;
    public string Title { get => _title; set => Set(ref _title, value); }
    public int Count { get => _count; set => Set(ref _count, value); }
    public ServerItem? Server { get; init; }
    bool _exp = true;
    public bool Expanded { get => _exp; set { if (Set(ref _exp, value)) Raise(nameof(Chevron)); } }
    public string Chevron => _exp ? "" : "";
    int _depth;
    /// How deep the row is in the group tree (a header of the first level is 0, its servers 1, …): the table indents by it.
    public int Depth { get => _depth; set => Set(ref _depth, value); }
    public bool NotHeader => !IsHeader;
    public Cmd? ToggleCmd { get; set; }
}

/// A group shown as a card on the folder page: its name, how many servers it holds and how they are doing.
public sealed class GroupCard
{
    public string Path { get; init; } = ""; public string Title { get; init; } = ""; public int Count { get; init; } public string LevelTitle { get; init; } = "";
    /// The country code when the group is a country (the card shows its flag), otherwise "".
    public string FlagCode { get; init; } = ""; public bool HasFlag => FlagCode.Length > 0; public bool NoFlag => FlagCode.Length == 0;
    public string Summary { get; init; } = ""; public bool HasConnected { get; init; } public string CountText => Count.ToString();
}
/// One step of the path above the folder page (the first is «Все серверы»).
public sealed record Crumb(string Title, string Path, bool IsLast) { public bool NotLast => !IsLast; }
/// A filter that is on, shown as a chip above the list with a cross that turns it off.
public sealed record FilterChip(string Text, Cmd Clear);

public sealed class SubscriptionItem : Obs
{
    string _status = "Обновлено"; bool _auto = true; string _updated = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// Only the host: the full address is a secret (it carries the user's key).
    public string Url { get; set; } = "";
    /// The provider's notice (`announce`) and the line about a move it made by itself (owner 2026-12-13).
    public string Announce { get; set; } = "";
    public bool HasAnnounce => Announce.Length > 0;
    public string MovedNote { get; set; } = "";
    public bool HasMovedNote => MovedNote.Length > 0;
    /// The provider's support chat and personal page (`support-url`, `profile-web-page-url`; vpnbot sends both since 2026-12-15, owner
    /// 2026-12-18 «Да добавь кнопки»): a button each, none when the subscription does not give the link. Only http(s) reaches here.
    public string SupportUrl { get; set; } = "";
    public string WebPageUrl { get; set; } = "";
    public bool HasSupport => SupportUrl.Length > 0;
    public bool HasWebPage => WebPageUrl.Length > 0;
    public bool HasLinks => HasSupport || HasWebPage;
    /// «Подписка закончилась» (owner 2026-12-26): the word of the service, with «Продлить» and «Обновить»; the servers stay.
    public bool Ended { get; set; } public Action<string>? Renew { get; set; } public Action<string>? Check { get; set; }
    public Cmd RenewCmd => new(() => Renew?.Invoke(Id)); public Cmd CheckCmd => new(() => Check?.Invoke(Id));
    public Cmd OpenSupportCmd => new(() => ExternalLink.Open(SupportUrl));
    public Cmd OpenWebPageCmd => new(() => ExternalLink.Open(WebPageUrl));
    public int Nodes { get; set; }
    public string Traffic { get; set; } = "";
    public string Expires { get; set; } = "";
    /// «осталось 2 дн.» when the plan ends within two weeks (empty otherwise); `ExpiresSoon` paints it in the warning colour.
    public string ExpiresNote { get; set; } = ""; public bool HasExpiresNote => ExpiresNote.Length > 0; public bool ExpiresSoon { get; set; }
    /// How much of the traffic plan is used (0-100) for the bar under the card's numbers; no bar when the provider gives no limit.
    public double TrafficPercent { get; set; } public bool HasTraffic { get; set; }
    public string Updated { get => _updated; set => Set(ref _updated, value); }
    public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(StatusKey), nameof(StatusGlyph), nameof(StatusTone), nameof(IsBusy), nameof(NotBusy)); } }
    /// `ok`, `error` or `busy`: the colour and the icon of the status chip follow it.
    public string StatusKey => _status is "Ошибка" or RenewalWords.Title ? "error" : _status.StartsWith("Обновляется") ? "busy" : "ok";
    public string StatusGlyph => StatusKey switch { "error" => "\uE7BA", "busy" => "\uE895", _ => "\uE73E" };
    /// The tone names of the toast colours (`success`, `info`, `error`) so the chip and the expiry line reuse the same brushes.
    public string StatusTone => StatusKey switch { "error" => "error", "busy" => "info", _ => "success" }; public string ExpiresTone => ExpiresSoon ? "error" : "warning";
    public bool IsBusy => StatusKey == "busy"; public bool NotBusy => !IsBusy;
    public bool Auto { get => _auto; set => Set(ref _auto, value); }
}

public sealed class LogLine
{
    public string Time { get; init; } = "";
    public string Level { get; init; } = "INFO";
    public string Source { get; init; } = "";
    public string Text { get; init; } = "";
    /// What the row of the Журнал page draws: a row is one line wide, but a trimmed TextBlock still lays out the WHOLE string to find where to cut it, and core and stall lines run to
    /// hundreds or thousands of characters (owner 2026-12-07: text layout in the samples of the page's hitches). Search, «Сохранить» and the archive keep the full text.
    public string Shown => _shown ??= Text.Length <= ShownMax ? Text : Text[..ShownMax] + " …"; string? _shown;
    /// The type of an error or a warning (`ProblemCatalog`), empty for every other line.
    public string Kind => _kind ??= Level is "WARN" or "ERROR" && !Kvn.Services.Reports.ErrorSignatures.Reminder(Source, Text) ? Kvn.Services.Problems.ProblemCatalog.Classify(Level, Source, Text).Title : ""; string? _kind;
    /// The text as the row draws it after the type: the gap is at its START (WinUI throws spaces at the end of a text away), so a line without a type starts at the very same place as the types.
    public string ShownAfterKind => Kind.Length > 0 ? new string((char)0xA0, 2) + Shown : Shown;
    public const int ShownMax = 600;   // wider than any window row (about 330 monospace characters at 2560 px)
}

public sealed class CoreInfo : Obs
{
    string _status = "Актуально"; int _progress; bool _busy;
    public string Name { get; set; } = "";
    public string Glyph { get; set; } = "\uE774"; public bool Ok { get; set; } = true; public string OkKey => Ok ? "ok" : "warn";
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
    string _url = "";
    public string Url { get => _url; set { if (Set(ref _url, value)) Raise(nameof(UrlProblem)); } }
    public string UrlProblem => _url.Trim().Length == 0 ? "" : _url.Trim().Contains("://") ? "" : "Это не похоже на адрес подписки: он начинается с https://";
    /// The device identifier some providers require (a refusal says «Провайдер требует идентификатор устройства (HWID)»): off by default, the permanent identifier of this installation is sent when it is on.
    public bool SendHwid { get; set; }
    /// 0 = the application's own request, 1 = Happ, 2 = INCY, 3 = v2rayTun.
    public int ProfileIndex { get; set; }
}

public sealed class Settings : Obs
{
    int _theme, _subsMinutes = 15; bool _min, _tray = true, _notif = true, _autoConn, _tun, _launch, _lan, _v6 = true, _autoReconnect = true, _netChange = true, _autoSwitch = true, _subsAuto = true, _subsStartup = true;
    public int ThemeIndex { get => _theme; set => Set(ref _theme, value); }
    // The dashboard (a user's wish, owner 2026-12-25 «сделаем эту опцию настройкой»): the dial can be hidden so that only the numbers stay, and the live speed can be written in kilobits (`SpeedFormat`).
    bool _speedDial = true; public bool SpeedDial { get => _speedDial; set => Set(ref _speedDial, value); }
    int _speedUnit; public int SpeedUnitIndex { get => _speedUnit; set => Set(ref _speedUnit, value == SpeedFormat.Kbit ? SpeedFormat.Kbit : SpeedFormat.Mbit); }
    // The accent colour of the app: the Windows one by default, or any colour the person picks.
    bool _accentSystem = true; string _accentHex = "#0078D4";
    public bool AccentFollowsSystem { get => _accentSystem; set { if (Set(ref _accentSystem, value)) Raise(nameof(AccentCustom)); } }
    public bool AccentCustom => !_accentSystem;
    // The local proxy (SOCKS5+HTTP on one port, HTTP on the other) is always on while connected; its ports can be changed (applied at the next connection).
    int _socksPort = 1390, _httpPort = 1391;
    public int ProxySocksPort { get => _socksPort; set => Set(ref _socksPort, Math.Clamp(value, 1024, 65535)); }
    public int ProxyHttpPort { get => _httpPort; set => Set(ref _httpPort, Math.Clamp(value, 1024, 65535)); }
    // An optional login and password on those two ports (off by default; owner 2026-12-02). Turning it on makes a random password at once, so it is never empty. It protects the ports from other devices (when the proxy is shared on the
    // network) and from programs that do not know it; it does not apply while the Windows system proxy is on (the system proxy cannot carry a password), and the app's own checks use loopback ports that need none.
    bool _proxyAuth; string _proxyUser = "zapret", _proxyPass = "";
    public bool ProxyAuthEnabled { get => _proxyAuth; set { if (Set(ref _proxyAuth, value) && value && _proxyPass.Length == 0) ProxyAuthPassword = NewProxyPassword(); } }
    public string ProxyAuthUser { get => _proxyUser; set => Set(ref _proxyUser, string.IsNullOrWhiteSpace(value) ? "zapret" : value.Trim()); }
    public string ProxyAuthPassword { get => _proxyPass; set => Set(ref _proxyPass, value ?? ""); }
    bool _proxyUdp;
    /// UDP through the SOCKS5 port while it has a password: off by default (owner 2026-12-02).
    public bool ProxyAuthAllowUdp { get => _proxyUdp; set => Set(ref _proxyUdp, value); }
    public static string NewProxyPassword() { const string alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789"; var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16); return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray()); }
    /// `#RRGGBB`; used when `AccentFollowsSystem` is off.
    public string AccentHex { get => _accentHex; set => Set(ref _accentHex, value); }
    /// The detailed journal (every slow operation with its time, connection stages, window stalls): on by default in Dev builds, off in the stable one (it costs a little at every step); a person can turn it on for support.
    bool _detailedLog = Kvn.Services.Updates.UpdateSettings.Channel == "dev";
    public bool DetailedLog { get => _detailedLog; set { if (Set(ref _detailedLog, value)) Kvn.Domain.Tracing.Detailed = value; } }
    /// The window the person left: where it was and how big (physical pixels, 0 = never saved), whether it was maximized, and the side menu (open or closed, how wide). All come back at the next start.
    int _winX, _winY, _winW, _winH; bool _winMax, _navOpen = true; double _navW = WindowPlacement.NavDefault;
    public int WinX { get => _winX; set => Set(ref _winX, value); } public int WinY { get => _winY; set => Set(ref _winY, value); }
    public int WinW { get => _winW; set => Set(ref _winW, value); } public int WinH { get => _winH; set => Set(ref _winH, value); }
    public bool WinMaximized { get => _winMax; set => Set(ref _winMax, value); }
    public bool NavPaneOpen { get => _navOpen; set => Set(ref _navOpen, value); }
    public double NavPaneWidth { get => _navW; set => Set(ref _navW, Math.Clamp(value, WindowPlacement.NavMin, WindowPlacement.NavMax)); }
    /// The columns of the server table (width and shown-or-not of each), as `ServerColumns.Save` writes them.
    /// The groups of the server list the person collapsed (their paths, `/source:Name/country:NL`): remembered between runs, a refresh or a restart does not open them again.
    public List<string> CollapsedGroups { get; set; } = new();
    string _serverColumns = ""; public string ServerColumns { get => _serverColumns; set => Set(ref _serverColumns, value ?? ""); }
    public bool StartMinimized { get => _min; set => Set(ref _min, value); }
    public bool CloseToTray { get => _tray; set => Set(ref _tray, value); }
    public bool Notifications { get => _notif; set => Set(ref _notif, value); }
    public bool AutoConnect { get => _autoConn; set => Set(ref _autoConn, value); }
    /// true: TUN (the whole system goes through the tunnel); false: system proxy.
    /// TUN or the system proxy (new installs start with the system proxy, owner 2026-11-28).
    public bool Tun { get => _tun; set { if (Set(ref _tun, value)) Raise(nameof(ProxyTileState), nameof(TunTileState), nameof(SystemProxyActive), nameof(IsProxyMode), nameof(ProxyEnvActive)); } }
    bool _sysProxy = true;
    /// Windows' own proxy setting is switched on by the app while connected in proxy mode (the proxy ports work either way).
    public bool SystemProxy { get => _sysProxy; set { if (Set(ref _sysProxy, value)) Raise(nameof(SystemProxyActive), nameof(ProxyEnvActive)); } }
    [System.Text.Json.Serialization.JsonIgnore] public bool SystemProxyActive => !_tun && _sysProxy;
    bool _proxyEnv = true;
    /// With the Windows proxy, the user's HTTPS_PROXY / HTTP_PROXY / ALL_PROXY point at the tunnel too, for programs that never read the Windows proxy (owner 2026-12-18, on by default).
    public bool ProxyEnv { get => _proxyEnv; set { if (Set(ref _proxyEnv, value)) Raise(nameof(ProxyEnvActive)); } }
    [System.Text.Json.Serialization.JsonIgnore] public bool ProxyEnvActive => !_tun && _sysProxy;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsProxyMode => !_tun;
    /// "on" for the tile of the chosen mode: the colour of the two mode tiles.
    [System.Text.Json.Serialization.JsonIgnore] public string ProxyTileState => _tun ? "" : "on"; [System.Text.Json.Serialization.JsonIgnore] public string TunTileState => _tun ? "on" : "";
    string _groupBy = "source", _sortBy = "ping", _listMode = "tree"; bool _groupSmart = true;
    /// How the server list is shown: "tree" (one table with nested groups) or "pages" (folders: cards of the groups, a click opens the group, a path of crumbs leads back).
    public string ListMode { get => _listMode; set { if (Set(ref _listMode, value == "pages" ? "pages" : "tree")) Raise(nameof(IsPages), nameof(IsTree), nameof(FoldersOn)); } }
    /// Folder view switch of the toolbar: on = «pages».
    [System.Text.Json.Serialization.JsonIgnore] public bool FoldersOn { get => _listMode == "pages"; set => ListMode = value ? "pages" : "tree"; }
    string _openFolder = "";
    /// The folders that are open in the folder view (paths joined by a line break, outermost first): remembered between runs.
    public string OpenFolder { get => _openFolder; set => Set(ref _openFolder, value ?? ""); }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsPages => _listMode == "pages"; [System.Text.Json.Serialization.JsonIgnore] public bool IsTree => _listMode != "pages";
    /// The levels of the server list, in the order the user chose (`country+type`; empty = no groups): subscription, country, server, protocol, core. See `Kvn.Services.Servers.GroupLevels`.
    public string GroupBy { get => _groupBy; set => Set(ref _groupBy, value ?? ""); }
    /// Smart grouping: a level with one value inside a group is skipped (no «VLESS · 72» under every country).
    public bool GroupSmart { get => _groupSmart; set => Set(ref _groupSmart, value); }
    /// The sort keys of the list, first decides (`ping,name-`; a trailing «-» is descending). See `Kvn.Services.Servers.SortKey`.
    public string SortBy { get => _sortBy; set => Set(ref _sortBy, value ?? ""); }
    /// The old single grouping mode of the first Dev builds (0 none, 1 subscription, 2 country, 3 protocol): read from an old settings file once and never written again.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int GroupMode { get => 0; set => GroupBy = Kvn.Services.Servers.GroupLevels.FromLegacy(value); }
    /// The local proxy is open to devices of the home network (a console, a TV): the firewall rule for the cores and the listen address.
    public bool LanProxy { get => _lan; set => Set(ref _lan, value); }
    // Phones that use this PC's VPN (owner 2026-12-17; rules in Kvn.Services.Sharing.PhoneShare): every paired phone has its own login, the spare is the login the next phone gets.
    List<Kvn.Services.Sharing.SharedPhone> _phones = new(); Kvn.Services.Sharing.SharedPhone? _phoneSpare; int _phonesPort = Kvn.Services.Sharing.PhoneShare.DefaultPort;
    public List<Kvn.Services.Sharing.SharedPhone> SharedPhones { get => _phones; set => Set(ref _phones, value ?? new()); }
    public Kvn.Services.Sharing.SharedPhone? PhoneSpare { get => _phoneSpare; set => Set(ref _phoneSpare, value); }
    /// The port the phones were given in their QR codes (kept while it is free).
    public int PhonesPort { get => _phonesPort; set => Set(ref _phonesPort, Math.Clamp(value, 1024, 65535)); }
    // The VPN share (owner 2026-12-21, since 2026-12-24 on the page «Устройства»: a password by default, without one only in the home network and only by a switch). ShareVpn = the ports with a password (phones, devices);
    // LanProxy above = the ordinary ports without one, for a TV or a console that cannot type a password. null = settings written before the page existed: whoever shared before goes on sharing.
    bool? _shareVpn; Kvn.Services.Sharing.SharedPhone? _deviceLogin; int _devicesPort = Kvn.Services.Sharing.LanDevices.DefaultPort; string _shareKind = "phone";
    public bool? ShareVpn { get => _shareVpn; set => Set(ref _shareVpn, value); }
    public Kvn.Services.Sharing.SharedPhone? DeviceLogin { get => _deviceLogin; set => Set(ref _deviceLogin, value); }
    public int DevicesPort { get => _devicesPort; set => Set(ref _devicesPort, Math.Clamp(value, 1024, 65535)); }
    /// The kind of device last chosen on the page.
    public string ShareKind { get => _shareKind; set => Set(ref _shareKind, value ?? "phone"); }
    /// The access point has the connection sharing of Windows now; still true at a start = the last run was killed, and the start puts the sharing back.
    bool _hotspotShared; public bool HotspotShared { get => _hotspotShared; set => Set(ref _hotspotShared, value); }
    // «Устройства» (owner 2026-12-22): paired devices may command this PC. The devices themselves and the key are in the protected file `devices.dat`.
    /// The way in for a TV that has only a DNS field (`Kvn.Services.Sharing.TvDoor`): this PC answers its DNS questions and takes its sites.
    bool _tvDns; public bool TvDns { get => _tvDns; set => Set(ref _tvDns, value); }
    bool _allowControl = true; public bool AllowControl { get => _allowControl; set => Set(ref _allowControl, value); }
    /// To the VPN server over IPv6 first when the network has it (the cores fall back to IPv4 by themselves).
    public bool ServerIpv6First { get => _v6; set { if (Set(ref _v6, value)) Raise(nameof(ServerFamilyMode), nameof(ServerFamilyIndex)); } }
    /// Which family of address the server is reached over: "auto" (IPv6 first when the network has it, IPv4 as the fallback), "v4" (only IPv4) or "v6" (only IPv6): the strict ones never fall back, so a failure is the failure of THAT path.
    /// A file from before this setting has none: it is derived from the old switch (off meant «IPv4», which is what the person wanted when turning it off).
    string? _familyMode;
    public string ServerFamilyMode { get => _familyMode ?? (_v6 ? "auto" : "v4"); set { var v = value is "v4" or "v6" ? value : "auto"; if (Set(ref _familyMode, v)) { Raise(nameof(ServerFamilyIndex), nameof(Ipv6FirstOn)); if (_v6 != (v == "auto")) { _v6 = v == "auto"; Raise(nameof(ServerIpv6First)); } } } }
    /// «IPv6 к серверу первым» as a plain switch (on by default; the same name and default as on Android): on is the mode "auto", off is "v4". The strict «Только IPv6» is only in the list below it.
    [System.Text.Json.Serialization.JsonIgnore] public bool Ipv6FirstOn { get => ServerFamilyMode == "auto"; set => ServerFamilyMode = value ? "auto" : "v4"; }
    /// «Только IPv4 для приложений» (on by default; the same name and default as on Android): the programs get no IPv6 addresses of sites. Off takes the template's `ipv4_only` DNS strategy out of the plan; the tunnel has both families either way.
    bool _appsV4 = true; public bool AppsIpv4Only { get => _appsV4; set => Set(ref _appsV4, value); }   // the switch of 0.9.2-0.9.12, kept only to read older settings
    /// «Адреса для приложений» (owner via main 2026-12-03, V6): "auto" (default) = IPv6 for programs only where the server's row carries it (`zapret-row-caps`), "v4" = IPv4 only, "dual" = IPv4 and IPv6.
    /// An explicit choice always wins. Empty = never chosen: a person who had turned the old switch OFF keeps IPv4 and IPv6, everyone else gets «Авто».
    string _appsFamily = "";
    public string AppsFamily { get => _appsFamily.Length > 0 ? _appsFamily : (_appsV4 ? "auto" : "dual"); set { if (Set(ref _appsFamily, value ?? "")) Raise(nameof(AppsFamilyIndex)); } }
    [System.Text.Json.Serialization.JsonIgnore] public int AppsFamilyIndex { get => AppsFamily switch { "v4" => 1, "dual" => 2, _ => 0 }; set => AppsFamily = value switch { 1 => "v4", 2 => "dual", _ => "auto" }; }
    [System.Text.Json.Serialization.JsonIgnore] public int ServerFamilyIndex { get => ServerFamilyMode switch { "v4" => 1, "v6" => 2, _ => 0 }; set => ServerFamilyMode = value switch { 1 => "v4", 2 => "v6", _ => "auto" }; }
    // ---- Zapret (winws2): the preset for sites and the bypass of the VPN server itself, per kind of server ----
    string _zPreset = "", _zTcp = "alt9", _zQuic = "general_bf_32", _zWg = "general_bf_32", _zTcpCustom = "", _zQuicCustom = "", _zWgCustom = ""; bool _zAuto, _zTcpOn, _zQuicOn, _zWgOn, _zBypassOff;
    /// The preset winws2 runs for sites when Zapret is switched on.
    public string ZapretPreset { get => _zPreset; set => Set(ref _zPreset, value ?? ""); }
    /// Start Zapret for sites together with the app.
    public bool ZapretAutostart { get => _zAuto; set => Set(ref _zAuto, value); }
    /// The bypass of TCP VPN servers is OFF by default (owner 2026-12-18: «обход запрет надо по умолчанию везде выключать и включать только если реально не работает»); off, it is still put on a server
    /// whose tunnel does not answer without it and does with it (`ZapretService.TryBypassForSessionAsync`).
    public bool ZapretTcpEnabled { get => _zTcpOn; set => Set(ref _zTcpOn, value); }
    /// The one-time switch-off of 0.9.52 ran (installs of 0.9.0-0.9.51 had the bypass on by default).
    public bool ZapretBypassDefaultOff { get => _zBypassOff; set => Set(ref _zBypassOff, value); }
    public bool ZapretQuicEnabled { get => _zQuicOn; set => Set(ref _zQuicOn, value); }
    public bool ZapretWireguardEnabled { get => _zWgOn; set => Set(ref _zWgOn, value); }
    public string ZapretTcpStrategy { get => _zTcp; set => Set(ref _zTcp, value ?? ""); }
    public string ZapretQuicStrategy { get => _zQuic; set => Set(ref _zQuic, value ?? ""); }
    public string ZapretWireguardStrategy { get => _zWg; set => Set(ref _zWg, value ?? ""); }
    public string ZapretTcpCustom { get => _zTcpCustom; set => Set(ref _zTcpCustom, value ?? ""); }
    public string ZapretQuicCustom { get => _zQuicCustom; set => Set(ref _zQuicCustom, value ?? ""); }
    public string ZapretWireguardCustom { get => _zWgCustom; set => Set(ref _zWgCustom, value ?? ""); }
    public Kvn.Zapret.ZapretTargetSettings ZapretTargets() => new()
    {
        TcpProxyEnabled = _zTcpOn, QuicProxyEnabled = _zQuicOn, WireguardEnabled = _zWgOn, TcpStrategyId = _zTcp, QuicStrategyId = _zQuic, WireguardStrategyId = _zWg,
        TcpCustomArgs = _zTcpCustom, QuicCustomArgs = _zQuicCustom, WireguardCustomArgs = _zWgCustom,
    };
    bool _warp;
    /// WARP as the entry to our server (default off): the connection enters through Cloudflare WARP and the provider never sees the server address.
    public bool WarpEntry { get => _warp; set => Set(ref _warp, value); }
    bool _tourDone;
    /// The tour was walked or closed: it does not start by itself again.
    public bool TourDone { get => _tourDone; set => Set(ref _tourDone, value); }
    bool _shareLan = true, _shareNet;
    /// Give the update files to computers of the local network (on by default) and, only on the person's wish, over the internet.
    bool _autoUpd = true;
    /// Check for updates by itself (a minute after the start, then every six hours) and stage a file-level update in the background.
    public bool AutoUpdate { get => _autoUpd; set => Set(ref _autoUpd, value); }
    /// When a downloaded update is switched on (owner 2026-11-29): `next` at the next start (default), `now` restart as soon as it is ready, `login` only at the start made by the Windows sign-in, `check` only look, never download.
    string _updateMode = "next";
    public string UpdateMode { get => _updateMode; set { var v = value is "now" or "login" or "check" ? value : "next"; if (Set(ref _updateMode, v)) Raise(nameof(UpdateModeIndex)); } }
    [System.Text.Json.Serialization.JsonIgnore] public int UpdateModeIndex { get => _updateMode switch { "now" => 1, "login" => 2, "check" => 3, _ => 0 }; set => UpdateMode = value switch { 1 => "now", 2 => "login", 3 => "check", _ => "next" }; }
    /// While a tunnel is up the OTHER servers are checked through it (on by default): the provider then sees only the connected server, never a connection to a server being checked. The number includes the way to the connected server and is marked «из tunnel».
    bool _probeVia = true; public bool ProbeViaTunnel { get => _probeVia; set => Set(ref _probeVia, value); }
    public bool ShareUpdatesLan { get => _shareLan; set => Set(ref _shareLan, value); }
    public bool ShareUpdatesInternet { get => _shareNet; set => Set(ref _shareNet, value); }
    Dictionary<string, string> _slotPins = new();
    /// The server the user pinned for a service (slot id -> server id); a service without a pin takes the best free server.
    /// The lines whose word «loses connections» the person has answered (`MainVM.ShowDrops`).
    /// The last hint about a server without room: its case and when it was shown, unix ms (`MainVM.ShowFull`).
    string _fullTold = ""; public string FullTold { get => _fullTold; set => Set(ref _fullTold, value ?? ""); }
    List<string> _dropsTold = new(); public List<string> DropsTold { get => _dropsTold; set => Set(ref _dropsTold, value ?? new()); }
    public Dictionary<string, string> ServiceSlotPins { get => _slotPins; set => Set(ref _slotPins, value ?? new()); }
    Dictionary<string, string> _slotCountries = new();
    /// A country per service (slot id -> country code): «Авто» picks the service's own server only from that country (owner 2026-12-18).
    public Dictionary<string, string> ServiceSlotCountries { get => _slotCountries; set => Set(ref _slotCountries, value ?? new()); }
    List<Kvn.Slots.OwnApp> _ownApps = new();
    /// The programs the person added to the page «Сервисы» (`Kvn.Slots.OwnApps`); how each goes is in the config, as for the built-in services.
    public List<Kvn.Slots.OwnApp> OwnApps { get => _ownApps; set => Set(ref _ownApps, value ?? new()); }
    Dictionary<string, string> _launchPaths = new();
    /// Where the person's program of a service lives (found running, or chosen once): the button «Запустить через VPN» of the page «Сервисы» starts it from there.
    public Dictionary<string, string> ServiceLaunchPaths { get => _launchPaths; set => Set(ref _launchPaths, value ?? new()); }
    // ---- Masking ("Маскировка"): the document in the format shared with Android (schema, enabled, global, overrides); decisions live in Kvn.Masking ----
    string _mask = "";
    public string MaskingDocument { get => _mask; set => Set(ref _mask, value ?? ""); }
    public Kvn.Masking.MaskingSettings MaskingValue() => Kvn.Masking.Codec.DecodeText(_mask);
    /// Writes the settings, carrying over keys of the previous document that this build does not know (a rollback keeps what a newer build stored).
    public void SetMasking(Kvn.Masking.MaskingSettings value) => MaskingDocument = Kvn.Masking.Codec.EncodeText(value, _mask);
    /// Start with Windows (a scheduled task with the highest rights; see Autostart).
    public bool LaunchOnStartup { get => _launch; set => Set(ref _launch, value); }
    /// The master switch of everything the app does by itself with a connection (restart after a dropped core, after a network change, replacing a dead server).
    public bool AutoReconnect { get => _autoReconnect; set { if (Set(ref _autoReconnect, value)) Raise(nameof(ShowReconnectRules), nameof(ShowDeadServerRules)); } }
    /// What the page shows depends on what is on (owner 2026-12-01: a setting that works only under another switch is hidden while that one is off, otherwise the page is cluttered and hard to understand): the rules under «Переподключаться самому» ...
    [System.Text.Json.Serialization.JsonIgnore] public bool ShowReconnectRules => _autoReconnect;
    /// ... and the rules that need also «Менять мёртвый сервер».
    [System.Text.Json.Serialization.JsonIgnore] public bool ShowDeadServerRules => _autoReconnect && _autoSwitch;
    public bool ReconnectOnNetworkChange { get => _netChange; set => Set(ref _netChange, value); }
    /// Replace a DEAD server by the next one (never a slow one). A server the user chose by hand is not replaced after its first minute, unless `ReplaceHandPicked` allows it.
    public bool AutoSwitch { get => _autoSwitch; set { if (Set(ref _autoSwitch, value)) Raise(nameof(ShowDeadServerRules)); } }
    // The automatic ways the app acts by itself, each with its own switch and numbers (Settings → «Автоматика»; the defaults are what the app always did).
    int _cooldown = 60, _freshAnswer = 5, _freshWindow = 60, _maxLines = 3, _deadLink = 15, _naiveStart = 5, _amneziaStart = 8, _selfMin = 5, _selfMax = 12; bool _fastLeave = true, _startFallback = true, _smart = true, _selfPing = true, _passiveRtt = true, _returnToPick = true, _replaceHandPicked, _holdTraffic = true;
    /// Seconds between two automatic switches of the settled line (the anti-flutter).
    public int CooldownSeconds { get => _cooldown; set => Set(ref _cooldown, Math.Clamp(value, 10, 600)); }
    /// A line connected a moment ago that answers nothing through the tunnel is left at once.
    public bool FastLeave { get => _fastLeave; set => Set(ref _fastLeave, value); }
    public int FreshAnswerSeconds { get => _freshAnswer; set => Set(ref _freshAnswer, Math.Clamp(value, 2, 30)); }
    public int FreshWindowSeconds { get => _freshWindow; set => Set(ref _freshWindow, Math.Clamp(value, 15, 300)); }
    public int MaxLinesPerClick { get => _maxLines; set => Set(ref _maxLines, Math.Clamp(value, 1, 5)); }
    public int DeadLinkSeconds { get => _deadLink; set => Set(ref _deadLink, Math.Clamp(value, 5, 120)); }
    /// A line that does not come up is left for the next one, with a short wait while another line can be tried.
    public bool StartFallback { get => _startFallback; set => Set(ref _startFallback, value); }
    public int NaiveStartSeconds { get => _naiveStart; set => Set(ref _naiveStart, Math.Clamp(value, 2, 30)); }
    public int AmneziaStartSeconds { get => _amneziaStart; set => Set(ref _amneziaStart, Math.Clamp(value, 3, 40)); }
    /// After the app left the person's own server because it failed, it checks that server now and then and goes back to it once it answers (owner 2026-12-11).
    public bool ReturnToPick { get => _returnToPick; set => Set(ref _returnToPick, value); }
    /// A server the person chose by hand is replaced too once it went silent, not only in its first minute (issue 16: an own AmneziaWG server with paid lines as the reserve). Off by default (owner 2026-12-27).
    public bool ReplaceHandPicked { get => _replaceHandPicked; set => Set(ref _replaceHandPicked, value); }
    /// While the app moves the connection of the TUN mode from one server to another, the other programs wait instead of going out from the person's own address (owner 2026-12-27).
    public bool HoldTraffic { get => _holdTraffic; set => Set(ref _holdTraffic, value); }
    /// The smart check: a server that is slow under real demand, or whose YouTube cluster is dead, is left for a better one (needs «Менять мёртвый сервер»).
    public bool SmartSwitch { get => _smart; set => Set(ref _smart, value); }
    /// The connected server is measured now and then through its own connection (the ping of the connected server).
    public bool SelfPing { get => _selfPing; set => Set(ref _selfPing, value); }
    public int SelfPingMinMinutes { get => _selfMin; set => Set(ref _selfMin, Math.Clamp(value, 1, 120)); } public int SelfPingMaxMinutes { get => _selfMax; set => Set(ref _selfMax, Math.Clamp(value, 2, 240)); }
    /// «До сервера»: the round trip read from the Windows statistics of the tunnel's own connection (nothing is sent).
    public bool PassiveRtt { get => _passiveRtt; set => Set(ref _passiveRtt, value); }
    public bool SubscriptionsAutoUpdate { get => _subsAuto; set => Set(ref _subsAuto, value); }
    public bool SubscriptionsCheckOnStartup { get => _subsStartup; set => Set(ref _subsStartup, value); }
    /// How often the app looks which subscriptions are due, minutes (5..1440).
    public int SubscriptionsCheckMinutes { get => _subsMinutes; set => Set(ref _subsMinutes, Math.Clamp(value, 5, 1440)); }
    public static readonly int[] CheckMinuteChoices = { 5, 15, 30, 60, 180, 360, 720, 1440 };
    /// The position of the interval in the drop-down (the nearest choice for a value from an older file).
    public int SubscriptionsCheckIndex
    {
        get => Array.IndexOf(CheckMinuteChoices, CheckMinuteChoices.OrderBy(c => Math.Abs(c - _subsMinutes)).First());
        set { if (value >= 0 && value < CheckMinuteChoices.Length) { SubscriptionsCheckMinutes = CheckMinuteChoices[value]; Raise(); } }
    }
}

public sealed class DiagStep : Obs
{
    string _status = "pending", _detail = "";
    public string Name { get; set; } = "";
    public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(Glyph)); } }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string Glyph => _status switch { "ok" => "\uE73E", "warn" => "\uE7BA", "running" => "\uE895", "skip" => "\uE738", _ => "\uE739" };
}

/// The words of an ended subscription, the same on the panel, on the page of the subscriptions and in the Android app.
public static class RenewalWords
{
    public const string Title = "Подписка закончилась", Hint = "Серверы и избранное сохранены. После оплаты всё вернётся само";
    /// The payment in the bot, or the cabinet when nothing on this PC opens `tg:` links.
    public static string PageOf(Kvn.Services.StoredSubscription s) => (TelegramInstalled() || s.RenewWebUrl.Length == 0) && s.RenewUrl.Length > 0 ? s.RenewUrl : s.RenewWebUrl.Length > 0 ? s.RenewWebUrl : Kvn.Services.SubscriptionEndedException.Cabinet;
    static bool TelegramInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"tg\shell\open\command"); return key?.GetValue(null) is string { Length: > 0 }; } catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }
}

/// Opens a provider's web link in the default browser; anything but an absolute http(s) address is ignored.
public static class ExternalLink
{
    public static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
    public static void Open(string url)
    {
        if (!IsWeb(url)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
