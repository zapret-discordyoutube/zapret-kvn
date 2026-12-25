# Device link: the PC and the phone control each other

Owner decision, 2026-12-22 («расширим опции управления пк с телефона и телефона с пк … в локальной сети они должны полноценно видеть друг друга … не просто могут подключиться, но и изменить сервер … полноценный интерфейс управления … в том числе и через точку доступа»). The answers of the same day:

- The phone can be controlled while its VPN is on or the app is open. «Всегда доступен» is a switch of its own (a permanent notification), off by default.
- One pairing gives control in both directions. Each device has «Разрешить управлять этим устройством» and «Забыть».
- First release: VPN on and off, server and subscription, ping, speed and state; on the PC also the VPN share and the Wi-Fi hotspot. No settings, routes or masking.

Both apps hold to `shared/device-link-cases.json`. Windows: `src/Kvn.Link`. Android: the module `device-link`.

## Architecture check

The link carries commands of the two apps to each other. It is no VPN protocol: no core takes part, sing-box and the native cores are not touched, the traffic of the person never goes through it.

## Who is who

A device has one EC P-256 key with a self-signed certificate, made once and kept in the protected storage of the app. Its **id** is the lower-case hex SHA-256 of the public key (SubjectPublicKeyInfo DER: `PublicKey.ExportSubjectPublicKeyInfo()` in .NET, `certificate.publicKey.encoded` in Java, the same bytes). A new key means a new device: it has to be paired again.

## Channel

TCP, TLS 1.2 or newer, certificates of both sides required. Nobody checks a chain: the id of the certificate IS the peer. Port 47814 (another free port when it is taken; the discovery answer names it).

A frame is 4 bytes of length (big-endian) and a UTF-8 JSON object, at most 1 MiB. Kinds (`t`):

| `t` | Fields | Meaning |
| --- | --- | --- |
| `hello` | `v`, `name`, `kind` (windows, android), `app` | first frame of both sides |
| `pair.*` | see below | the only frames a stranger may send after `hello` |
| `req` | `id`, `m`, `p` | a command; both sides may ask over one connection |
| `res` | `id`, `ok`, `r` or `err` | its answer |
| `ev` | `m`, `p` | news (the state changed) |
| `ping` | | the PC sends it when nothing else was said; a side that hears nothing for three intervals closes |

**The phone calls, the PC listens.** A phone sleeps, filters broadcasts and changes networks; the PC is always there, and on its own hotspot it is the gateway. Over the one connection either side commands the other. The phone calls when its VPN comes up, when the app is opened, when the network changes, and when it hears that the PC has started. No polling: a failed call waits for the next of these events.

## Finding each other

UDP port 47815, one JSON object of at most 512 bytes: `{"z":"kvn-link","v":1,"op":"who","id":…}`, answer `{"op":"here","id":…,"name":…,"kind":…,"port":…}`. Only addresses of the local network ask and are answered, at most 20 answers a second. The id is not proven here (the TLS key proves it), so the answer carries only what the person sees in the list anyway. **The name is given only to a paired device or while the page «Устройства» is open**; otherwise a device in a cafe would tell its name to everybody. The kind of the Windows network (private, public) does not decide: Windows calls its own hotspot a public one.

Two packets need no answer. `{"op":"up","id":…,"port":…}`: a PC has started or has come to a network; a phone paired with it calls. `{"op":"pair","id":…,"name":…,"port":…}`: the person has picked this phone in the list of the PC; the phone calls and begins the pairing, only while its page «Устройства» is open. A phone answers `who` with the port of its own UDP socket: that is where the PC sends `pair`, for a phone has no TCP port.

The PC opens its ports only after the page «Устройства» has been opened once, with a firewall rule of its own («ZapretKVN Next devices»: these two ports, the local subnet).

## Pairing

**By code** (the device is picked from the list):

1. The caller sends `pair.start {commit}`, the hash of its random number.
2. The other side answers `pair.nonce {nonce}`, its own random number.
3. The caller sends `pair.reveal {nonce}`. The other side checks it against the hash.
4. Both show six digits made of both ids and both numbers; on the PC they stand over whatever page is open, and the window comes forward. The person compares and presses «Совпадают» on BOTH devices (`pair.yes`), or `pair.no`.

