# Zapret KVN next: all C#, one process

Owner decision 2026-11-27: the Windows application is rewritten in C# (.NET 10, WinUI 3), as ONE process: UI and logic together,
no Python, no separate backend service. Goals: faster (start, switching, UI never blocked), architecturally clean, fewer bugs.
The previous Python app was archived in a branch and then removed from the repository (owner 2026-12-02); its last releases (v0.8.x, the bridge 0.8.145) stay downloadable on the release pages.

## Non-negotiable rules carried over (owner decisions of the project; the Python-era module notes are no longer in this repository)

1. **Native cores, sing-box is the gasket (2026-11-04).** Every protocol runs on its own complete native core: VLESS, VMess, Trojan -> Xray;
   Hysteria2 -> Hysteria; WireGuard/AWG -> Amnezia; Naive -> stock naive; the rest -> sing-box. sing-box alone owns TUN, routing, DNS,
   protected sockets. Never reimplement or approximate a protocol in app code. The cores stay separate OS processes (Go/C++), exactly
   as today. The ownership table is a pure function (`ProtocolCore`, port of `protocol_core.py`) with no capability probing.
2. **Routing and DNS come from the original core JSON** (sing-box templates, per-section merge on update). No custom routing DSL.
3. **Tests run on real data (2026-11-25):** real subscription of the vpnbot test person (`~/.config/kvn-test-subscription`, never printed),
   real planner output, real cores on win10. No invented configs. Differential tests: the C# planner must produce the same
   runtime JSON as the Python planner for every real node (golden files captured from the Python app).
4. **Secrets never in logs or exports** (redaction on the writer thread, as `redact_runtime_log` does today).
5. **Privacy:** domains and IPs stay on the device except in the diagnostics archive the user sends on purpose.

## Layers (each a project; dependencies point down only)

| Project | Contents | Ports from (Python) | Notes |
|---|---|---|---|
| `Kvn.Domain` | Node, Subscription, Settings, Rule models; `ProtocolCore` ownership | `application/protocol_core.py`, `profiles/` | pure, no I/O, no UI |
| `Kvn.Import` | link parsers (vless, vmess, trojan, ss, hysteria2, tuic, naive, wg/awg, happ keys), subscription client | `importer/link_parser.py` (1.5k lines), `happ_keys.py` (1.8k), `subscription_http.py` | pure parsers + one HTTP class |
| `Kvn.Runtime` | planner: nodes + settings -> sing-box/Xray/Hysteria/Amnezia/Naive configs; template sync; WARP entry; UDP relays; IPv6-first | `engines/singbox/runtime_planner.py` (1.8k), `warp_entry.py`, `template_sync.py` | pure functions, golden-file tested |
| `Kvn.Cores` | process supervision, health, log redaction, WinDivert/TUN lifecycle through sing-box | `application/controller.py` (5.5k, split), `engines/*/manager.py` | the only layer that starts processes |
| `Kvn.Services` | selection transaction, probes, traffic stats and peaks, reports, updater, WARP registration | `server_selection`, `network/`, `client_reports/`, `updates/` | async, cancellable, no globals |
| `Kvn.App` | WinUI 3 shell, pages, view-models, tray (the prototype in `../../kvn-ui-spike` is the start) | `ui/` | thin: presents and switches |

## Runtime model (the "faster" part)

- UI thread only draws. Everything else runs on the thread pool through `async`/`Task` with `CancellationToken`; results come back as
  immutable snapshots over `Channel<T>` event streams. No timers or polling inside services for the UI's needs; the UI samples at its own pace.
- State of 2000+ servers is an immutable snapshot with incremental diffs; lists are virtualized; a server switch is one transaction
  (target vs serving node, as `SelectionTransaction` today) and can never block the UI.
- Budgets (measured in CI on win10): window visible < 300 ms after launch; runtime plan for 2000 real nodes < 50 ms (Python: 30 ms);
  server switch UI never blocked > 16 ms; idle CPU ~0 (animations stop when nothing moves).
