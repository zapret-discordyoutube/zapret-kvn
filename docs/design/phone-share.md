# Other devices use this PC's VPN

The page «Устройства» covers every kind of device: since 2026-12-24 it is the one page for everything between devices (`one-devices-page.md`), «Раздать VPN» of 2026-12-21 became a part of it. The part about phones with Zapret KVN below is the design of 2026-12-17; the login and the core side still hold, the way a phone gets its login has changed.

## The devices without Zapret KVN

Owner decision, 2026-12-21: a page of its own, a step-by-step guide for a person who never typed a proxy address, the address or the QR code beside the steps, a «connected» sign; a password by default; without one only for the home network and only by a switch; for a TV without proxy settings the PC turns its Wi-Fi hotspot on.

| Device | Way | Where |
| --- | --- | --- |
| Android phone | Zapret KVN on the phone, the pairing (`device-link.md`), then the button on the phone: a login per phone | `lan-phones-in`, port 1392, SOCKS5 |
| iPhone, iPad, another computer | proxy settings of the system, one login for all | `lan-devices-in`, port 1393, HTTP and SOCKS5 on one port |
| TV, console, box; the PC has Wi-Fi | the PC's own access point, everything goes through TUN | `WindowsHotspot` (Wi-Fi Direct) + `HotspotRoute` |
| the same; the PC has no Wi-Fi | the ports without a password, switch «Без пароля в домашней сети» | `socks-in`, `http-in`, ports of the Settings |

- **Rules** are pure text and decisions in `Kvn.Services.Sharing.ShareGuide` (steps, what stands in the way, what is missing); `ShareVM` keeps the settings, the core and the page in step. `LanDevices` names who is connected from the `/connections` reading the app takes anyway, for 24 hours, in memory only, without destinations.
- **The ports without a password are closed by the core, not by the firewall alone.** The firewall rule is by program, so opening it for the ports with a password opens it for every port of the core. Until 2026-12-22 proxy mode listened on all addresses always; now both modes listen on loopback unless the switch is on (`shareLan`). With the switch on, the first rule of the route refuses a source that is not a private address (`SingboxContracts.GuardOpenPorts`), whatever «allow access» the person once gave the core in Windows' own prompt. Proven on win10 with the real cores and a real key: another machine of the network gets 204 through both ports, a client with the source 100.64.77.1 is refused.
- **Settings of an older version**: whoever had «Прокси для устройств в сети» on goes on sharing (`ShareVpn` = null follows `LanProxy`).
- Proven on 2026-12-24 on a real PC with Wi-Fi and a real phone: a device on the access point goes out through the TUN (`docs/design/device-link.md`, «Hotspot»). win10 has no Wi-Fi adapter, so its tests do not cover this.

# Phones use this PC's VPN

Owner idea, 2026-12-17: «the Android app connects to the PC, and the PC shares the internet over the local network, so the VPN does not have to be set up on every phone». The owner chose the design where the phone runs Zapret KVN with the PC as its server. A Wi-Fi hotspot on the PC and a wiki-only guide were offered and not chosen.

## Conditions (vpnbot, owner, 2026-12-17)

- **Cap.** The PC plus its phones never exceed the devices the tariff allows. The number comes with every reply of our subscriptions as the header `zapret-devices: N` (N includes the PC; 5 for everyone today, but it is data and may differ by tariff later). A subscription without the header (a foreign one) puts no cap. With several subscriptions the smallest number counts.
- **Count.** The app reports how many phones used the PC in the last 24 hours: `shared_devices` (0..64, PC not counted) in `POST /v1/reports`, client-reports schema 5, in a report line that carries `key_fp`; sent on change and once a day while sharing is on. The intake is vpnbot's (m0ioo); the app turns sending on once the intake is live. The field rides through the disk queue as `l.sd` (`ReportContract.QueueLine`/`LineFrom`); until 0.9.54 the queue dropped it and every report went as schema 4 (intake: 0 schema-5 rows in 39 h, found 2026-12-19 by the win10 e2e `tools/win10_share_report.ps1`).

## How it works

- **PC (Windows).** The paired phone asks for its own SOCKS5 login over the device link (`share.login`, `MainVM.LoginForDevice`); the login belongs to the pairing and goes with «Забыть». Until 1.0.16 the PC also showed a QR code of its own with `socks5://login:password@address:port#Компьютер NAME`; the phones added by it stay in the list under «Дополнительно» and keep working. The QR codes of the page are made by `Kvn.Services.Sharing.QrCode` (no library: byte mode, level M, versions 1-10) and is never written to disk.
- **Core.** The planner adds one inbound `lan-phones-in` (sing-box `socks`, all addresses, one user per phone, UDP allowed) only while phones are shared (`IPlanEnvironment.PhoneLogins`). Without phones the plan is byte for byte the old one. The port is 1392 by default and is kept while free; if it moves, the app keeps the new one and asks to show the codes again. The person's own ports and their password/UDP rule are untouched.
- **Spare login.** The running core always accepts one login that no phone has yet, while the cap leaves room. Pairing hands it out, so a phone added while connected works at once. The next spare joins at the next connection. A removed phone stops at the next connection.
- **Firewall.** The same rule as the LAN proxy (`LanFirewall`, by program, `remoteip=localsubnet`), plus UDP when the LAN sharing is on (the phones' calls and games go through SOCKS5 UDP associations).
- **Phone (Android).** The importer reads `socks5://` (and the v2rayN `socks://base64@`) into a sing-box `socks` outbound (version 5, username, password). The PC becomes an ordinary server in the list, so the phone's own routing (Russia direct, app selection) still applies on the phone. A new code of the same PC replaces the old server (same identity: type, address, port).
- **Seen phones.** `PhonesSeen` reads the `/connections` list the app already takes every two seconds while a tunnel runs: a connection whose inbound is `socks/lan-phones-in` names its source address. The count is the addresses seen in 24 hours, at most the paired phones. Memory only.

## Limits

- The PC must be on and connected. If its address in the home network changes, a paired phone finds it again and the button renews the address; a phone added by the old code has to be paired.
- The count is by address: two phones behind one address count as one, and a phone that changes its address within the day counts twice (capped by the paired count).

## Proof

- `PhoneShareTests` (win10, real cores, real key): the planner on the real template; a real session carries a paired login over TCP (HTTPS through the tunnel) and UDP (a DNS answer through the association), refuses a wrong password, and the spare works at once; the person's own port keeps its UDP refusal.
- QR: the PNG pictures the app wrote were read back exactly by zxing-cpp (`tools/qr_decode_check.py`); the matrices are pinned by hash.
- Android: `SocksImportTest` on the link shape the PC writes; `PcShareLiveInstrumentedTest` on the emulator connects through a real PC (`PhoneShareTests.Host_a_real_share_for_a_device_of_the_local_network` on win10) and sees the PC's VPN exit address.
