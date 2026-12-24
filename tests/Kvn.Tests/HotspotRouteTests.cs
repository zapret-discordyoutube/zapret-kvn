using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// The states are the ones read on the owner's PC on 2026-12-23 and 24: a Hyper-V switch as the network card, an access point of our own, a TUN that is a new adapter at every connect. Names only, no addresses.
public class HotspotRouteTests
{
    static readonly RouteAdapter Card = new(Guid.Parse("11111111-0000-0000-0000-000000000001"), 26), Spot = new(Guid.Parse("22222222-0000-0000-0000-000000000002"), 30);
    static RouteAdapter Tun(int n) => new(Guid.Parse($"33333333-0000-0000-0000-{n:D12}"), 70 + n);

    /// Windows as measured: one way out and one served network at a time; the card as the way out gets forwarding, and keeps it (IPv6) when the sharing ends.
    sealed class Pc : IHotspotNetworks
    {
        public bool Refuses; public RouteAdapter? Uplink = Card; public Dictionary<string, RouteAdapter> Tuns = new(); public Guid? Way, Served; public HashSet<int> Forwarding = new(); public int Moves, Stops;
        RouteAdapter? IHotspotNetworks.Tun(string name) => Tuns.GetValueOrDefault(name);
        RouteAdapter? IHotspotNetworks.Card() => Uplink;
        public Guid? Serving() => Served;
        public IReadOnlyList<SharedConnection> Shared() => new[] { Card, Spot }.Concat(Tuns.Values).Select(a => new SharedConnection(a.Id, "", a.Id == Way ? 0 : a.Id == Served ? 1 : null)).ToList();
        public void Share(Guid way, Guid served) { if (Refuses) throw new InvalidOperationException("no"); Way = way; Served = served; Moves++; if (way == Card.Id) Forwarding.Add(Card.Index); }
        public void StopSharing() { Way = Served = null; Stops++; }
        public bool Forwards(int index) => Forwarding.Contains(index);
        public bool StopForwarding(int index) => Forwarding.Remove(index);
    }

    [Fact]
    public void The_way_out_follows_every_new_tun_and_is_the_card_without_one()
    {
        var pc = new Pc(); var route = new HotspotRoute(pc); pc.Tuns["xftun1"] = Tun(1);
        Assert.Equal(HotspotRouteResult.ToTun, route.Apply(Spot.Id, "xftun1")); Assert.Equal(Tun(1).Id, pc.Way); Assert.Equal(Spot.Id, pc.Served); Assert.Empty(pc.Forwarding);
        // the same connection asked again changes nothing, but a forwarding somebody has turned on at the card goes off
        pc.Forwarding.Add(Card.Index); Assert.Equal(HotspotRouteResult.Kept, route.Apply(Spot.Id, "xftun1")); Assert.Equal(1, pc.Moves); Assert.Empty(pc.Forwarding);
        // another server: the old adapter is gone, its name in hand answers nothing and the devices do not go out past the VPN; the new one takes over
        pc.Tuns.Clear(); Assert.Equal(HotspotRouteResult.Nothing, route.Apply(Spot.Id, "xftun1")); Assert.NotEqual(Card.Id, pc.Way);
        pc.Tuns["xftun2"] = Tun(2); Assert.Equal(HotspotRouteResult.ToTun, route.Apply(Spot.Id, "xftun2")); Assert.Equal(Tun(2).Id, pc.Way);
        // the VPN is off or in the proxy mode, then the TUN again: the card forwards only while it is the way out
        pc.Tuns.Clear(); Assert.Equal(HotspotRouteResult.ToCard, route.Apply(Spot.Id, null)); Assert.Equal(Card.Id, pc.Way); Assert.NotEmpty(pc.Forwarding); Assert.Equal(HotspotRouteResult.Kept, route.Apply(Spot.Id, null));
        pc.Tuns["xftun3"] = Tun(3); Assert.Equal(HotspotRouteResult.ToTun, route.Apply(Spot.Id, "xftun3")); Assert.Empty(pc.Forwarding);
    }