- ReadyToRun builds; heavy work (geo data, rule sets) lazy and off the UI thread.
- Phones use this PC's VPN (owner 2026-12-17, `docs/design/phone-share.md`): «Добавить телефон» gives a phone its own SOCKS5 login as a QR code (`Kvn.Services.Sharing.QrCode`, no library); the planner adds the inbound `lan-phones-in` only while phones are shared (one user per phone plus one spare, so pairing while connected works at once; UDP allowed; the person's own ports untouched); the cap is the subscription header `zapret-devices` (the PC counts as one); `PhonesSeen` counts the phones seen in 24 h from the `/connections` reading the app already takes.
- The way back to the person's own server (owner 2026-12-11, `FailbackPlan` in `Kvn.Services/LineFailover.cs`, driven by `ConnectionSupervisor`): the server the person connected to themselves is kept
  apart from the current selection (`LibraryState.PickedServerId`). Only a FAILURE leave of it (start fallback, a silent fresh line, a dead line, a core drop) arms the return; a speed switch or another
  manual choice does not, and reconnecting the line the app moved to (app start, the big button) keeps the wait. The pick is checked from the person's own network by one real request through a
  temporary copy of its own core (`DirectReturnProbe`, outside the tunnel, in the shared probe turn, journaled as `ProbeGate.Kind.Return`), never while it is in its failure back-off and only while a
  connection is up: 3, 5, 10, 20, then every 30 minutes, ±25 %, given up after 24 hours; the first answer switches back (toast «Ваш сервер … снова отвечает»), and a return that fails again within
  10 minutes goes on with the schedule instead of starting over. Switch: Settings → «Автоматика» → «Возвращаться на свой сервер» (on by default). Proof: `FailbackPlanTests` (the real 2026-12-08
  outage timeline: back two minutes after the server answered, eight checks in 2 h 38 min) and `SupervisorTests.The_persons_own_line_left_for_a_failure_is_returned_to_once_it_answers_again` (real cores and keys).