The order at the end matters (found on an emulator, 2026-12-22): the peer is kept first, the last `pair.yes` is sent, and only then the device counts as on line. A question that overtakes its own `pair.yes` is answered `unpaired`; a peer that is not kept yet refuses the first question of the other side.

The hash comes first so that a device in the middle cannot try keys until the digits match (a million tries would be nothing). It has one guess in a million, and the person sees another code.

**By QR** (shown on the PC): the picture holds the id, at most three addresses, the port and a one-time secret of 5 minutes (at most 213 bytes, so no name: a long Russian name makes the code too dense for a camera). The phone checks the id of the certificate against the picture and proves the secret (`pair.qr {proof}`, HMAC of both ids); nobody has to compare anything.

At most one pairing at a time, 2 minutes each, and after 5 failures in 10 minutes strangers are not answered until the time is over.

After a pairing the phone offers «Выходить через компьютер» (owner 2026-12-24: one pairing gives both, the internet is not switched on by itself). The button asks `share.login` and keeps the PC as an ordinary server.

Any scanner of the phone app takes any code: `kvnlink://pair` begins a pairing, `WIFI:` offers to join the network, `socks5://` and every other link goes to the import.

## Commands

| `m` | `p` | Answer |
| --- | --- | --- |
| `state.get` | | the state (below) |
| `state.watch` | `on` | the state; while it is on, `live` news come |
| `servers.list` | | `subs` [`id`, `name`], `servers` [`id`, `name`, `country`, `proto`, `sub`, `ping`] |
| `vpn.on` | `server` (optional) | the state |
| `vpn.off` | | the state |
| `server.select` | `server` | the state |
| `ping.start` | | `count`: how many servers are checked |
| `share.set` | `on` | the state; PC only |
| `share.login` | | `user`, `password`, `port`, `name`, `ready`: a login of the VPN share for this phone, the same its QR code gives; the PC switches the share on, and restarts its VPN once when the running core has no entrance for phones yet (until 1.0.16 it did not, and the phone gave up after 25 s), so the phone asks again when an answer does not come; PC only |
| `hotspot.get`, `hotspot.set` | `on` | `possible`, `on`, `vpn`, `name`, `password`; PC only |

The state: `vpn` (on, connecting, stopping, off), `control`, `share`, `servers` (their number), `since`, `failed` (true while the VPN is off because the chosen server did not connect; since 1.0.23 and 0.7.21), `server` {`id`, `name`, `country`, `proto`}, on the PC also `hotspot` {`possible`, `on`, `vpn`} without the name and the password. The id of a server is a word of the device that owns it: the phone uses «profile|tag», the PC its stored id; the other side only hands it back.

