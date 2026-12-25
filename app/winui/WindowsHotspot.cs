using Kvn.Core;
using Windows.Devices.Radios;
using Windows.Devices.WiFiDirect;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
namespace Spike;

/// The Wi-Fi access point of this PC behind `IHotspot`. It is our own (Wi-Fi Direct with ordinary Wi-Fi clients), not the «Мобильный хот-спот» of Windows: that one always takes the network card as its way out and refuses any other
/// (measured on the owner's PC on 2026-12-24), and beside a TUN this sends the devices past the VPN and stops the VPN of the PC. Ours has no internet of its own; `HotspotRoute` leads it into the TUN or to the card.
/// It lives as long as the program does. The name and the password are the ones Windows keeps for its hotspot, so a device that knows that network joins this one too; the app does not change them and never writes them to the journal.
sealed class WindowsHotspot : IHotspot
{
    readonly object _gate = new(); readonly List<WiFiDirectDevice> _devices = new(); readonly SemaphoreSlim _switching = new(1, 1);
    WiFiDirectAdvertisementPublisher? _publisher; WiFiDirectConnectionListener? _listener; Radio? _radio; Guid? _served; (string Name, string Password)? _network; Action? _changed, _refused; Action<string>? _said; Kvn.Services.Sharing.JoinRefusals? _refusals;

    public Guid? Served { get { lock (_gate) return _served; } }
    public Action? Changed { set => _changed = value; }
    public Action<string>? Said { set => _said = value; }
    public Action? Refused { set => _refused = value; }