- Waiting for the network after a failure (owner 2026-12-19 «да»; `ConnectionSupervisor.WaitIfNoNetwork`, `NetworkConnectivity`). Field case: on 2026-12-18 the owner's PC lost its network for a minute, the manual reconnect failed and the app never tried again. The old retry was armed only when no adapter had an address and a gateway, and that night the adapter kept both. Now a failed connect, reconnect or network-change restart asks Windows itself: the adapter list (`NetworkFingerprint`) and the NCSI verdict of the Network List Manager (`INetworkListManager.GetConnectivity`, the tray globe). When there is no internet, the wish to be connected is kept, the window shows «Жду сеть…» (a click cancels it), and the network loop connects to the person's own pick (not to the spare line the failed click went on to) as soon as Windows sees the internet again. A safety retry runs after 1, 2, 4, 8 and then every 10 minutes, in case the NCSI verdict is wrong. While the network is gone, `SwitchNextLocked` does not walk through the other servers: each would fail the same way, be counted dead, and the cycle used to end with «все серверы уже проверены» and the wish dropped. Gated by «Переподключаться самому» and «при смене сети». Proof: `WaitForNetworkTests` (real cores, local official Hysteria servers stopped and started again on the same ports, the real NCSI read on win10). Android does the same in `VpnRecoveryPolicy` (`networkWithoutInternet`: Android's own VALIDATED flag).
- A server switch stops the dials still in flight through the old server (core patch `tools/cores/core-patches/selector-switch-dials.patch`, the same code as Android 0043, 2026-12-17). `TrySwitchAsync` (fast failover, manual switch) moves the sing-box selector `proxy`. The selector closed the old server's OPEN connections but left its dials running, and a dial to a silent server (the naive helper's SOCKS handshake waiting for a tunnel that never comes) ran to its deadline. The DNS client lets one exchange per question run, so the same question asked through the new server waited up to 10 s for it. Field case: the owner's phone on 2026-12-17, where the reserve server's check failed after the start fallback. Now `dialInterruptible` (`protocol/group/switch_dial.go`) cancels internal dials (DNS, probes) at the switch, and external ones only with `interrupt_exist_connections`. Proof: Go tests `TestSwitchReleases*` (`selector_switch_test.go`) on a real core and a direct network, with the stock naive client as a SOCKS helper on the real key and the server mapped to a silent host. Before: 8.5 s. After: 10 ms. `build_singbox_front.py` runs them in every core build.
- A TCP connect to a server races fresh sockets while it stays silent (core patch `tools/cores/core-patches/dial-race.patch`, the same code as Android 0044, 2026-12-20). Between two Russian ISPs about half of new handshakes die at the joint, tied to the 4-tuple, so the kernel's SYN retransmits of one socket never recover (vpnbot measurements, 168 connections). sing-box's `DefaultDialer` starts a fresh socket at +1 s and +2.5 s inside the same 5 s connect timeout and keeps the first that connects; a refusal ends the dial at once as before. It covers sing-box's own outbounds and Xray (Xray dials every server through the protect relay of sing-box, `ProtectOutboundTag`). NaiveProxy (owner 2026-12-20 «доделай NaiveProxy на Windows»): `naive.exe` is Chromium and dials with its own sockets, so `ConnectionSession.StartNaiveAsync` starts a loopback gasket relay of the bundle's sing-box beside it (`NaiveRelay`: one `direct` inbound overriding the destination to the pinned server address, out through `direct`) and maps the server name to it (`host-resolver-rules MAP name 127.0.0.1:port`; Chromium keeps the name for SNI and the certificate, as with the IP pin). Only for a pinned address of an https key and only where the helper's own connection goes `direct` (not into the WARP entry hop); switch `ConnectionSession.NaiveDialRace`. The relay is launched beside naive and is ready in ~370 ms on win10 (naive needs about as long), and it ends with the session. Real-key test `NaiveRelayTests` (win10, alternating 6+6 connects): median 2.4 s through the relay, 2.1 s without, both with server-side outliers of 4 s. Service slots still dial naive directly. Hysteria (UDP) is not covered. Proof on a real network (2026-12-20, CT 201's direct uplink, the real sing-box binary built from the series, `direct` outbound, 30 HTTPS requests 1 s apart to `www.gstatic.com`): an nftables rule dropped every SYN-ACK whose local port hashes even (`jhash tcp dport mod 2`), which is the field loss: per flow, so the kernel's retransmits of that socket never recover. Without the patch 13 of 30 connected (43%), every failure at the 5 s timeout. With it 26 of 30 (87%; the model 1 − 0.5³ = 87.5%): 14 at once, 8 by the socket of +1 s, 4 by the socket of +2.5 s, 4 failed at 5 s as before. On a path without loss nothing changes: a server that answers gets one socket (Go test `TestRaceAnsweringServerGetsOneSocket`). Note: Linux `connect()` picks EVEN ephemeral ports first (odd ones are kept for `bind()`), so a parity rule on the local port drops every connection; use a hash. `build_singbox_front.py` applies the patch and runs `./common/dialer` tests in every core build; the Windows test exe passed on win10.
- «Адреса для приложений» = Auto needs IPv6 on both sides (2026-12-20, `ConnectionService.AppsIpv4For(family, rowHasIpv6, uplinkIpv6)`, same rule as Android `AppsFamilyPolicy`): programs get IPv6 only when the row carries it (`zapret-row-caps`) AND the PC's own network has native IPv6 (`UplinkIpv6.Has`). A row with IPv6 on a network without it gave programs AAAA answers and an IPv6 route into the TUN; a site sent direct (Yandex) was dialled over IPv6 by the direct outbound, failed with «unreachable network» after the TUN accepted the connection, and the browser showed ERR_CONNECTION_RESET without an IPv4 fallback (diagnostics KVN-93DA-7F5C-6A5F: 38 such errors). The connect log line now names «IPv6 у сети». An explicit «IPv4 и IPv6» still wins.
- Subscription routes on the person's word (owner via vpnbot 2026-12-11; the old app's row menu had «Обновить напрямую / через прокси»): the subscription menu offers «Обновить» (the automatic
  order: through the VPN first, then direct, then the DPI bypass), «Обновить только через VPN» (`FetchMode.Proxy`: the connected core's HTTP inbound, the host pinned to the VPN by `OwnFetchRoute`;
  with no connection the person is told and nothing is fetched directly) and «Обновить только напрямую» (`FetchMode.Direct`, the bypass route included). Proof: `OwnFetchRouteTests.A_refresh_asked_for_one_route_starts_that_route_and_no_other`
  and `SupervisorTests.A_subscription_refreshed_for_one_route_is_fetched_over_that_route_only` (real core, a live line and the live subscription of the test person, `KVN_SUB_URL_FILE`).

