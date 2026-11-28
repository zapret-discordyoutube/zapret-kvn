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
| WARP entry hop | `Kvn.Runtime/Warp*` | 40 plans equal; real core lines; account delivery. NOT ported: the app's own account registration and the MASQUE registration |
| Updater | `Kvn.Services/Updates` | managed Ed25519 vs Python; real signed manifest of release v0.8.140 verified; download checks on a real HTTP server; no Dev release feed yet |

Not ported yet: service slots, sharing, diagnostics export and client reports, the structured routing editor, hot switch for Xray/Hysteria servers, the tour.
Measurements of startup and speed are deliberately postponed until the whole application is written (owner, 2026-11-28).
