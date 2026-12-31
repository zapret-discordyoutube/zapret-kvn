using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Kvn.Cores;

/// The dial race for NaiveProxy (owner 2026-12-20, «доделай NaiveProxy на Windows»). naive.exe is Chromium and opens its connection to the server
/// with its own sockets: one socket, and the kernel's SYN retransmits of that socket. Between two Russian ISPs about half of new handshakes die at the
/// joint, tied to the 4-tuple, so those retransmits never recover (vpnbot measurements 2026-12-20). The sing-box of the bundle carries the race
/// (core patch dial-race.patch: a silent connect gets fresh sockets at +1 s and +2.5 s inside the same 5 s timeout), so naive is pointed at a
/// loopback gasket relay of that sing-box: `host-resolver-rules` maps the server's name to the relay (Chromium keeps the name for SNI and the
/// certificate check, as with the IP pin), and the relay's `direct` inbound forwards every connection to the pinned address with the racing dialer.
/// The relay is used only where the helper's own connection goes `direct` (not into the WARP entry hop) and only for a pinned address.
public static class NaiveRelay
{
    /// The relay's sing-box config: one loopback `direct` inbound overriding the destination to the server, out through `direct`.
    /// `card`: the server is not among the addresses the running TUN leaves alone (the line was changed after the start), so the relay goes through this network card.
    public static JsonObject Config(int listenPort, string serverAddress, int serverPort, string? card = null) => new()
    {
        ["log"] = new JsonObject { ["level"] = "warn" },
        ["inbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "naive-relay-in", ["listen"] = "127.0.0.1", ["listen_port"] = listenPort, ["network"] = "tcp", ["override_address"] = serverAddress, ["override_port"] = serverPort }),
        ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "direct", [Kvn.Runtime.ServerGate.Field] = true }),   // everything here goes to the server
        ["route"] = card is not null ? new JsonObject { ["final"] = "direct", ["default_interface"] = card } : new JsonObject { ["final"] = "direct" },
    };

    /// The TCP port of the naive server from the helper config's `proxy` (https only: a QUIC key is UDP and is not raced), or null.
    public static int? ServerPort(JsonObject naiveConfig)
    {
        if (naiveConfig["proxy"]?.ToString() is not { Length: > 0 } proxy || !Uri.TryCreate(proxy, UriKind.Absolute, out var uri)) return null;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return null;
        return uri.Port > 0 ? uri.Port : 443;
    }

    /// A free loopback TCP port for the relay.
    public static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }
}
