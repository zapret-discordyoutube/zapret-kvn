# Quick links

Owner, 2026-12-27: «zapretkvn:// и happ:// и другие клиенты добавь быстрые ссылки и научим запрет квн быстрым командам». Since Windows 1.0.27 and Android 0.7.34.

| Link | What happens |
|---|---|
| `zapretkvn://import?url=<address>&name=<name>` | The form «Добавить подписку» with the address filled in; the person confirms. `url` is an https address, percent-encoded (`encodeURIComponent`); `name` is optional. A server link or a `happ://` link may stand in `url` too |
| `zapretkvn://connect` | Connects to the chosen server |
| `zapretkvn://disconnect` | Asks «Отключить VPN?» and disconnects after a yes |
| `zapretkvn://toggle` | The one of the two that changes the state |
| `zapretkvn://update` | Refreshes every subscription |
| `zapretkvn://open?page=<page>` | Opens a page: home, subscriptions, servers, services, routing, devices, masking, diagnostics, updates, settings |
| `happ://`, `incy://`, `v2raytun://` | The add link of another client, encrypted Happ links included: the same form |
| `v2rayng://`, `v2box://`, `hiddify://`, `sing-box://`, `streisand://`, `karing://` | The https address in `url=` or in the path: the same form |
| `vless://`, `vmess://`, `trojan://`, `ss://`, `hysteria://`, `hysteria2://`, `hy2://`, `tuic://`, `naive+https://` | One server: shown before it is added |

Rules: any page can hold such a link, so nothing is added and the VPN is not stopped without the person's word. An address without encryption (`http://`), with a login in it or without a dot in the host is refused.
The site of the subscription is always shown. The link holds a personal key: it is never written to a journal. Clash links are not taken: their subscriptions are YAML, which the app does not read.

Code: `Kvn.Services/QuickLink.cs` (pure), held with Android to `shared/quick-links-cases.json`; `MainVM.OpenLinkAsync` does what the link says; a pasted link is read by the same rules.

## How Windows brings the link to the program

- `Kvn.Swap/LinkSchemes` writes `HKLM\Software\Classes\<scheme>` with the command `"ZapretKVN.exe" --link "%1"`: the installer does it, and the installed program looks again at every start (an update by files runs no installer).
  `zapretkvn` is always ours. A scheme of another client or a server link is taken only while nobody has it and is given back at the uninstall. A portable copy registers nothing.
- The program runs with administrator rights and Windows puts the text of the link into the command line as it is, so a quote inside it could bring switches of its own (`--uninstall`). The launcher therefore looks at `--link` before anything else,
  takes one argument after it and drops it unless every character may stand in a link (`LinkSchemes.Arguments`).
- Windows asks for the administrator rights at every tap, like at a start of the program: the launcher needs them.
- A copy that runs already gets the link from the second start through a named block of memory, not through a file.