## Process and privilege model

One process, elevated (TUN and WinDivert need it), like the Python app today (requireAdministrator manifest). Verified 2026-11-27: a self-contained
WinUI 3 build runs elevated and closes cleanly. Consequences to design for: autostart through a Task Scheduler task with highest privileges
(a Run key cannot elevate silently), tray and drag-and-drop under elevation, installer registers the task. Cores are children of this process
and are killed with it (job object), which also fixes the stray-helper class of bugs.

## Data and migration

- Same file formats where they matter: the Python app's encrypted state (`profiles/storage.py`), `data/templates`, the core lock
  (`scripts/core-lock.windows-x64.json`) and the core patches (Go, built by the existing scripts) are reused, not reinvented.
- First start imports the Python app's data folder once (read-only), asks before connecting (auto connect stays off until reviewed).
- Side by side install (own folder, own data) until the beta is accepted.

## Milestones (each ends with a real-data proof)

- **M0 foundation:** solution, CI-less build on win10, `Kvn.Domain` + ownership table, real-data test helper (skips without the key).
- **M1 read-only real data (in progress; slice 1 done 2026-11-27: VLESS, Hysteria2, WireGuard/AWG and the body decoding match the Python importer on all 19 real nodes: scheme, server/port hash, name hash, link, protocol core):** parsers + subscription client; UI shows the real servers/subscriptions. Proof: parse all real nodes, same
  scheme/core/name/count as the Python importer.
