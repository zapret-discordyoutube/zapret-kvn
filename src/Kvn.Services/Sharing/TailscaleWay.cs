using System.Diagnostics;
using System.Net.NetworkInformation;
using Kvn.Cores;
namespace Kvn.Services.Sharing;

/// The straight way of the ordinary Tailscale to a computer of the same home network while our TUN runs (2026-12-24). Tailscale binds its socket to the adapter of the default route, our TUN. The core turns the IPv4 forwarding of the TUN
/// on, and with it Windows ignores such a binding: the packet left by the network card under the address of the TUN, nobody could answer it, and two computers in one room talked through a relay (336 ms; 2 ms with the forwarding off,
/// captured on win10). The forwarding of the TUN is needed only by a connection sharing of Windows, so it goes off when Tailscale runs and nobody is served through the TUN.
public sealed class TailscaleWay(Func<string?> tun, Func<bool> shared, Action<string> log)
{
    int _watching, _asked;

    /// After every connect. Tailscale may be started later and the core may make the adapter anew: both change an address of the PC.
    public void Watch()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (Interlocked.Exchange(ref _watching, 1) == 0) NetworkChange.NetworkAddressChanged += (_, _) => _ = SoonAsync();
        _ = SoonAsync();
    }

    async Task SoonAsync()
    {
        int asked = Interlocked.Increment(ref _asked); if (tun() is null) return;
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false); if (asked != _asked || tun() is not { } name) return;
        try
        {
            if (!Runs() || shared()) return;
            var adapter = NetworkAdapters.All().FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); if (adapter is null || NetworkAdapters.IPv4Index(adapter) is not { } index) return;
            if (AdapterForwarding.Switch(index, false, false)) log("TUN: рядом работает Tailscale, пересылка пакетов на адаптере выключена, чтобы компьютеры дома соединялись напрямую");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log("TUN: прямой путь для Tailscale не настроен: " + e.Message); }   // the VPN does not depend on it
    }

    static bool Runs() { var found = Process.GetProcessesByName("tailscaled"); foreach (var p in found) p.Dispose(); return found.Length > 0; }
}
