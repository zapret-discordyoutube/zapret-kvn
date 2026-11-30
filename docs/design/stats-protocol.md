# The new app on the statistics site (`/api/zapret/kvn/wait`)

Owner decision 2026-12-01: the C# app (0.9, builds `dev` now, `stable` later) is counted on the site «Кто сейчас на связи» like the old Zapret KVN, dev and stable apart. Depth chosen by the owner: **present + reports now, queue and staged grants later.** Nothing on CT 204 is changed from the app side; this file is what the web session needs to know.

## What the app does (shipped in the next Dev build)
`ReleaseWatcher` (src/Kvn.Services/Updates) is a port of `release_watch.py`. One long question at a time to `https://git.zapret.moe/api/zapret/kvn/wait` (routes: direct, through the tunnel when connected, bypass), with the same words as the old app:

| parameter | value |
|---|---|
| `channel` | `dev` or `stable` (the build's own channel) |
| `known` | the running version, four parts: `0.9.0.33` (the old app sends three: `0.8.144`) |
| `hold` | `0` for the first probe; `45` in the first two minutes; `15` when busy; otherwise the server's default |
| `busy=1` | a game, video or presentation over the whole screen now or within 10 minutes (same rule as `zapret_update/screen.py`) |
| `act`, `run`, `scr` | `window`/`tray`/`fullscreen`; `1` when the tunnel is on; the screen code (`5p`, `2f`, …) |
| `ticket` | the place in the queue, once the server gave one |
| `prev`, `took`, `via`, `dl` | once after a successful update: version it came from, seconds from the start of the update to the first run of the new version, `files`, KiB fetched |
| `fail`, `why` | once after an update the launcher rolled back: the version that did not stay and a code (`swap` today; shape `[a-z][a-z0-9]{0,15}`) |

Enabled only when the person's «Обновлять программу самой» is on. Pauses as in the old app: 60 s, 120 s, then 180 s after failures; 120 s after a quick empty answer.

## Real replies seen from the server (2026-12-01, `hold=0&run=0`)
- `channel=dev&known=0.9.0.33` → `{"channel":"dev","version":"","changed":false}` (the server has no dev release: the dev channel exists but is empty)
- `channel=stable&known=0.9.0.33` → `{"channel":"stable","version":"0.8.144","changed":false}`

Kept as corpus files `tests/Kvn.Tests/corpus/wait-reply.{dev,stable}.json`.

## What the app needs from the server (to be passed to the web session; nothing is blocking the first stage)
1. Count `channel=dev` programs with four-part versions in `online.dev`, `online.versions` and `users_today.dev` (the JSON already has these fields; they are 0 now).
2. Accept `prev`/`took`/`via`/`dl`/`fail`/`why` from the new app unchanged (`via=files` and `dl` buckets are already in `updates_24h`).
3. For the QUEUE and staged grants (next stage, not now): learn the dev and stable releases of the new app. Its releases are not Forgejo releases of `zapret-kvn`: they are signed channel pointers in the `update-channels` branch of `zapretkvn/zapret-kvn` (Forgejo) and `zapret-discordyoutube/zapret-kvn` (GitHub), file `<product>/<channel>.json` (see docs/design/update-system-v2.md). The server would read the pointer, compare versions as four-part numbers, and answer `changed` with `version` in the same shape as today.
4. Site presentation: the «Zapret KVN» tab should list the 0.9 builds with their channel (`dev`), not add them to the stable «100 % на последней версии» (they are a different line from 0.8.144).