- **M2 planner parity (done 2026-11-27 for the real protocols):** VLESS (hybrid Xray sidecar), Hysteria2 (sidecar) and AmneziaWG (sidecar) plans equal the Python planner on all 38 recorded real plans, TUN and proxy modes, including port/credential allocation order. Not covered by real data and not ported: native sing-box protocols (SS/TUIC/SOCKS/HTTP/VMess-as-sing-box), Naive, WARP entry, service slots, IPv6-first rules, masking carry, `redact_runtime_log`, `classify_hysteria_uri`. `Kvn.Runtime` reproduces Python runtime configs for every real node (golden diff). Proof: zero diff.
- **M3 connect (slice 1 done 2026-11-27, proxy mode):** `Kvn.Cores` session starts the real Xray sidecar or Hysteria sidecar and the sing-box front inside a kill-on-close job object; real pages came through the real VLESS and Hysteria2 servers on win10 (VLESS: connected in 805 ms, first page 614 ms; Hysteria2: 761 ms, 732 ms), no leftover processes, secret-bearing configs deleted. **Slice 2 done 2026-11-27:** TUN mode and AmneziaWG. TUN: the session waits for the Wintun adapter to be Up with an IPv4 address (1.6 s on the real VLESS server), keeps the 4 s restart gap, retries sing-box up to 3 times, and treats an adapter that is absent or not Up as released (70 ms after the stop; the killed core leaves a down ghost in the list for a long time, so waiting for it to vanish cost every disconnect the full timeout). Proven by a real test under a watchdog: `example.com` fetched with no proxy setting, the public address changes, then after the stop the address is back and no core is left (`tools/tun_run.ps1`, `tools/tun_watch.ps1`, gated by `KVN_E2E_TUN=1` and `KVN_TUN_WATCHDOG`). AmneziaWG: the config goes to the helper's stdin (the private key never touches the disk), events are JSON lines matched by identity (`AmneziaEventReader`), the physical uplink comes from `GetBestInterfaceEx` (`PhysicalUplink`), and the lazy handshake is triggered by a SOCKS5 probe wave and proven by the helper's own stats; real server: connected in 1.7 s, a real page loads. **Parallel start:** the sidecar and the sing-box front come up at the same time (the front's outbound connects lazily), so a connect takes the slower of the two, not the sum. Measured on the real servers, sequential to parallel: VLESS 805 to 427 ms, Hysteria2 761 to 377 ms, AmneziaWG 1743 to 1119 ms, TUN 1610 to 894 ms; the first failure cancels the other and teardown stops the front first. Open in M3: peer-name resolution through bootstrap DoH (the system resolver is used now), WinDivert release, Naive, restart-free server switching, TUN with Hysteria2 and AmneziaWG (the TUN test covers VLESS only). supervise sing-box + Xray/Hysteria/Amnezia/Naive; TUN and proxy modes; a real page through the chain on win10.
- **M4 features:** selection/probes, WARP entry, IPv6-first, masking (Zapret/winws2), service slots, routing editor, diagnostics.
- **M5 product:** installer + updater (decided later), reports, migration, tour, localisation (Russian UI), accessibility.
- **M6 beta** next to the Python app, then the stable release flow (same gates: clean main, production signing, host gates, immutable assets).

## Open decisions

- Updater design (reuse the existing signed-zip update store vs a new channel); installer = own small installer (prototype exists) vs MSIX.
- Where the repository lives (new Forgejo repo under `zapretkvn`); the prototype stays as a design reference.
- Shrinking the package: the Windows App SDK meta-package pulls ONNX/DirectML (~40 MB) that the app never uses; reference only the needed components.

## Real-data test setup (how M1 is proven)

- `tools/golden_nodes.py` runs the Python importer on win10 against the real test subscription (`~/.config/kvn-test-subscription`,
  already on win10), saves the raw answers and a hashed shape of every node to `C:\Users\privacy\kvn-golden` (private, never in git,
  never printed) and prints counts only.
- `tests/Kvn.Tests` (xUnit) parses the SAME raw answers with the C# importer and compares shapes node by node; without the folder
  the tests are skipped ("unproven"), never faked. Run on win10: `dotnet test` in `tests/Kvn.Tests`.
- Not covered by real data (the test person has only VLESS, Hysteria2 and AWG): VMess, Trojan, Shadowsocks, TUIC, Naive, SOCKS, HTTP,
  JSON subscription bodies, port hopping. Those ports throw `NotPortedException` until ported, and stay "unproven" until real data exists.

## First real dev build ("Dev 1"): what it must do before it is released (owner 2026-11-27: no prototypes, a ready dev version)

Dev 1 is released as soon as ALL of these are true, each proven on win10 with real data and real cores; nothing here is sample data:

1. **Real servers:** subscription URL added in the UI -> fetched -> parsed (M1) -> real server list with real flags, sorting, search.
2. **Real connect:** one click connects the selected server through its native core (VLESS -> Xray, Hysteria2 -> Hysteria, AWG -> Amnezia)
   behind sing-box (TUN and system-proxy modes), using the pinned core bundle of the Python app (same lock, same patches). Proof: a real
   web page and the real public IP through the tunnel.
3. **Real state:** connected/disconnected/error from the supervised processes, real traffic counters feed the chart, peaks and the launch counter.
4. **Clean exit:** cores die with the app (job object); no stray `xray.exe`/`sing-box.exe` after close or crash.
5. **Safe data:** settings and servers stored locally, secrets never in logs.
6. **Package:** portable zip + installer built by the pipeline in `kvn-ui-spike`, a visible "dev build" label, and a release note that says
   what works and what does not (VMess/Trojan/SS/TUIC/Naive, routing editor, Zapret masking, WARP entry, updater arrive later).

Dev 1 intentionally excludes everything not needed to connect and stay connected. Work order to reach it: M1.2 outbound conversion (in
progress), M2 planner for the three real protocols, M3 core supervision, wire the UI to the real services, package. The Python app keeps
shipping to users until a later build is stable enough to replace it.


## Dev 1 status (2026-11-27)

All six Dev 1 conditions are met and proven on win10 with real data (details in the commits and in `.memory/ui-prototype-wpf-vs-winui-2026-11-27.md`):

1. Real servers: a subscription added in the app is fetched over HTTP, parsed by the importer proven equal to Python, and shown with real flags, protocol and the native core that owns it.
2. Real connect: VLESS (Xray), Hysteria2 (Hysteria) and AmneziaWG (Amnezia) behind sing-box in TUN and system-proxy modes; a real page and a changed public address through the tunnel.
3. Real state: states come from the supervised processes, the traffic chart is fed by the clash API stream, peaks and the launch counter persist.
4. Clean exit: the system proxy is restored first and synchronously, cores die with the app (job object, also when the app is killed), a crashed run is repaired at the next launch.
5. Safe data: `state.dat` is DPAPI-encrypted, secrets are redacted in the journal and `logs\app.log`.
6. Package: portable zip and installer built by `tools/win10_pack.ps1`, checked installed, updated and uninstalled by `tools/win10_install_e2e.ps1` (since 1.0, see `docs/design/install-update-1.0.md`); the core bundle is the minimal set (sing-box, Xray, Hysteria, Amnezia, wintun, rule-sets): no geo data and no naive, proven by the real-core tests.

Design rules learned the hard way: library code that is started from the UI thread and awaited later must run on the thread pool (a blocked UI thread deadlocked the stop); real-core tests share ports and are one xUnit collection; the framework teardown crash on exit is avoided by ending the process after the cleanup; the guide for users is `docs/guides/first-steps.md`.

## Services page: ready-made settings per service (0.9.50, owner 2026-12-18)

- Every built-in service (`src/Kvn.Slots/SlotCatalog.cs`) has a mode: off, main server, own server, direct. The config alone holds the mode: own server = the service slot `zapret-slot-<id>` (runtime adds its server pool and helper), main server / direct = a selector `zapret-app-<id>` whose single member is `proxy` / `direct`, with the service's route rules pointing at it (`SlotConfig.Apply(config, modes)`, `SlotConfig.Modes`). The runtime never touches `zapret-app-` selectors.
- The single AI service of 0.9.0-0.9.49 (`zapret-slot-ai`) is split by company into `openai`, `anthropic`, `gemini`, `otherai`; `SlotConfig.MigrateLegacy` and `SlotController.MigrateLegacyAi` (old pin copied to all four) run when the page model is built. The frozen Python parity corpus still runs against `SlotCatalog.Legacy`.
- Programs that ignore the Windows proxy (codex.exe reads the WinINET proxy for HTTP but the proxy variables for its websockets; Claude Code and Gemini CLI read only the variables): while the Windows proxy is ours, `EnvProxy` sets `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY` and `NO_PROXY` (localhost and private nets) in `HKCU\Environment`, with the same crash-safe marker logic as `SystemProxy`, and gives them back on every path that gives the Windows proxy back. Switch: «Переменные прокси для программ».
- «Запустить через VPN» / «Терминал через VPN» start the program through `UnelevatedLauncher`: the shell's token (the app runs `requireAdministrator`; an agent must not inherit administrator rights) and the person's environment with the tunnel's variables on top. Proven on win10: the child sees `HTTPS_PROXY` and runs at Medium integrity (S-1-16-8192). Store (MSIX) apps cannot be started from their file: the button closes them and asks the person to reopen from Start.

- Mass-check cost on Windows (2026-12-21, win10, `MassCheckCostDiagnostic`, `KVN_MASS_N=100`): 100 random servers of the real 334-server VLESS test subscription, the production `PingService` (8 at once, a temporary core per server), ALL CPU counted by a Job Object (the test host and every core that has already exited): 54 s wall, 12.0 s of CPU (user 6.3, kernel 5.7), of it the app process 4.8 s and cores and helpers 7.2 s, 206 processes started, 0.12 s of CPU per server, 0.22 cores on average. Android spends 0.28 s per server on the phone (584 servers, 161 s). Nothing in the Windows pass stands out, so no change was made; rerun the diagnostic before touching the pass.

## Calm loop of the connection button (2026-12-21, owner: «такую же анимацию для Windows», «только на главной и только открытая», «включаем всегда»)

The button of the dashboard scene (`ConnectionScene`: disc, ring, ticks, icon, focus ring) sits in three nested canvases and leans towards a point that circles round it once in 9 s while rocking a few degrees in the plane of the screen, forever; the same motion as the Android main button.

- **Compositor, not frames.** The motion is Composition expression animations on the three canvases' visuals (outer: perspective matrix; middle: rock `Amount * 4 * Sin(2 * Phase)`; inner: a 22 degree angle about the axis `(-Sin(Phase), Cos(Phase), 0)`) driven by ONE property set (`Phase` 0..2 pi linear loop, `Amount` 0..1 fade in 0.6 s / out 0.4 s). The app schedules no frame callback and no timer for it, so the earlier work «the frame callback unsubscribes itself at rest» is untouched.
- **When it runs** (`AnimationPolicy.IdleLoops`, tested): the window is visible (shown and not minimized), the page that holds the button is open (`Loaded`/`Unloaded`), the system's «show animations» switch is on, no connect or disconnect is in progress, and the machine has a graphics card. Focus is not asked, and power saver does not stop it (owner decision, the same as Android). Without a card it stays off: a compositor loop cost 33-52 % of a core on the GPU-less test VM (2026-11-29), which is not light.
- **Proof on the render VM** (no card, so the rule keeps it off there): `tools/win10_idle_shots.ps1` holds the loop at four points of the circle (`KVN_SHOT_IDLE_PHASE=<degrees>`) or runs the real loop with the card rule overridden (`KVN_SHOT_IDLE_PHASE=run`, phases from `C:\Users\privacy\kvn-idle-phases.txt` because the scheduled task does not inherit the environment). The pictures show the lean and the rock, and in the real run the idle and the trickle pictures (seconds apart) stand differently while two runs at the same moment agree. The first design put the loop on the compositor as an endless keyframe animation, assumed free with a graphics card.
- **Measured and changed (2026-12-21, owner's PC, GTX 1650 SUPER, 170 Hz monitor, 1.0.0):** with the dashboard open behind other windows the app took 25-28 % of a core: the window thread 3.5 % (the calm wave, about 11 frames a second) and the compositor thread 18 %. The WinUI compositor runs inside the app's process and draws every refresh of the monitor while ANY composition animation runs, so the «free» loop cost 170 frames a second. Since then the loop moves in steps: a timer of the window thread sets the three rotations twelve times a second (`AnimationPolicy.IdleStepSeconds`, `IdlePhase`, `IdleFade`, tested in `IdleLoopStepsAndFades`), as Android does (10 a second). `tools/win10_idle_cpu.ps1` measures the open dashboard with the loop forced on: on the VM (60 Hz, no card) the process fell from 6.4-7.6 % to 1.4-2.8 % of a core and its compositor thread from 2.8-4.1 % to about 1 %; two runs of `win10_idle_shots.ps1` with `run` show the button standing differently, so it still moves. The owner's PC is measured again after the release.

## Install, update and uninstall since 1.0 (2026-12-21, owner: «нормальный установщик», «нормальное обновление», «без удаления всей папки»)

Design and reasons: `docs/design/install-update-1.0.md`. In short: the program deletes only files it can name (the ledger `install-files.txt` at the package root; no recursive delete of any folder that could hold the person's files: the 0.9.x uninstaller deleted the install folder whole). The installer is a wizard that installs for all users (Program Files, HKLM, the common Start menu) and lays the payload over an existing copy file by file; a per-user 0.9.x copy is moved. The update stages only the files that change (`update\files` + `update\plan.json`), the launcher (which now asks for administrator rights itself) moves each old file into `update\backup` and the new one into `app\`, a confirmed start deletes the backup by name, a build that never confirms itself gets its old files back. The 0.9.x apps reach 1.0 through their own whole-folder swap; the 1.0 launcher then confirms that swap and removes `app.prev` file by file. The old Python app's import code is gone from the app (owner 2026-12-21: «удалим весь питон код полностью», «новая эра программы»; only the app's code: the release and test tools in Python stay).

Proof on win10 with real packages (`tools/win10_install_e2e.ps1`, 2026-12-21): 0.9.57 per-user copy moved to Program Files (HKCU entry and old files gone, user data kept), the ledger names all 932 installed files, an install over the same version rewrites nothing that is unchanged, an update between two 1.0 builds staged 16 of 929 files and applied, confirmed and cleaned them, autostart goes through the app's own sign-in task, an install straight into a folder with the person's files and its uninstall removed only the program, the Program Files copy uninstalls to nothing, and the 0.9.x launcher's swap to 1.0 is confirmed by the new launcher.
