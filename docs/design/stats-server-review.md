# The statistics service and the new app: review of 2026-12-01 (web/server session)

Scope: what `zapret-kvn-update-wait` and `zapret-kvn-update-stats` (CT 204 `infra`, `/opt/zapret-update-wait/`) do with the questions of the new C# app (Dev 34, `0.9.0.34`), read against `stats-protocol.md`. Nothing in production was changed. Real captures are in `stats-captures/` (see "How it was tested").

## 1. What the service does with the new app's words

The service source is the same file for the GUI, KVN and Android (`update_wait_service.py`, 2544 lines) plus the aggregator (`update_wait_stats.py`, 1241 lines, a oneshot run every minute by `zapret-kvn-update-stats.timer`; it needs no restart when edited). The KVN instance runs with `--repository zapretkvn/zapret-kvn --package zip --stages 5,25,100 --hold 75 --by-files-since 0.8.27`.

| Word | Server behaviour | Verdict |
|---|---|---|
| `channel=dev` / `stable` | Both channels exist (`CHANNELS`); answer `{"channel","version","changed"}` | OK |
| `known=0.9.0.34` (four parts) | `VERSION_RE` allows 2–4 numeric parts; `version_key` pads to four parts, so `0.9.0.34 > 0.8.144` | OK |
| `known=0.9.0.34-dev` | 400 | Not a problem: the app sends four numbers |
| `hold` | `0` = no wait; otherwise capped by `--hold 75` | OK |
| `busy=1` | no grant, counted as `held=busy` and in `online.busy` | OK (no release to hold yet) |
| `act` | `window` / `tray` / `fullscreen` are in `ACTIVITIES` | OK |
| `run`, `scr` | `run` 0/1; `scr` matches `[1-7][fbpso]?` and the app's letters are `f b p s o` | OK |
| `ticket` | read only when a queue forms | OK (no queue for an unknown version) |
| `prev` + `took` | counted in `done` only if `is_newer(known, prev)` and the client has not reported this version before; one report per client address and version | OK, but see gap 2 |
| `via=files`, `dl` (KiB) | `files` is in `VIA_CODES`; `dl` goes to the buckets `mb1 mb3 mb10 mb30 mb100 big` | OK; they show in `updates_24h.via` and `.dl` |
| `fail` + `why` | counted only if the failed version equals the channel's rollout version (`Rollout.first_time` checks `self.version(channel) == version`) | **GAP 1** |

## 2. Gaps found (all reproduced, see captures)

