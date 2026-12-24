using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Kvn.Cores;
namespace Kvn.Services.Sharing;

public sealed record RouteAdapter(Guid Id, int Index);

/// The networks of this PC as the hotspot route needs them; Windows behind `WindowsHotspotNetworks`, a list of recorded states in a test.
public interface IHotspotNetworks
{
    RouteAdapter? Tun(string name);
    /// The adapter this PC goes to the internet by without the VPN.
    RouteAdapter? Card();
    /// The adapter Windows serves its devices on now: ours, or the one of its own Mobile Hotspot.
    Guid? Serving();
    IReadOnlyList<SharedConnection> Shared();
    void Share(Guid way, Guid served);
    void StopSharing();
    bool Forwards(int index);
    /// True when it was on.
    bool StopForwarding(int index);
}

public enum HotspotRouteResult { Nothing, Kept, ToTun, ToCard }

/// Where the devices of our access point go out: the TUN while it runs, otherwise the network card. The card must not be the way out beside a TUN; measured on the owner's PC on 2026-12-23 with the Mobile Hotspot of Windows, which
/// always takes the card: the devices go past the VPN, and the forwarding Windows turns on at the card sends the core's own connections back into the TUN, so the VPN of the PC goes silent. The TUN is a new adapter at every
/// connect: `Apply` is called after each one, and whenever an address of the PC changes. While the VPN reconnects the way out stays closed: the devices wait and do not go out without the VPN.
public sealed class HotspotRoute(IHotspotNetworks networks)
{
    readonly object _gate = new(); bool _ours, _leads; int _opened;

    /// `served`: the adapter of the access point. `tun`: the name of the running TUN adapter, null = the VPN is off or in the proxy mode.
    public HotspotRouteResult Apply(Guid served, string? tun)
    {
        lock (_gate)
        {
            var card = networks.Card(); if ((tun is null ? card : networks.Tun(tun)) is not { } way) return HotspotRouteResult.Nothing;   // between two connections, or no network at all; the next change of an address calls again
            var shared = networks.Shared(); bool already = shared.Any(s => s.Side == WindowsSharing.Public && s.Id == way.Id) && shared.Any(s => s.Side == WindowsSharing.Private && s.Id == served);
            if (!already) { _ours = true; if (tun is null && !networks.Forwards(way.Index)) _opened = way.Index; networks.Share(way.Id, served); }
            _ours = _leads = true; if (tun is not null && card is not null) networks.StopForwarding(card.Index);
            return already ? HotspotRouteResult.Kept : tun is null ? HotspotRouteResult.ToCard : HotspotRouteResult.ToTun;
        }
    }

    /// Devices go out through the TUN now. It waits for an `Apply` that is under way.
    public bool Leads { get { lock (_gate) return _leads; } }

    /// A TUN is about to end or to start. To end: Windows is told while the adapter still exists, a way out that vanishes leaves a mark behind and the next sharing is refused (`WindowsSharing`). To start: the card must not forward any more,
    /// else the new TUN is silent until the way out has moved (7 s, measured on 2026-12-24). The devices stay on the access point and wait for the next `Apply`.
    public void LetGo() { lock (_gate) { if (!_leads) return; _leads = false; networks.StopSharing(); CloseCard(); } }
    void CloseCard() { if (_opened > 0) networks.StopForwarding(_opened); _opened = 0; }

    /// The access point goes off: nothing keeps pointing at an adapter that will be gone. A sharing the person has set up in Windows is not ours and stays.
    /// Windows leaves the IPv6 forwarding of the card on after the sharing (found on 2026-12-24), and with it the next TUN of this PC is silent: what the sharing has turned on goes off here.
    public void Release() { lock (_gate) { if (_ours) networks.StopSharing(); _ours = _leads = false; CloseCard(); } }

    /// The last run of the program ended without `Release` (a crash, the power): the same clean-up, before anything of ours runs.
    public void CleanUp() { lock (_gate) { if (_ours) return; networks.StopSharing(); if (networks.Card() is { } card) networks.StopForwarding(card.Index); } }

    /// The Mobile Hotspot of Windows itself is on (turned on in its settings, not here).
    public bool WindowsServes(Guid? ours) => networks.Serving() is { } id && id != ours;
}

public sealed class WindowsHotspotNetworks : IHotspotNetworks
{
    /// The address Windows gives itself on the network it serves.
    static readonly IPAddress Served = IPAddress.Parse("192.168.137.1");

    static IEnumerable<NetworkInterface> Up() => NetworkAdapters.All().Where(n => n.OperationalStatus == OperationalStatus.Up);
    static RouteAdapter? Adapter(NetworkInterface? n) => n is not null && NetworkAdapters.IPv4Index(n) is { } index ? new(Guid.Parse(n.Id), index) : null;   // adapters come and go here all the time

    public RouteAdapter? Tun(string name) => Adapter(Up().FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
    public RouteAdapter? Card() => Adapter(Up().Where(n => (int)n.NetworkInterfaceType is 6 or 71).Where(n => NetworkAdapters.Properties(n)?.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) == true).OrderBy(n => (int)n.NetworkInterfaceType).FirstOrDefault());
    public Guid? Serving() => Adapter(Up().FirstOrDefault(n => NetworkAdapters.Properties(n)?.UnicastAddresses.Any(a => a.Address.Equals(Served)) == true))?.Id;
    public IReadOnlyList<SharedConnection> Shared() => WindowsSharing.Read();
    public void Share(Guid way, Guid served)
    {
        WindowsSharing.Share(way, served);
        if (Up().FirstOrDefault(n => Guid.Parse(n.Id) == way) is { } adapter && NetworkAdapters.IPv4Index(adapter) is { } index) AdapterForwarding.Switch(index, false, true);   // `TailscaleWay` may have switched it off at the TUN
    }
    public void StopSharing() => WindowsSharing.Off();
    public bool Forwards(int index) => AdapterForwarding.Read(index, false) == true || AdapterForwarding.Read(index, true) == true;
    public bool StopForwarding(int index) => AdapterForwarding.Switch(index, false, false) | AdapterForwarding.Switch(index, true, false);
}
