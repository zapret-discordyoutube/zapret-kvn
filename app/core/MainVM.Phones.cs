using Kvn.Services;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// A phone in the list of the «Раздать VPN» page.
public sealed record PhoneRow(string Name, string Detail, Cmd ShowQr, Cmd Remove);

/// Phones that use this PC's VPN (owner 2026-12-17): «Добавить телефон» hands out a login as a QR code (`socks5://`), Zapret KVN on the phone scans it and the PC is a server in its list.
/// The rules live in `PhoneShare`; this part only keeps the settings, the card and the core in step.
public sealed partial class MainVM
{
    IReadOnlyList<PhoneRow> _phoneRows = Array.Empty<PhoneRow>(); byte[]? _phoneQr; string _phoneQrTitle = "", _phoneQrNote = "", _phoneLink = "";

    /// The phones paired with this PC, for the card.
    public IReadOnlyList<PhoneRow> PhoneRows { get => _phoneRows; private set { _phoneRows = value; Raise(); Raise(nameof(HasPhones)); } }
    public bool HasPhones => _phoneRows.Count > 0;
    /// The QR code on show (PNG bytes, never on disk: it carries the phone's password); null = hidden.
    public byte[]? PhoneQrPng { get => _phoneQr; private set { _phoneQr = value; Raise(); Raise(nameof(PhoneQrVisible)); } }
    public bool PhoneQrVisible => _phoneQr is not null;
    public string PhoneQrTitle { get => _phoneQrTitle; private set { _phoneQrTitle = value; Raise(); } }
    public string PhoneQrNote { get => _phoneQrNote; private set { _phoneQrNote = value; Raise(); } }

    /// How many phones there are and how many the tariff still allows.
    public string PhonesHint
    {
        get
        {
            int paired = Cfg.SharedPhones.Count; var devices = _lib.State.PhoneShareDevices;
            var head = paired == 0 ? "Телефонов пока нет" : $"Телефонов: {paired}";
            if (devices is not { } limit) return head + ". На телефоне: Zapret KVN → Добавить → Сканировать QR-код";
            var room = PhoneShare.Room(paired, devices) ?? 0;
            return $"{head}. Тариф: {limit} устройств вместе с этим компьютером, можно добавить ещё {room}";
        }
    }

    /// The «Раздать VPN» page.
    public ShareVM Share { get; private set; } = null!;

    void WirePhones()
    {
        Share = new ShareVM(Cfg, _conn, t => ShowToast(t), (level, text) => Log(level, "lan", text), text => CopyRequested?.Invoke(text), _post, () => ReconnectToSelected());
        _conn.ConnectionsRead += (_, _, _) => Share.OnConnectionsRead();
        // Read at every connect (off the window thread): only the settings are read here, the spare is made on the window thread (`EnsurePhoneSpare`).
        _conn.PhoneLogins = () => Share.On ? PhoneShare.CoreLogins(Cfg.SharedPhones, Cfg.PhoneSpare, _lib.State.PhoneShareDevices) : Array.Empty<(string, string)>();
        _conn.RequestedPhonesPort = Cfg.PhonesPort;
        EnsurePhoneSpare(); RefreshPhones();
    }

    void EnsurePhoneSpare() { if (Cfg.PhoneSpare is null) Cfg.PhoneSpare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow); }

    void RefreshPhones()
    {
        PhoneRows = Cfg.SharedPhones.Select(p => new PhoneRow(p.Name, "добавлен " + DateTimeOffset.FromUnixTimeSeconds(p.AddedAt).LocalDateTime.ToString("dd.MM.yyyy HH:mm"),
            new Cmd(() => ShowPhoneQr(p)), new Cmd(() => RemovePhone(p)))).ToList();
        Raise(nameof(PhonesHint));
    }

    /// After a connect: the core may have had to take another port for the phones (the one in their codes was busy). The new one is kept, and the person is told the phones need new codes.
    void OnPhonesConnected()
    {
        Share.OnConnected();
        int port = _conn.PhonesPort; if (port <= 0 || port == Cfg.PhonesPort) return;
        bool hadPhones = Cfg.SharedPhones.Count > 0; Cfg.PhonesPort = port; _conn.RequestedPhonesPort = port;
        Log("WARN", "lan", $"Порт для телефонов занят, взят {port}");
        if (hadPhones) ShowToast($"Порт для телефонов сменился на {port}: покажите телефонам QR-код ещё раз");
    }

    public Cmd AddPhoneCmd => new(() =>
    {
        int paired = Cfg.SharedPhones.Count; var devices = _lib.State.PhoneShareDevices;
        if (!PhoneShare.CanPair(paired, devices)) { ShowToast($"Тариф позволяет {devices} устройств вместе с этим компьютером: удалите телефон, чтобы добавить новый"); return; }
        if (!Share.On) Share.On = true;   // the phones reach the PC through the same opening in the firewall
        EnsurePhoneSpare();
        var phone = Cfg.PhoneSpare! with { Name = PhoneShare.NextName(Cfg.SharedPhones), AddedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        Cfg.SharedPhones = Cfg.SharedPhones.Append(phone).ToList(); Cfg.PhoneSpare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow);
        Log("INFO", "lan", $"Добавлен телефон «{phone.Name}»"); RefreshPhones(); ShowPhoneQr(phone);
    });

    void ShowPhoneQr(SharedPhone phone)
    {
        var address = LanFirewall.LanAddresses(_conn.TunInterface).FirstOrDefault();
        if (address is null) { ShowToast("Компьютер не подключён к домашней сети: телефону не к чему подключаться"); return; }
        int port = _conn.PhonesPort > 0 ? _conn.PhonesPort : Cfg.PhonesPort;
        _phoneLink = PhoneShare.Link(address, port, phone, "Компьютер " + Environment.MachineName);
        PhoneQrTitle = $"{phone.Name}: отсканируйте в Zapret KVN на телефоне (Добавить → Сканировать QR-код)";
        bool live = _conn.State == LinkState.On && _conn.ActivePhoneUsers.Contains(phone.User);
        PhoneQrNote = live ? $"Телефон подключится к этому компьютеру ({address}, порт {port}). Компьютер должен быть включён и подключён к VPN"
            : _conn.State == LinkState.On ? "Заработает после переподключения VPN на этом компьютере" : "Заработает, когда этот компьютер подключится к VPN";
        PhoneQrPng = QrCode.Encode(_phoneLink).ToPng();
    }

    public Cmd HidePhoneQrCmd => new(() => { PhoneQrPng = null; _phoneLink = ""; });
    public Cmd CopyPhoneLinkCmd => new(() => { if (_phoneLink.Length == 0) return; CopyRequested?.Invoke(_phoneLink); ShowToast("Ссылка для телефона скопирована"); });

    void RemovePhone(SharedPhone phone)
    {
        Cfg.SharedPhones = Cfg.SharedPhones.Where(p => p.User != phone.User).ToList(); PhoneQrPng = null; _phoneLink = "";
        Log("INFO", "lan", $"Телефон «{phone.Name}» удалён"); RefreshPhones();
        ShowToast(_conn.State == LinkState.On ? $"«{phone.Name}» отключится при следующем подключении VPN" : $"«{phone.Name}» удалён");
    }
}
