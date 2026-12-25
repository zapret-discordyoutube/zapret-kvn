using Kvn.Services;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// A phone added by the old code (`socks5://`, until 1.0.15): it goes on using the VPN of this PC, but cannot command it.
public sealed record PhoneRow(string Name, string Detail, Cmd Remove);

/// Phones that use this PC's VPN (owner 2026-12-17): each has a login of its own on the phones' port. Since 2026-12-24 a phone gets it over the device link (`share.login`, MainVM.Link), and the PC shows one code, that of the pairing.
/// The rules live in `PhoneShare`; this part only keeps the settings, the card and the core in step.
public sealed partial class MainVM
{
    IReadOnlyList<PhoneRow> _phoneRows = Array.Empty<PhoneRow>(); 

    /// The phones of the old code: the ones with a paired device are in the list of the devices.
    public IReadOnlyList<PhoneRow> PhoneRows { get => _phoneRows; private set { _phoneRows = value; Raise(); Raise(nameof(HasPhones)); } }
    public bool HasPhones => _phoneRows.Count > 0;
    /// The half of the page «Устройства» that gives the VPN of this PC away.
    public ShareVM Share { get; private set; } = null!;

    void WirePhones()
    {
        Share = new ShareVM(Cfg, _conn, t => ShowToast(t), (level, text) => Log(level, "lan", text), text => CopyRequested?.Invoke(text), _post, () => ReconnectToSelected());
        _conn.ConnectionsRead += (_, _, _) => Share.OnConnectionsRead();
        // Read at every connect (off the window thread): only the settings are read here, the spare is made on the window thread (`EnsurePhoneSpare`).
        // With a paired device the core keeps the port ready, so the device gets the internet without a new connection; from outside it is closed by the firewall until the sharing is on. Whoever has switched the sharing off keeps the port closed.
        _conn.PhoneLogins = () => Share.On || Cfg.ShareVpn is null && Devices is { HasPeers: true } ? PhoneShare.CoreLogins(Cfg.SharedPhones, Cfg.PhoneSpare, _lib.State.PhoneShareDevices) : Array.Empty<(string, string)>();
        _conn.RequestedPhonesPort = Cfg.PhonesPort;
        EnsurePhoneSpare(); RefreshPhones();
        Share.DoorAllowed = _persist; if (Cfg.TvDns) _ = Share.ApplyDoorAsync();
    }

    void EnsurePhoneSpare() { if (Cfg.PhoneSpare is null) Cfg.PhoneSpare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow); }

    public void RefreshPhones()
    {
        PhoneRows = Cfg.SharedPhones.Where(p => p.Peer.Length == 0).Select(p => new PhoneRow(p.Name, "добавлен " + DateTimeOffset.FromUnixTimeSeconds(p.AddedAt).LocalDateTime.ToString("dd.MM.yyyy HH:mm"), new Cmd(() => RemovePhone(p)))).ToList();
    }

    /// After a connect: the core may have had to take another port for the phones (the one in their codes was busy). The new one is kept, and the person is told the phones need new codes.
    void OnPhonesConnected()
    {
        Share.OnConnected();
        int port = _conn.PhonesPort; if (port <= 0 || port == Cfg.PhonesPort) return;
        bool hadPhones = Cfg.SharedPhones.Count > 0; Cfg.PhonesPort = port; _conn.RequestedPhonesPort = port;
        Log("WARN", "lan", $"Порт для телефонов занят, взят {port}");
        if (hadPhones) ShowToast($"Порт для телефонов сменился на {port}: нажмите на телефонах «Выходить в интернет через этот компьютер» ещё раз");
    }

    void RemovePhone(SharedPhone phone)
    {
        Cfg.SharedPhones = Cfg.SharedPhones.Where(p => p.User != phone.User).ToList();
        Log("INFO", "lan", $"Телефон «{phone.Name}» удалён"); RefreshPhones();
        ShowToast(_conn.State == LinkState.On ? $"«{phone.Name}» отключится при следующем подключении VPN" : $"«{phone.Name}» удалён");
    }
}
