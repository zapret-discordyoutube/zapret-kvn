# Port status: Python app -> C# (updated 2026-11-28)

How each area was proven. "Parity" = the same inputs through the shipped Python code and through C#, outputs compared (`tools/golden_*.py` write `tests/Kvn.Tests/corpus/*.golden.json`, run on CT 201 with `/opt/venv-kvn-win/bin/python`).
"Real" = a real core, server or recorded real answer. A check that could not run on real data is said so.

| Area | Where | Proof |
|---|---|---|
| Links, subscriptions, validation | `Kvn.Import` | parity on 265 links, 17 bodies; real subscription |
| Planner (all cores), native pool | `Kvn.Runtime` | parity on 50 plans; real cores; pool switched on real loopback servers without restarting the front |
| Sessions, supervisor, DoH bootstrap | `Kvn.Cores`, `Kvn.Services` | real cores, a killed Xray restarted, real names |
| Ping, speed, service check | `LatencyProbe`, `SpeedMeter`, `ServiceCheck` | parity (19 scripted downloads, 25 verdict series), real VLESS/Hysteria2 numbers |
| Zapret | `Kvn.Zapret` | 1254 command lines equal; real winws2 |
| Routing | `Kvn.Routing` | parity; real rule-set checker |
| Masking | `Kvn.Masking` | 2304 cells equal; real VLESS/AWG accept; WinDivert tricks ran (effect on a real censor NOT proven) |
| Happ crypt links | `Kvn.Import/HappCrypt` | 6 real vectors; ChaCha20 vs OpenSSL |
| Traffic history, per-program traffic | `Kvn.Services` | real recorded clash answers through both |
| WARP entry hop | `Kvn.Runtime/Warp*`, `Kvn.Cores/WarpRegistration` | 40 plans equal; real core lines; account delivery; the app's own WireGuard and MASQUE registration (plain and TLS-split routes, via-VPN fallback, give-up watch): X25519 and request text equal to Python, ClientHello cut captured on the wire, real API accounts and a real hop probe. A provider that really blocks the API: unproven |
| Updater | `Kvn.Services/Updates` | managed Ed25519 vs Python; real signed manifest of release v0.8.140 verified; download checks on a real HTTP server; no Dev release feed yet |
| Sharing of update files | `Kvn.Services/Sharing` | addresses, replies, discovery packets, NAT-PMP/PCP packets and every router answer equal to the Python modules; real interop with the Python implementation over loopback (C# server to Python client, C# client to Python server over plain HTTP, two C# copies over TLS). Limits: the Windows TLS stack cannot handshake with the Python apps' Ed25519 certificate (internet side towards old Python copies); a real router and two real computers on a network: unproven; the consumer side (taking files for an update) waits for the file-level updater |
| Client reports to the service | `Kvn.Services/Reports`, `Kvn.Cores/RuntimeErrors` | contract, queue, header, verdicts, ingest names, split delivery, app errors, core-error classifier/journal/filter equal to the real Python modules (280 records, 17 headers, a scripted day, 147 real core lines); probes on real sockets; the nodes of the real subscription become references and probe targets; a real VLESS connect and a real HTTPS request through its relay. SILENT IN DEV BUILDS (`ReportsPolicy.SendsFromDevBuilds = false`): nothing is written or sent until the owner decides. The ingest in the reporter tests is a test double: that vpnbot accepts a report is unproven |

Not ported yet: the file-level updater (delta files, apply and swap: the app updates with the installer for now), the signed Dev release pipeline. The other features of the plan are ported; what each proof covers and does not cover is in the rows above and in `.memory`.
Measurements of startup and speed are deliberately postponed until the whole application is written (owner, 2026-11-28).
