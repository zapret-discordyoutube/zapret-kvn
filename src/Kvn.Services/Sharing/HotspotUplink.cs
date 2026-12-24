namespace Kvn.Services.Sharing;

/// One network of this PC as the hotspot sees it: the adapter, its IANA type (6 = Ethernet, 71 = Wi-Fi, 53 = the TUN), whether it has a default gateway, and what Windows says about the internet through it.
public sealed record UplinkCandidate(string Adapter, uint IanaType, bool HasGateway, bool Internet);

/// Which network Windows is asked about its hotspot by (its name, password and whether this PC can serve one at all). Found on the owner's PC on 2026-12-22: the first Ethernet network was taken, and with a Hyper-V switch the physical adapter has no address of its own (`LocalAccess`), the internet goes through
/// `vEthernet (External)`; the hotspot would have come up without internet. The gateway decides, as in `LanFirewall.RankLanAddresses`: Windows' own verdict about the internet may change while the TUN owns the default route.
public static class HotspotUplink
{
    public static UplinkCandidate? Pick(IEnumerable<UplinkCandidate> networks) => networks.Where(n => n.IanaType is 6 or 71)
        .OrderByDescending(n => n.HasGateway).ThenByDescending(n => n.Internet).ThenBy(n => n.IanaType).FirstOrDefault();
}
