# Checking a server while a tunnel is up (2026-12-01)

Owner: "why can't we? we need to make it work" (Naive and Hysteria2 gave «н/д» with the VPN on).

## The rule
The native core owns the protocol; sing-box is only the gasket. A server checked while a tunnel is up must be reached THROUGH the tunnel, so the provider never sees a connection to it. The local HTTP proxy of the tunnel carries TCP of a proxy client, nothing else. For a protocol that cannot ride it, a **gasket relay** is used: a temporary sing-box with one `direct` inbound on loopback that forwards (TCP or UDP) to the real address through the tunnel's SOCKS port (`LatencyProbe.GasketConfig`); the native core is pointed at the loopback address and keeps the server's name for TLS (`host-resolver-rules MAP name 127.0.0.1:port` for naive, `tls.sni` for Hysteria).

## What was proven on real data (win10, real VLESS tunnel, real servers; `PingTests`)
- The live tunnel carries UDP through its SOCKS port: a real DNS answer came back (`The_live_tunnel_carries_UDP_through_its_SOCKS_port`).
- **NaiveProxy**: before today it was never measured at all («проверяется только подключением», not even without a tunnel). Now a temporary stock `naive.exe` with the node's own key and a SOCKS5 listener with a one-run login is measured by the same HTTPS request as the connection's readiness check (`Socks5Probe`): direct 1049 ms; through the live tunnel via the relay 747 ms (`rufristal` test key). Other test keys of the person are stale (the server closes the connection, or the name no longer exists): the probe says `no_answer`, not a number.
- The relay forwards to the SAME address the direct check pins (the trusted DoH answer), not to the name: a name handed to the tunnel is resolved by the exit with its own DNS.

## What is NOT solved: Hysteria2 through the relay
The UDP reaches the relay, the relay reaches the server, the QUIC/TLS handshake completes (SNI is the real name), then the Hysteria core reports `authentication error, HTTP status code: 301`: the server answered the auth request with its decoy page. The same happens when the relay leaves DIRECTLY (no tunnel in the path at all), while a plain direct check of the same server answers in ~150 ms. So the tunnel's exit is not the cause. The servers use a customised Hysteria (`obfs.type = gecko`, `quic.disableChromeParrot`); a likely cause is that the client's dialled address (127.0.0.1:port) takes part in what the server checks (the HTTP/3 authority, or the obfuscation), but that is a hypothesis, not a finding. Refuted 2026-12-01: the relay listening on the SAME port number as the real server (443 and 23354 tried) changes nothing (still 301). Ideas not tried: ask the maker of the servers what the auth request is bound to; run the official client in a mode that dials the real address and moves its socket into the tunnel (a TUN-side route for the temporary core only).
Until then `LatencyProbe.ViaTunnelReason` refuses Hysteria2 with a tunnel up and the table says «н/д» with the reason at once.

## Where
`src/Kvn.Cores/ProbePolicy.cs` (the one rule), `LatencyProbe.cs` (relay, naive probe), `PingService.cs` (passes the SOCKS port), `MainVM.RequestPings` (immediate verdict in every row).
