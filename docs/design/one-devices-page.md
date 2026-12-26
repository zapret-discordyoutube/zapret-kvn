# One page for everything between devices (plan, 2026-12-24)

Owner, 2026-12-24 19:55: «есть механизм прокси, есть раздачи, я запутался, надо свести к единому модулю всё», «QR-код компьютер есть отдельно, так что непонятно, что и где и в чём отличие». Status: **a plan, nothing of it is built**; the owner's answers go into «Decisions».

## What there is today

| Mechanism | Where | What it carries |
|---|---|---|
| Phone share: a SOCKS5 login per phone (port 1392) | Windows «Раздать VPN» → «Телефон на Android», QR `socks5://` | the phone's traffic; no control |
| Device share: login and password (1393), or no password (1390/1391) | Windows «Раздать VPN» → iPhone, computer, TV; Android «Раздать VPN» | programs that know a proxy; HTTP has no UDP |
| Device link (TCP 47814, UDP 47815) | «Устройства» on both, QR `kvnlink://` or six digits | commands only |
| Access point | Windows «Устройства» AND «Раздать VPN» → TV, QR `WIFI:` | everything, when the PC is in the TUN mode |
| «Выходить в интернет через этот компьютер» | Android «Устройства» | the phone share again, its login fetched over the link |

Defects of the design, not of the code:

1. Two QR codes for one phone, scanned in two different places of the phone app («Подписки» and «Устройства»). Neither page names the other.
2. The switch of the access point stands on two pages.
3. The same phone may be in two lists that do not know of each other («Телефоны», «Мои устройства»).
4. Five names for one thing on Android: «Раздать VPN», «Раздавать VPN», «Раздача VPN на компьютере», «Раздача прокси», «Раздача прокси в домашнюю сеть».
5. The person is asked for the mechanism (proxy, share, access point) and not for the task.
6. «Кто подключается» is about update files and reads as if it were about the VPN.

## The target: one page «Устройства»

One question: **«Что подключаем?»** The program chooses the mechanism.

- **Телефон или компьютер с Zapret KVN.** One QR code, or the search with six digits. After it the device is in ONE list, and its row has two separate things: «Управление» and «Интернет через этот компьютер». The login of the share is fetched over the link (`share.login` exists); the `socks5://` code is no longer shown.
- **Телевизор, приставка, iPhone и всё без программы.** The access point first (Wi-Fi adapter present): one button, the Wi-Fi QR code, nothing to type; in the proxy mode the page says that it needs TUN and offers the switch. Without a Wi-Fi adapter: address, port, login and password, as today.
- **Below, folded «Дополнительно»:** access without a password, a new password, other addresses.
- **One list «Подключены»:** paired devices, devices of the access point, devices with a login.

What stays separate, because it is another thing: the local proxy of THIS computer for its own programs (settings), the system proxy and TUN (how this computer itself goes out), the sharing of update files (renamed).

## What stays under the hood

Nothing of the cores changes: the ports, the logins, the firewall rules, the TUN route of the access point and the link protocol stay. sing-box stays the gasket, the link carries no traffic. Old phones: a `socks5://` server added earlier goes on working, and its phone stays in the list. Old Android versions pair with the same code.

## Stages

1. **1.0.15, Windows.** The digits stand over every page; the pages know whether they are open. (done with this document)
2. **One pairing gives both.** Windows and Android: after a pairing the phone offers «Интернет через этот компьютер» at once; the QR scanner of «Подписки» accepts the pairing code and the one of «Устройства» accepts `socks5://`. No code is refused because it was scanned in the wrong place.
3. **One page on Windows.** «Раздать VPN» goes into «Устройства»; the menu has one line; the search and the tile of «Главная» lead there.
4. **One page on Android.** The same for the phone's own «Раздать VPN»; one name everywhere.
5. **Check on the real devices and the guides.** The owner's PC and phone, a device without the program on the access point; both guides rewritten.

## Decisions

- 2026-12-24 20:28 MSK, the owner about this plan: «Да, объединяй по этому плану». The internet through the PC is switched on by a button on the phone, never by the pairing itself (named to the owner in the plan).

## A TV with nothing but a DNS field (2026-12-25)

Owner, about a Hisense with VIDAA (no proxy in its settings, no APK): «там много чего нет, а надо, чтобы работало». The best way stays the access point (everything goes through the VPN); it needs a Wi-Fi adapter in the PC. Without one: `Kvn.Services.Sharing.TvDoor`, switch `Settings.TvDns`, kind `dns` on the page.

- The person types the address of this PC as the DNS server of the TV. The door listens on that one address: 53 UDP and TCP, 80, 443. Every site gets the address of the PC as its A record (TTL 60), AAAA and HTTPS records are «none», names of clocks (`ntp`, `time.`) keep their real address because the clock goes over UDP and a TV with a wrong clock opens nothing.
- A connection is read until the name of the site is known (SNI of the TLS hello, `Host` of a plain request) and is handed to the running core as `CONNECT name:port` on its internal HTTP port. Nothing is decrypted. The routes, the DNS and the server stay the core's work: the door knows no rules.
- VPN off: the door goes to the site directly, so the TV keeps its internet. PC off: the TV has none; the page says so.
- Only addresses of the home network are admitted (in the code and in three firewall rules for this program, LocalSubnet). Names of the home network and bare addresses are refused.
- Not carried: UDP (calls, games, QUIC: the TV falls back to TCP) and other ports. A program with its own DNS server inside goes past the door.
- The core could not do it alone: `sniff` reads the name but nothing puts it in place of the destination of a `direct` inbound since `sniff_override_destination` was removed. A phone cannot do it: ports under 1024 need root on Android.
- Marks: the journal says once per open door that a device asked for an address, that the first site opened through the VPN, or that it opened past it (`TvStep`). No address of the device and no site. Without them an empty journal meant both «it works» and «nobody tried».
- Proof: `TvDoorTests.Live_…` with `KVN_TV_DOOR_CORE` (Linux, real ports, real core, real AmneziaWG server): YouTube, a plain page, another exit address, 48 Mbit/s, 40 connections at once, VPN off. NOT proven: a real TV.
