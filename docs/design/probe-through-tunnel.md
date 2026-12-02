# Checking a server while a tunnel is up (2026-12-01)

Owner: "why can't we? we need to make it work" (Naive and Hysteria2 gave «н/д» with the VPN on).

## The rule
The native core owns the protocol; sing-box is only the gasket. A server checked while a tunnel is up must be reached THROUGH the tunnel, so the provider never sees a connection to it. The local HTTP proxy of the tunnel carries TCP of a proxy client, nothing else. For a protocol that cannot ride it, a **gasket relay** is used: a temporary sing-box with one `direct` inbound on loopback that forwards (TCP or UDP) to the real address through the tunnel's SOCKS port (`LatencyProbe.GasketConfig`); the native core is pointed at the loopback address and keeps the server's name for TLS (`host-resolver-rules MAP name 127.0.0.1:port` for naive, `tls.sni` for Hysteria).

## What was proven on real data (win10, real VLESS tunnel, real servers; `PingTests`)
- The live tunnel carries UDP through its SOCKS port: a real DNS answer came back (`The_live_tunnel_carries_UDP_through_its_SOCKS_port`).
- **NaiveProxy**: before today it was never measured at all («проверяется только подключением», not even without a tunnel). Now a temporary stock `naive.exe` with the node's own key and a SOCKS5 listener with a one-run login is measured by the same HTTPS request as the connection's readiness check (`Socks5Probe`): direct 1049 ms; through the live tunnel via the relay 747 ms (`rufristal` test key). Other test keys of the person are stale (the server closes the connection, or the name no longer exists): the probe says `no_answer`, not a number.
- The relay forwards to the SAME address the direct check pins (the trusted DoH answer), not to the name: a name handed to the tunnel is resolved by the exit with its own DNS.

## Hysteria2 through the relay: SOLVED 2026-12-01 (the cause was our relay config, not the server)
Symptom: the QUIC/TLS handshake completed, then the Hysteria core reported `authentication error, HTTP status code: 301` (the server's decoy page), even when the relay left DIRECTLY, while a plain direct check answered in ~150 ms. The hypotheses "tunnel exit", "same port number as the real server", "customised server (obfs gecko, disableChromeParrot) binds the dialled address" were all wrong.
Cause: the official client config keeps the password in the USER INFO of the `server` URI (`hy2://<auth>@host:port/?obfs=...`). The probe set `config["server"] = "127.0.0.1:<relay port>"`, which threw the whole URI away: the relayed client sent NO password, and a Hysteria2 server answers an unauthenticated request with its masquerade (decoy) page. The existing `HysteriaConfig.RelayServerConfig` (used for the WARP hop) already kept the user info and query; the probe now uses it, so only host and port move to the relay.
Proof: ServicesTests `NaiveProxy_and_Hysteria2_are_measured_by_their_own_cores_directly_and_through_a_live_tunnel_by_a_gasket_relay` (real VLESS tunnel, the real Hysteria2 servers of the test person): every Hysteria2 server that answers directly must answer through the live tunnel with `ViaTunnel` set. `LatencyProbe.ViaTunnelReason(node, relay: true)` is now empty for Hysteria2; without a relay (no SOCKS port) it still says so.
Lesson: when a native client "reaches the server but is refused", diff the config it was given against the one that works before building theories about the server.

## Where
`src/Kvn.Cores/ProbePolicy.cs` (the one rule), `LatencyProbe.cs` (relay, naive probe), `PingService.cs` (passes the SOCKS port), `MainVM.RequestPings` (immediate verdict in every row).

## No pause and several checks at once inside the tunnel (2026-12-02)
Owner: "let's speed up pings ... if inside the tunnel, delays don't need to be added". The 10-20 s pause between servers and the random 0-120 ms start exist so the provider never sees a volley of connections to different servers. A check made from INSIDE a live tunnel (the connected server's own session, or a temporary core that dials through the tunnel's HTTP/SOCKS port) puts one tunnel connection on the provider's wire and nothing else, so `PingService` now takes no pause and no random start for it and runs up to `ProbeGate.TunnelParallel` (4) checks side by side. Outside a tunnel nothing changed.
The shared turn: `ProbeGate.EnterSharedAsync/LeaveShared` let tunnel checks hold the app-wide turn together (the first takes it, the last gives it back), so a speed test or a candidate check still gets the line to itself. A check that must leave the tunnel waits until the ones inside have ended.
Proof (win10, real VLESS tunnel, real subscription): `A_pass_checked_from_inside_a_live_tunnel_takes_no_pause_and_runs_several_checks_at_once` (8 servers, 30 s pause configured, the pass ends in seconds, at least 2 temporary cores at once, the turn is given back) and `Checks_inside_a_tunnel_share_the_turn_and_a_speed_test_waits_for_all_of_them`.
Hypothesis not yet measured: whether 4 is the best width; a heavier tunnel could make it 6.
