using Kvn.Core;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
namespace Spike;

/// The Wi-Fi hotspot of Windows itself (the «Мобильный хот-спот» of its Settings) behind `IHotspot`. It shares the connection of the real network adapter, not of the TUN: the packets of the devices are forwarded by
/// the routing table of the PC, and while the TUN mode is on that table leads them into the tunnel. The name and the password are the ones Windows keeps; the app does not change them and never writes them to the journal.
sealed class WindowsHotspot : IHotspot
{
    static NetworkOperatorTetheringManager? Manager(out string why)
    {
        why = "";
        var profiles = NetworkInformation.GetConnectionProfiles().Append(NetworkInformation.GetInternetConnectionProfile()).Where(p => p?.NetworkAdapter is not null && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None).ToList();
        var gateways = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any)))
            .Select(n => n.Id.Trim('{', '}').ToLowerInvariant()).ToHashSet();
        string Id(ConnectionProfile p) => p.NetworkAdapter.NetworkAdapterId.ToString("D").ToLowerInvariant();
        // the TUN adapter is never shared: its IANA type is 53 («proprietary virtual»)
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
        if (!System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)) return "На этом компьютере нет Wi-Fi или он отключён, раздать сеть нельзя";
        return what + (string.IsNullOrWhiteSpace(e.Message) ? $" (код 0x{e.HResult:X8})" : ": " + e.Message.Trim());
    }

    public Task<HotspotState> ReadAsync() => Task.Run(() =>
    {
        try
        {
            if (Manager(out var why) is not { } m) return HotspotState.None with { Why = why };
            var c = m.GetCurrentAccessPointConfiguration(); bool on = m.TetheringOperationalState == TetheringOperationalState.On;
            var clients = on ? m.GetTetheringClients().Select(t => t.HostNames.Select(h => h.DisplayName).FirstOrDefault(n => !System.Net.IPAddress.TryParse(n, out _)) ?? t.HostNames.FirstOrDefault()?.DisplayName ?? t.MacAddress).ToList() : new List<string>();
            return new HotspotState(true, "", on, c.Ssid, c.Passphrase, clients);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException) { return HotspotState.None with { Why = Refusal("Windows не отвечает о точке доступа", e) }; }
    });

    /// Off the window's thread, as the reading: the objects of WinRT belong to the thread that made them, and on the window's thread the rest after the `await` touched them from another one
    /// («marshalled for a different thread», found on the owner's PC on 2026-12-22).
    public Task<string> SwitchAsync(bool on) => Task.Run(async () =>
    {
        try
        {
            if (Manager(out var why) is not { } m) return why;
            var r = on ? await m.StartTetheringAsync() : await m.StopTetheringAsync();
            return r.Status switch
            {
                TetheringOperationStatus.Success => "", TetheringOperationStatus.WiFiDeviceOff => "Wi-Fi на этом компьютере выключен. Включите его в параметрах Windows и попробуйте ещё раз",
                TetheringOperationStatus.OperationInProgress => "Windows ещё занята прошлым переключением, попробуйте через несколько секунд",
                _ => "Windows не смогла переключить точку доступа" + (string.IsNullOrWhiteSpace(r.AdditionalErrorMessage) ? "" : ": " + r.AdditionalErrorMessage),
            };
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException) { return Refusal("Windows не смогла переключить точку доступа", e); }
    });
}