    [Fact]
    public void The_sharing_lets_go_before_a_tun_ends_or_starts_and_takes_the_next_one()
    {
        // 2026-12-24, 15:57:30: the TUN vanished as the way out, Windows remembered it and refused every sharing after that with 0x80040201
        var pc = new Pc(); var route = new HotspotRoute(pc); route.LetGo(); Assert.Equal(0, pc.Stops);   // nothing of ours: a sharing of the person is not touched
        pc.Tuns["xftun1"] = Tun(1); route.Apply(Spot.Id, "xftun1"); route.LetGo(); Assert.Null(pc.Way); Assert.Equal(1, pc.Stops); pc.Tuns.Clear();
        pc.Tuns["xftun2"] = Tun(2); Assert.Equal(HotspotRouteResult.ToTun, route.Apply(Spot.Id, "xftun2")); Assert.Equal(Tun(2).Id, pc.Way);
        // the VPN off, the card forwards; before the next TUN starts it must not: with it on, the TUN of 16:32:05 was silent until the way out had moved at 16:32:13
        route.LetGo(); pc.Tuns.Clear(); Assert.Equal(HotspotRouteResult.ToCard, route.Apply(Spot.Id, null)); Assert.NotEmpty(pc.Forwarding); route.LetGo(); Assert.Null(pc.Way); Assert.Empty(pc.Forwarding); Assert.Equal(3, pc.Stops); route.LetGo(); Assert.Equal(3, pc.Stops);
        pc.Tuns["xftun3"] = Tun(3); Assert.Equal(HotspotRouteResult.ToTun, route.Apply(Spot.Id, "xftun3"));
        route.Release(); Assert.Null(pc.Way); Assert.Empty(pc.Forwarding);
    }

    [Fact]
    public void Off_leaves_nothing_behind()
    {
        // found on 2026-12-24: the forwarding of the card stayed on after the sharing, and the next TUN of the PC was silent
        var pc = new Pc(); var route = new HotspotRoute(pc); Assert.False(route.Leads); route.Apply(Spot.Id, null); Assert.True(route.Leads); Assert.NotEmpty(pc.Forwarding); route.Release(); Assert.False(route.Leads); Assert.Null(pc.Way); Assert.Empty(pc.Forwarding);
        // a PC that forwarded before (somebody's router) goes on doing so
        pc.Forwarding.Add(Card.Index); route.Apply(Spot.Id, null); route.Release(); Assert.NotEmpty(pc.Forwarding);
        // the program was killed while sharing: the next start cleans up
        var killed = new Pc(); new HotspotRoute(killed).Apply(Spot.Id, null); new HotspotRoute(killed).CleanUp(); Assert.Null(killed.Way); Assert.Empty(killed.Forwarding);
    }

    [Fact]
    public void A_sharing_of_the_person_is_never_touched_and_the_hotspot_of_windows_is_told_apart()
    {
        var pc = new Pc { Way = Card.Id, Served = Spot.Id }; pc.Forwarding.Add(Card.Index); var route = new HotspotRoute(pc);
        route.Release(); Assert.Equal((0, Card.Id), (pc.Moves, pc.Way!.Value)); Assert.NotEmpty(pc.Forwarding); Assert.True(route.WindowsServes(null)); Assert.False(route.WindowsServes(Spot.Id));
    }

    [Fact]
    public void No_network_is_no_way_out_and_a_refusal_is_heard()
    {
        var pc = new Pc { Uplink = null }; var route = new HotspotRoute(pc); Assert.Equal(HotspotRouteResult.Nothing, route.Apply(Spot.Id, null)); Assert.Null(pc.Way);
        pc.Refuses = true; pc.Tuns["xftun1"] = Tun(1); Assert.Throws<InvalidOperationException>(() => route.Apply(Spot.Id, "xftun1")); route.Release(); Assert.Null(pc.Way);
    }
}