1. **Rolled-back updates are not counted.** `fail=0.9.0.34&why=swap` on `channel=dev` leaves no trace: the service has no dev release, so the version never equals a rollout version. `updates_24h.failed` stays 0 and `why` stays empty. Same on `stable` while the service only knows 0.8.144.
2. **Successful updates of the new app are not in "программ обновилось за сутки".** `updates_24h.done` is the sum of `came`, which counts a program only when `known` equals the channel's latest. `via` and `dl` are counted (they go through `flat_codes`), `took` is kept per version but shown only for known rollouts. Four success reports gave `done: 1` (my one old-app grant) and `via.files: 4`.
3. **The "на последней версии" figure is wrong the moment a 0.9 program is online.** The page computes `share = programs on latest[channel] / online.total` (`home.js`, function `render`). `latest` has no `dev` key, so every dev program is in the denominator and never in the numerator: one dev program among 99 stable ones turns 100 % into 99 %. Trial: five programs online, one on a latest, the page would show 20 %.
4. **A new-app program on `stable` lands in the "ещё не обновились" tail.** `tail_now` counts everything that is not exactly `latest[channel]` as "old". A stable `0.9.0.34` is newer than `0.8.144` but is counted as old (`tail.stable.old: 1` in the trial). Only a problem once the new app has a stable build.
5. **The page and the stats see no release of the new app at all.** The Forgejo reader skips every new-app release twice: the tag `v0.9.0-dev34` does not match `VERSION_RE` and the asset is a `.pack`, not a `windows` `x64` `.zip`. That is why `dev` is empty; it also means no `rollouts` row, no stage ladder and no `came`/`granted` tracking for the new app.
6. **The site front end is not on CT 204.** The "Кто сейчас на связи" section is `custom/templates/home.tmpl` plus `custom/public/assets/zapret-moe/home.js` of Forgejo in **CT 205** (the Forgejo session's zone). CT 204 serves only `stats.json` (nginx `forgejo-site.conf`, `alias /var/lib/zapret-update-stats/kvn/stats.json`).

What already works end to end (trial on the real service code, and the live site earlier): 0.9 builds appear in `online.versions` with `channel`, `count` and per-version `users`; `users_today.dev`/`total` and `users_by_version_today` count them (the live JSON already shows `users_today.dev = 2`); `online.busy`, `activity`, `running` and `screen` include them; `peak_24h` and the 24 h series count them in the `dev` column. `drawVersions` already prints `<version> · <channel>` for every row, so the tab lists 0.9 builds with their channel today.

## 3. Site presentation (item 2): proposal, nothing applied

- Listing 0.9 builds with their channel: already done by the page.
- Not counting them in the stable "100 %": the right fix is that the **dev channel gets its own `latest`** (the pointer's version, see section 4). Then the page's existing rule "on the latest of its own channel" does the right thing without any front-end change, the KPI "последняя версия Dev" appears by itself (`show('latest-dev', !!latest.dev)`), `drawVersions` marks the row «последняя», and `came`/`fail`/`took` work for the dev line (gaps 1, 2, 3, 5).
- It is not "only a front-end/JSON change on CT 204": the front end is CT 205 and the JSON cannot know dev's latest without reading the pointer. So I did not edit anything.
- Interim option, if the owner wants the page right before the service work: a restart-free change in the aggregator only (`update_wait_stats.py`, a oneshot): add `latest.dev` from the dev pointer to the public JSON. This fixes the percentage (gap 3) and the KPI, but not gaps 1, 2 and 5. It would be thrown away by the full design.
- When the new app gets a **stable** build while 0.8.x apps are still online, one channel has two latests (0.8.144 and 0.9.x). Until the bridge is finished the page needs `v.latest` per row from the JSON (a small change in `home.js`, CT 205, to be asked of the Forgejo session). After the bridge the stable line has one latest again.

## 4. Queue and staged grants for the new app (item 3): design AGREED by the owner 2026-12-01, implemented and tested, NOT deployed

Principle (unchanged): the app's own signed pointer path stays authoritative. The service only says "a newer version exists"; a false or missing signal cannot install anything, because the app then reads the signed pointer and the signed list itself.

**What the service reads.** The two small files of the `update-channels` branch, from Forgejo inside the container network (no API limit, no GitHub):
`http://10.10.10.15:3000/zapretkvn/zapret-kvn/raw/branch/update-channels/{dev,stable}.json` with `Host: git.zapret.moe` (the same route and header the Forgejo reader already uses), with `If-None-Match`, polled like today (`--poll`). The real dev pointer today (`stats-captures/dev-pointer-0.9.0.34.real.json`):
`{"schema":1,"product":"zapret-kvn-next","channel":"dev","version":"0.9.0.34","issued":1796078561,"manifest":"update-manifest.json","mirrors":[…],"withdrawn":[],"rollout":100,"key":"kvn-2026a",…}`. `stable.json` answers 404 today (nothing stable published).

**What it checks.** Size ≤ 64 KiB, `schema == 1`, `product`/`channel` as expected for the file, `version` matches `VERSION_RE`, `issued` never goes back (kept in the state directory). It does **not** verify the Ed25519 signature: it never installs anything, and the app verifies. It may additionally require `update-manifest.json` to answer on the first mirror before announcing (the same idea as the "release has its file and checksum" rule of `ready_release_channel`).

**How it maps onto what exists.** The reader returns `{channel: (version, size)}` exactly like `read_versions_forgejo`, so `_apply` → `Rollout.begin` → `versions[channel]` work unchanged and the version comparison is the existing four-part `is_newer`. `latest.dev` then exists in every series line, so `online_now`, `tail_now`, `step_rows`, `came`, `granted`/`new`/`fail` tracking and the `rollouts` table cover the new app with no change in the aggregator.

**Lines.** `dev` belongs to the new app only (the old app has no dev). `stable` = the higher of the Forgejo stable release and the stable pointer. Old apps (`known` three-part, 0.8.x) keep reading the Forgejo-derived version; the new app (`known >= 0.9`) reads the pointer-derived one. This keeps an old app from being signalled about a version its own updater cannot find.

**Rollout and withdrawal: the pointer is the one authority.**
- The pointer's `rollout` percentage is decided by a hash of the install id, which the server never sees; a second, address-based staging in the service would be a second policy. For pointer-fed channels the service uses a single stage (no `5,25,100` ladder of its own) and signals only when `rollout == 100`, as `held=stage` before that (the site already draws this); `rollout == 0` shows as halted. Reason: the app remembers the version after one signal, so a signal sent at 40 % would not be repeated for the other 60 % at 100 %.
- `withdrawn` maps onto the existing `revoked.json` mechanism: a program that sits on a withdrawn version gets the signal at once, past `busy` and stages. The service's automatic halt on failure reports must not block a pointer-driven release more than the pointer does; it only withholds the signal, never the app's own check.
- Rollback path stays in the pointer (`rollout 0`, `withdrawn`), not in the service.

**Queue (`--bandwidth-mbit`).** The download queue is a budget of the server's channel, and the cost of a grant is the size of the update. The new app downloads changed files from Forgejo or GitHub mirrors (via files), so the cost would come from the signed list diff (`manifest_cost`), which needs the service to understand the new list format. Open question: use a flat small cost for the new line at first (effectively no queue), or teach `manifest_cost` the new list. I recommend the flat cost first; the real traffic is small (`dl` buckets of the old app: median under 10 MiB).

**Changes it needs.** `update_wait_service.py`: a pointer reader, a line rule for `known >= 0.9`, a single-stage option per channel, `withdrawn` → revocations, a persistent `issued`. The stats side needs nothing for dev, and `home.js` (CT 205) needs the per-row `latest` only for the stable coexistence. A restart of `zapret-kvn-update-wait` (waiting programs get a closed connection and ask again after their pause, 60 s in the new app; the unit already has `Restart=always`) is the only production action; tests would be real captures of the pointer files and the real service replies, as in section 5.

## 5. How it was tested (rule 9)

No invented configuration and no traffic to the live service. A private instance of the production code (same file, same flags, same real Forgejo release source `zapretkvn/zapret-kvn`) ran on CT 204 on its own socket and its own temporary statistics directory; it was driven with the exact query shapes of `ReleaseWatcher.BuildQuery` and `UpdateReports`; the real aggregator then produced the public JSON from that directory. The instance and its directory are removed. Production services were not restarted or changed.

Files in `stats-captures/`: `trial-replies.txt` (every request and the real reply), `trial-series-line.json` (the minute line the service wrote), `trial-public-summary.json` (the aggregator's JSON for it), `trial-driver.sh` (the requests), `dev-pointer-0.9.0.34.real.json` and `.sig` (the real pointer pair), `live-stats-2026-12-01.json` (the live site's JSON before the work, for comparison). The two live replies of `stats-protocol.md` (`wait-reply.dev.json`, `wait-reply.stable.json`) are byte-identical to what the trial instance answered to the same questions. Caveat: client addresses in the trial are documentation addresses (`198.51.100.x`) because the service counts one report per address; one request in the driver ("same report again") used a new address by mistake, a repeat from the same address was sent separately and was ignored as designed (the dev success report count in the series line is 3, not 4).

## 6. Asks to the app session

None needed for this stage: the words, the four-part version, `via=files`, `dl` and `why=swap` are all accepted as sent. One thing to check on the app side: `StartReleaseWatcher` is switched on by `Cfg.AutoUpdate && Cfg.SharePresence`, while `stats-protocol.md` says only «Обновлять программу самой»; the two texts should say the same.

## 7. Implementation status (2026-12-01)

Owner answers: full design; the pointer is the only rollout authority; the Forgejo session was asked about the per-row `latest` flag.

- **Code:** commit `64a2966` in `zapretgui/private_zapretgui` (`another/update_wait_service.py`, `install_update_wait.sh`, `tests/test_update_wait_pointer.py`, real fixtures in `tests/fixtures_kvn_pointers/`). New options, all off without `--pointer-source`: `--pointer-source forgejo:<url>`, `--pointer-channels dev`, `--pointer-repository`, `--pointer-cost-kib` (default 1024). The GUI and Android instances run the same file and are unchanged (148 existing update-wait tests pass; 27 new ones).
- **Tests on real data:** the live dev pointer pair and the app corpus' real pointers (rollout 40 + withdrawn, older `issued`). A mutation run without a dev pointer reproduces gaps 1 and 2 exactly; with it they are counted.
- **End-to-end (private instance, real Forgejo pointer, real aggregator), `stats-captures/patched-e2e-*`:** `latest = {stable: 0.8.144, dev: 0.9.0.34}`; `known=0.9.0.33` gets `{"version":"0.9.0.34","changed":true}`; `known=0.9.0.34` gets `changed:false`; the failure report gives `updates_24h.failed 1`, `why {swap: 1}`; success reports give `done`; `rollout.dev` appears; `/health` shows the pointer (`version`, `issued`, `rollout`, `withdrawn`). Stable answers are unchanged.
- **Forgejo session:** the homepage now honours a boolean `latest` per `online.versions` row (repository `zapretdiscordyoutube/homepage`, commit `0ecf7ce`), falling back to today's rule. Nothing is needed from it for dev. Its KPI "последняя версия Stable/Dev" still shows one value per channel.
- **Not done on purpose:** the stable pointer (`--pointer-channels dev,stable` later, with the owner's bridge decision; the stable coexistence needs `latest: true/false` per row from the aggregator at that time); the `issued` floor is kept in memory only (the first read after a restart is accepted; versions still only grow); no manifest-reachability check before announcing.
- **Deploy (waits for the owner's go; the only production action):** on CT 204 copy the new `update_wait_service.py` into `/opt/zapret-update-wait/`, append `--pointer-source forgejo:http://10.10.10.15:3000 --pointer-channels dev` to the `ExecStart` of `zapret-kvn-update-wait.service` only, `systemctl daemon-reload`, `systemctl restart zapret-kvn-update-wait`. Rollback: restore the previous file and `ExecStart`, restart again. GUI and Android units are not touched or restarted.
