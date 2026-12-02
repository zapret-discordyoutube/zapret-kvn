using Kvn.Domain;
using Kvn.Runtime;
namespace Kvn.Cores;

/// Why a server is turned down for a check, as a kind (the words are `Reason`): the screen and the journal can tell «this needs the VPN off» from «this is only checked by connecting».
public enum Refusal { None, ConnectOnly, UdpViaTunnel }

/// The answer of the policy: can this server be measured under the present conditions, and if not, why.
public readonly record struct ProbeVerdict(bool Measurable, Refusal Why, string Reason);

/// ONE place that decides whether a server can be checked (owner 2026-12-01: "fix it architecturally"). It used to be decided inside the probe, after the server had waited its turn and the pause; so the screen could not say anything about it until
/// the end, and a refused server cost as much time as a measured one. Now the policy is a pure function of the server and of whether a tunnel is up: the ping queue, the speed test and every row of the table ask it first and show its answer at once.
/// It knows the protocols' own limits (a core that can only be checked by connecting, a transport that is UDP and cannot ride a TCP-only local proxy), nothing else; the temporary cores and the paths stay in `LatencyProbe`.
public static class ProbePolicy
{
    /// `viaTunnel`: a tunnel is up and the other servers are checked from inside it (the person's setting), which a UDP transport cannot do.
    /// `relay`: the live tunnel offers a SOCKS port, so a gasket relay can carry the temporary core's TCP through it: NaiveProxy and Hysteria2 are checked that way (their own native cores, sing-box only carries the bytes; Naive proven on a real server, Hysteria2 see `docs/design/probe-through-tunnel.md`).
    public static ProbeVerdict Judge(PlanNode node, bool viaTunnel, bool relay = false)
    {
        var connectOnly = LatencyProbe.UnmeasurableReason(node); if (connectOnly.Length > 0) return new(false, Refusal.ConnectOnly, connectOnly);
        if (viaTunnel && LatencyProbe.ViaTunnelReason(node, relay) is { Length: > 0 } udp) return new(false, Refusal.UdpViaTunnel, udp);
        return new(true, Refusal.None, "");
    }
}
