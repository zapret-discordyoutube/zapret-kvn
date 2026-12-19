# Phones use this PC's VPN

Owner idea, 2026-12-17: «the Android app connects to the PC, and the PC shares the internet over the local network, so the VPN does not have to be set up on every phone». The owner chose the design where the phone runs Zapret KVN with the PC as its server. A Wi-Fi hotspot on the PC and a wiki-only guide were offered and not chosen.

## Conditions (vpnbot, owner, 2026-12-17)

- **Cap.** The PC plus its phones never exceed the devices the tariff allows. The number comes with every reply of our subscriptions as the header `zapret-devices: N` (N includes the PC; 5 for everyone today, but it is data and may differ by tariff later). A subscription without the header (a foreign one) puts no cap. With several subscriptions the smallest number counts.
- **Count.** The app reports how many phones used the PC in the last 24 hours: `shared_devices` (0..64, PC not counted) in `POST /v1/reports`, client-reports schema 5, in a report line that carries `key_fp`; sent on change and once a day while sharing is on. The intake is vpnbot's (m0ioo); the app turns sending on once the intake is live. The field rides through the disk queue as `l.sd` (`ReportContract.QueueLine`/`LineFrom`); until 0.9.54 the queue dropped it and every report went as schema 4 (intake: 0 schema-5 rows in 39 h, found 2026-12-19 by the win10 e2e `tools/win10_share_report.ps1`).

## How it works

- **PC (Windows).** The card «Телефоны через этот компьютер» under «Прокси для устройств в сети». «Добавить телефон» gives the next phone its own SOCKS5 login and shows a QR code with `socks5://login:password@address:port#Компьютер NAME`. The QR is made by `Kvn.Services.Sharing.QrCode` (no library: byte mode, level M, versions 1-10) and is never written to disk.
- **Core.** The planner adds one inbound `lan-phones-in` (sing-box `socks`, all addresses, one user per phone, UDP allowed) only while phones are shared (`IPlanEnvironment.PhoneLogins`). Without phones the plan is byte for byte the old one. The port is 1392 by default and is kept while free; if it moves, the app keeps the new one and asks to show the codes again. The person's own ports and their password/UDP rule are untouched.
- **Spare login.** The running core always accepts one login that no phone has yet, while the cap leaves room. Pairing hands it out, so a phone added while connected works at once. The next spare joins at the next connection. A removed phone stops at the next connection.
- **Firewall.** The same rule as the LAN proxy (`LanFirewall`, by program, `remoteip=localsubnet`), plus UDP when the LAN sharing is on (the phones' calls and games go through SOCKS5 UDP associations).
- **Phone (Android).** The importer reads `socks5://` (and the v2rayN `socks://base64@`) into a sing-box `socks` outbound (version 5, username, password). The PC becomes an ordinary server in the list, so the phone's own routing (Russia direct, app selection) still applies on the phone. A new code of the same PC replaces the old server (same identity: type, address, port).
- **Seen phones.** `PhonesSeen` reads the `/connections` list the app already takes every two seconds while a tunnel runs: a connection whose inbound is `socks/lan-phones-in` names its source address. The count is the addresses seen in 24 hours, at most the paired phones. Memory only.

## Limits

- The PC must be on and connected. If its address in the home network changes, the phones need a new code (finding the PC on Wi-Fi without a code is a later stage).
- The count is by address: two phones behind one address count as one, and a phone that changes its address within the day counts twice (capped by the paired count).

## Proof

- `PhoneShareTests` (win10, real cores, real key): the planner on the real template; a real session carries a paired login over TCP (HTTPS through the tunnel) and UDP (a DNS answer through the association), refuses a wrong password, and the spare works at once; the person's own port keeps its UDP refusal.
- QR: the PNG pictures the app wrote were read back exactly by zxing-cpp (`tools/qr_decode_check.py`); the matrices are pinned by hash.
- Android: `SocksImportTest` on the link shape the PC writes; `PcShareLiveInstrumentedTest` on the emulator connects through a real PC (`PhoneShareTests.Host_a_real_share_for_a_device_of_the_local_network` on win10) and sees the PC's VPN exit address.