An answer is waited for 20 s, the one to `hotspot.set` 60 s: Windows needs 15-20 s to raise its hotspot (measured on the owner's PC on 2026-12-22).

News: `state`, `servers` (the list or a ping has changed: ask again), `live` {`down`, `up` in Mbit/s}, sent only while somebody watches.

Refusals: `unpaired`, `denied` («Разрешить управлять этим устройством» is off), `unknown` (an older version), `failed`, `no-server`, `consent` (Android has not been allowed to start the VPN, only the person can do it on the phone), `vpn-off`, `limit`, `hotspot`.

## The phone and its own VPN

The link stands outside the VPN of the phone (`VpnService.protect`). A socket made BEFORE the VPN is a trap: Android sends it into the tunnel as soon as the tunnel is up and the core resets it, so a phone whose VPN the PC had just turned on was lost to the PC (measured 2026-12-22). `SocketGuard.onAttach` takes the open sockets of the link out when the VPN service comes, before the tunnel; the connection lives through the start and the stop.

«Всегда доступен» is a foreground service of the type `systemExempted` (Android lets an app with the VPN consent use it), it only keeps the process. The consent is asked of AppOps: `VpnService.prepare` would end the VPN of another app.

## Proof

- `scripts/test-device-link-interop.sh` (Android tree): the Kotlin side against the real C# hub.
- `DeviceLinkInstrumentedTest` on a device or an emulator, with `DeviceLinkHostTests` as the PC: `pairsWithTheRealPcAndCommandsBothWays`, and `thePcRunsTheVpnOfThisPhone` on real servers (VPN on by the PC, a new pairing with the VPN on, the speed, another server, off).
- `DeviceLinkAppTests`: two whole programs on win10.

## Rights

A stranger may only pair. A paired device may read the state; a command that changes something needs «Разрешить управлять этим устройством» on the target. «Забыть» deletes the peer and closes its connection at once. A command never carries a key, a link or a server address, and the state never shows one. The hotspot password goes only to a paired device, only in the answer to its own question, and never to the journal.

## Hotspot (another room, no common router)

The PC raises a Wi-Fi network and shows the ordinary Wi-Fi QR code (`WIFI:T:WPA;S:…;P:…;;`), which the camera of every phone reads. A paired phone gets a button that adds the network through the system dialog. A phone with Zapret KVN also finds the PC there (it is the gateway) and can control it. In TUN mode everything on that network goes out through the VPN of the PC, no app needed. In the proxy mode of the PC the network alone carries no VPN; there «Выходить в интернет через этот компьютер» on the phone asks `share.login` and connects to the PC as an ordinary SOCKS5 server of its list, over this network or the home one.

**The access point is our own, not the «Мобильный хот-спот» of Windows** (`app/winui/WindowsHotspot.cs`: Wi-Fi Direct, autonomous group owner, legacy clients). Until 1.0.12 it was the one of Windows. Measured on the owner's PC (Windows 10 22H2, Intel AX210, a Hyper-V switch) on 2026-12-23 and 24:

| Way | Result |
| --- | --- |
| Mobile Hotspot, the network card as its way out | Windows turns IP forwarding on at the card, `tcpip.sys` then ignores `IP_UNICAST_IF`, the core's own connections go back into the TUN: the VPN of the PC goes silent and the devices go out without it |
| Mobile Hotspot, forwarding moved from the card to the TUN | the VPN of the PC lives, the devices have no internet: the address translation is bound to its own way out, the routing table does not decide |
| Mobile Hotspot started from the TUN | the TUN has no connection profile Windows accepts |
| Mobile Hotspot, then the classic sharing (`HNetShare`) moved to the TUN | `EnableSharing` answers 0x80040201 for every adapter, without any VPN too: the hotspot holds the only sharing Windows has |
| **our access point + the classic sharing into the TUN** | works: the devices open the blocked sites through the VPN of the PC, the VPN of the PC stays alive |

What follows from it, in `HotspotRoute` (pure, tested) and `WindowsSharing`:

- The way out is the TUN while it runs, else the network card with the gateway. The TUN is a new adapter at every connect, so the way out follows each one. While the VPN reconnects the devices wait and do not go out without it: the sharing is let go of before a TUN ends and before one starts (`ConnectionService.BeforeTunChanges`), and taken up again when the connection stands. The VPN switched off by the person, or the proxy mode: the card.
- Windows leaves the IPv6 forwarding of the card on after a sharing, and the next TUN is silent because of it. What the sharing has turned on goes off with it; a killed run is cleaned up at the next start (`Settings.HotspotShared`).
- Windows remembers a way out that has vanished (WMI, `root\Microsoft\HomeNet`, `HNet_ConnectionProperties.IsIcsPublic`) and from then on refuses every sharing with 0x80040201, for any adapter and after a restart of the program too; the list of connections does not show the mark. Letting go before the TUN ends avoids it; after a crash of the core the mark is taken off and the service asked to start anew (`WindowsSharing`). Run 12 of 2026-12-24 on the owner's PC: VPN off, on, another server, the core killed, the proxy mode, off; the way out followed within 0 to 3 s each time.
- Windows refuses the sharing: the access point is turned off and the person is told. A network without internet helps nobody.
- The radio may be off in Windows; the access point then ends at once with «Aborted, Success». It is turned on for the access point and goes back off with it.
- The name and the password stay the ones Windows keeps for its hotspot, so a device that knew the network joins again. The access point lives as long as the program.
- The Mobile Hotspot turned on by hand in the settings of Windows beside a TUN still breaks the VPN of the PC: the app says so once and does not touch the person's switch.

The network whose settings are read is picked by `HotspotUplink`: with Hyper-V the physical adapter has no internet of its own, it goes through `vEthernet (External)`..