    /// The hotspot of Windows as it is set up: the source of the name and the password, and the one to turn off before ours starts.
    static NetworkOperatorTetheringManager? Manager(out string why)
    {
        why = "";
        var profiles = NetworkInformation.GetConnectionProfiles().Append(NetworkInformation.GetInternetConnectionProfile()).Where(p => p?.NetworkAdapter is not null && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None).ToList();
        var gateways = Kvn.Cores.NetworkAdapters.All().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && Kvn.Cores.NetworkAdapters.Properties(n)?.GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)) == true)
            .Select(n => n.Id.Trim('{', '}').ToLowerInvariant()).ToHashSet();
        string Id(ConnectionProfile p) => p.NetworkAdapter.NetworkAdapterId.ToString("D").ToLowerInvariant();
        var chosen = Kvn.Services.Sharing.HotspotUplink.Pick(profiles.Select(p => new Kvn.Services.Sharing.UplinkCandidate(Id(p), p.NetworkAdapter.IanaInterfaceType, gateways.Contains(Id(p)), p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess)));
        var profile = chosen is null ? null : profiles.First(p => Id(p) == chosen.Adapter);
        if (profile is null) { why = "Компьютер не подключён к интернету"; return null; }
        var can = NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile);
        if (can != TetheringCapability.Enabled) { why = can == TetheringCapability.DisabledByHardwareLimitation ? "У этого компьютера нет Wi-Fi, который умеет раздавать сеть" : "Windows не разрешает точку доступа на этом компьютере"; return null; }
        return NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
    }

    /// Windows refused with an exception. Its text may be empty (seen on win10, a machine with no Wi-Fi at all), so the cause is looked up: no wireless adapter, otherwise the text or at least the code.
    static string Refusal(string what, Exception e)
    {
        if (!Kvn.Cores.NetworkAdapters.All().Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)) return "На этом компьютере нет Wi-Fi или он отключён, раздать сеть нельзя";
        return what + (string.IsNullOrWhiteSpace(e.Message) ? $" (код 0x{e.HResult:X8})" : ": " + e.Message.Trim());
    }
    static bool Expected(Exception e) => e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    public Task<HotspotState> ReadAsync() => Task.Run(() =>
    {
        try
        {
            string why = ""; if (Served is null && Manager(out why) is { } m) { var c = m.GetCurrentAccessPointConfiguration(); if (c.Ssid.Length > 0 && c.Passphrase.Length >= 8) _network = (c.Ssid, c.Passphrase); else why = "Задайте имя и пароль сети в параметрах Windows: «Мобильный хот-спот»"; }
            if (_network is not { } network) return HotspotState.None with { Why = why };   // known once, it stays known: for some seconds after a connect Windows names no network with internet
            return new HotspotState(true, "", Served is not null, network.Name, network.Password, Clients());
        }
        catch (Exception e) when (Expected(e)) { return HotspotState.None with { Why = Refusal("Windows не отвечает о точке доступа", e) }; }
    });

    List<string> Clients()
    {
        WiFiDirectDevice[] now; lock (_gate) now = _devices.ToArray(); var names = new List<string>();
        foreach (var d in now) try { if (d.ConnectionStatus == WiFiDirectConnectionStatus.Connected) names.Add(d.GetConnectionEndpointPairs().Select(p => p.RemoteHostName?.DisplayName).FirstOrDefault(a => !string.IsNullOrEmpty(a)) ?? "устройство"); } catch (Exception e) when (Expected(e) || e is ObjectDisposedException) { }
        return names;
    }

    /// Off the window's thread, as the reading: the objects of WinRT belong to the thread that made them, and on the window's thread the rest after the `await` touched them from another one
    /// («marshalled for a different thread», found on the owner's PC on 2026-12-22).
    public Task<string> SwitchAsync(bool on) => Task.Run(async () =>
    {
        await _switching.WaitAsync().ConfigureAwait(false);
        try { if (!on) { await StopAsync().ConfigureAwait(false); return ""; } if (Served is not null) return ""; var error = await StartAsync().ConfigureAwait(false); if (error.Length > 0) await StopAsync().ConfigureAwait(false); return error; }
        catch (Exception e) when (Expected(e)) { try { await StopAsync().ConfigureAwait(false); } catch (Exception x) when (Expected(x)) { } return Refusal("Windows не смогла переключить точку доступа", e); }
        finally { _switching.Release(); }
    });

    static HashSet<string> Up() => Kvn.Cores.NetworkAdapters.All().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up).Select(n => n.Id).ToHashSet();

    async Task<string> StartAsync()
    {
        if (Manager(out var why) is { } m) { if (m.TetheringOperationalState != TetheringOperationalState.Off) await m.StopTetheringAsync(); } if (_network is not { } network) return why.Length > 0 ? why : "Windows не называет имя и пароль сети";
        // the radio may be off in Windows («Wi-Fi: Откл.»), and then the access point ends at once with «Aborted, Success»; it goes back off with the access point
        foreach (var r in await Radio.GetRadiosAsync()) if (r.Kind == RadioKind.WiFi && r.State != RadioState.On)
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed || await r.SetStateAsync(RadioState.On) != RadioAccessStatus.Allowed) return "Wi-Fi на этом компьютере выключен. Включите его в параметрах Windows и попробуйте ещё раз";
            _radio = r; _said?.Invoke("Wi-Fi на компьютере был выключен, включён на время раздачи");
        }
        var before = Up(); WiFiDirectError? ended = null;
        // a radio that has just been turned on may not be ready yet: the network ends at once and is asked for again (until 2026-12-24 every such start waited 1.5 s first)
        for (int attempt = 0; attempt < (_radio is null ? 1 : 8); attempt++)
        {
            if (attempt > 0) await Task.Delay(400).ConfigureAwait(false);
            if (await RaiseAsync(network, before).ConfigureAwait(false) is not { } end) { if (Served is not null) { WatchRefusals(); return ""; } break; }
            ended = end;
        }
        return ended == WiFiDirectError.RadioNotAvailable ? "Wi-Fi на этом компьютере выключен. Включите его в параметрах Windows и попробуйте ещё раз" : "Windows не смогла включить точку доступа" + (ended is { } e && e != WiFiDirectError.Success ? $" ({e})" : "");
    }

    void WatchRefusals() { var watch = Kvn.Services.Sharing.JoinRefusals.Watch(() => { if (Served is not null) _refused?.Invoke(); }, out var why); if (watch is null) _said?.Invoke($"журнал Wi-Fi не читается ({why}): о неудачных попытках войти не узнаю"); KeepWatch(watch); }
    void KeepWatch(Kvn.Services.Sharing.JoinRefusals? next) { Kvn.Services.Sharing.JoinRefusals? old; lock (_gate) { old = _refusals; _refusals = next; } old?.Dispose(); }

    /// One try: null = the network is up (`Served`) or did not come in 15 s, otherwise what Windows ended it with.
    async Task<WiFiDirectError?> RaiseAsync((string Name, string Password) network, HashSet<string> before)
    {
        var listener = new WiFiDirectConnectionListener(); listener.ConnectionRequested += OnConnectionRequested; var publisher = new WiFiDirectAdvertisementPublisher(); var ended = new TaskCompletionSource<WiFiDirectError>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) { if (_listener is { } old) old.ConnectionRequested -= OnConnectionRequested; _listener = listener; _publisher = publisher; }
        publisher.StatusChanged += (p, a) => { if (a.Status is WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped) { if (Served is not null) _said?.Invoke($"Windows закончила раздачу ({a.Status}, {a.Error})"); ended.TrySetResult(a.Error); OnEnded(p); } };
        var ad = publisher.Advertisement; ad.IsAutonomousGroupOwnerEnabled = true; ad.LegacySettings.IsEnabled = true; ad.LegacySettings.Ssid = network.Name; ad.LegacySettings.Passphrase = new Windows.Security.Credentials.PasswordCredential { Password = network.Password };
        publisher.Start();
        for (int k = 0; k < 150 && !ended.Task.IsCompleted; k++)
        {
            await Task.Delay(100).ConfigureAwait(false);
            var adapter = Kvn.Cores.NetworkAdapters.All().FirstOrDefault(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && !before.Contains(n.Id) && n.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase));
            if (adapter is not null) { lock (_gate) _served = Guid.Parse(adapter.Id); return null; }
        }
        return ended.Task.IsCompleted ? ended.Task.Result : null;
    }

    async Task StopAsync()
    {
        KeepWatch(null); WiFiDirectAdvertisementPublisher? publisher; WiFiDirectDevice[] devices; Radio? radio;
        lock (_gate) { publisher = _publisher; radio = _radio; devices = _devices.ToArray(); if (_listener is { } l) l.ConnectionRequested -= OnConnectionRequested; _listener = null; _publisher = null; _radio = null; _served = null; _devices.Clear(); }
        foreach (var d in devices) try { d.Dispose(); } catch (Exception e) when (Expected(e)) { }
        try { if (publisher?.Status == WiFiDirectAdvertisementPublisherStatus.Started) publisher.Stop(); } catch (Exception e) when (Expected(e)) { }
        if (radio is not null) { await Task.Delay(1000).ConfigureAwait(false); await radio.SetStateAsync(RadioState.Off); }
    }

    /// Windows ended it (sleep, the radio turned off, the driver): said to the page at once.
    void OnEnded(WiFiDirectAdvertisementPublisher publisher) { bool was; lock (_gate) { if (!ReferenceEquals(publisher, _publisher) && _publisher is not null) return; was = _served is not null; _served = null; _devices.Clear(); } if (was) _changed?.Invoke(); }

    /// Every device has to be let in by the program: Windows has checked the password already.
    async void OnConnectionRequested(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs args)
    {
        try
        {
            _said?.Invoke("устройство подключается"); using var request = args.GetConnectionRequest(); var device = await WiFiDirectDevice.FromIdAsync(request.DeviceInformation.Id); if (device is null) { _said?.Invoke("устройство не подключилось: Windows его не отдала"); return; }
            device.ConnectionStatusChanged += (d, _) => { if (d.ConnectionStatus == WiFiDirectConnectionStatus.Disconnected) { lock (_gate) _devices.Remove(d); _said?.Invoke("устройство отключилось"); } _changed?.Invoke(); };
            lock (_gate) _devices.Add(device); _said?.Invoke("устройство подключено"); _changed?.Invoke();
        }
        catch (Exception e) when (Expected(e)) { _said?.Invoke($"устройство не подключилось (0x{e.HResult:X8})"); }   // it left before it was let in
    }
}