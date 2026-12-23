# Update system v2 (design proposal, 2026-11-29)

Owner decisions of 2026-11-29 (messages in this chat):

1. The update system of the C# app is **redesigned completely**, including **auto-updates**.
2. **Dev builds are published like stable ones**: same hosting layout, same Telegram announcement in the **same Telegram channel** (answer: «the same Telegram channel»), automatically with the Russian release notes. They remain **two different update channels**: a Dev client never sees a stable list and a stable client never sees a Dev list.
3. The hosting layout is the same for both channels (answer: «same layout for both»): Forgejo first, mirrored to GitHub, announced by the bot.

This replaces the standing rule «Dev builds never go to public channels» **for the C# app only** (owner's new decision). The Android and Python release flows keep their rules.

## What the real tests taught us (why a redesign)

- GitHub API: 60 requests an hour per address, shared by every program behind it. **Proven on win10 on 2026-11-29:** the address was really limited (403, 0 of 60 left) and only the Atom fallback (Dev 12) got the release.
- The list order of GitHub releases follows the tag's commit date, not the version: Dev 10 once sat below Dev 9 and hid itself. Every «latest» is a guess made from a list.
- The owner's network blocks TLS to GitHub by name: only the VPN route or the bypass-by-name route reaches it.
- The Telegram bridge only takes `X.Y.Z` versions, and Dev lives on GitHub only: Dev has no announcement, no Forgejo copy.
- Each of these was patched in the client (per_page, highest version, Atom, routes). The patches work, but they are fixes around one weak idea: **the client discovers the release by reading a host's release list**.

## The new idea: a signed channel pointer

Discovery stops depending on a release list. Each channel has one small signed file, the **pointer** (`channel.json` + `.sig`):

```
{ "product": "zapret-kvn-next", "channel": "dev|stable", "version": "0.9.0.13", "seq": 57,
  "manifest": "update-manifest.json", "issued": "2026-11-29T10:00:00Z",
  "mirrors": ["https://git.zapret.moe/zapretkvn/<repo>/releases/download/v0.9.0-dev13/", "https://github.com/<org>/<repo>/releases/download/v0.9.0-dev13/"],
  "withdrawn": ["0.9.0.11"], "rollout": 100 }
```

- Published as an asset of every release **and** as a fixed address that always answers with the newest one (Forgejo `…/releases/latest/download/channel.json`; GitHub `…/releases/latest/download/channel.json` for stable, a named tag-less address for Dev, see «Hosting»). Downloads are not API calls: no 60/h limit, no listing, no ordering by commit date.
- Signed with the same Ed25519 keys as the manifest. `seq` only grows: a client refuses a pointer with a smaller `seq` than the one it has seen (a stale mirror or a replayed old file cannot roll a client back).
- `mirrors` is the ordered list of hosts that hold the files of this release; the manifest (file hashes) stays the only thing that decides what is believed. A mirror, a neighbour or a proxy can hand out bytes, never trust.
- `withdrawn` names versions that must not stay installed (a bad release): the client moves off them to the pointer's version (a bad build is replaced, not left behind). `rollout` (percent) lets a release reach a part of the clients first; the bucket is a hash of the install id, so a client keeps its bucket.
- The old GitHub list reader stays as the **compatibility path**: Dev 1–12 clients read `releases?per_page=10` of the GitHub Dev repository and the Atom feed. The publisher keeps publishing there in the same way until the owner says the old clients are gone.

## Channels and hosting (same layout)

Owner answers of 2026-11-29: **no new repositories, the existing ones are used; the old code is completely deleted.** Chosen reading (asked and answered in the chat): both channels are published into the existing `zapretkvn/zapret-kvn` (Forgejo, first) and `zapret-discordyoutube/zapret-kvn` (GitHub, mirror), and the Python code is **archived** (owner 2026-11-29: «temporarily archived until we transfer 100 percent of its functionality, and then we will delete it») — an archive branch/tag keeps it, and it is deleted only after every function has been ported.

| | Dev | Stable |
|---|---|---|
| product / channel in the signed lists | `zapret-kvn-next` / `dev` | `zapret-kvn` / `stable` |
| version | `0.9.0.N`, tag `v0.9.0-devN` | `0.9.x`+, tag `vX.Y.Z` |
| release kind | pre-release | normal release |
| pointer file | `dev.json` + `dev.json.sig` | `stable.json` + `stable.json.sig` |
| Telegram | same channel as stable, post marked «Dev» | same channel |

- **The pointer lives on a branch, not in a release.** `releases/latest` skips pre-releases, so it cannot serve Dev, and the two channels must not share one «latest». Each repository gets an orphan branch `update-channels` with the four pointer files; clients read `https://git.zapret.moe/zapretkvn/zapret-kvn/raw/branch/update-channels/dev.json` (Forgejo) or `https://raw.githubusercontent.com/zapret-discordyoutube/zapret-kvn/update-channels/dev.json` (GitHub). Raw files are plain downloads: no API limit, no listing, no ordering by commit date. The pointer's `issued` (unix seconds) only grows, so a client refuses an older pointer than the newest it has seen (no `seq` is needed).
- **Python apps never see Dev.** A Dev release is a pre-release, and `releases/latest` (what the Python app reads) skips pre-releases on Forgejo and on GitHub. **This is a gate, not an assumption:** before the first Dev goes into `zapret-kvn`, the Python release tools (`windows/scripts/release_windows.py`, the updater of the Python app) are read for every place that lists tags or releases, and the first pre-release is checked against the real `releases/latest` of both hosts.
- **Stable into `zapret-kvn` is the bridge step.** A normal release there is what every Python app installs. The Python code is archived (not deleted), and a stable C# release is published, only after the bridge release exists and **only on the owner's explicit go with a written plan for installed Python apps** (unchanged from `stable-and-bridge.md`; the owner's repository answer does not replace that go).
- **Moving the installed Dev 1–12 clients.** They read the GitHub list of `zapret-kvn-next` and will not read a pointer. The last Dev built on the old reader (Dev 13) is published there once and carries the new client; from Dev 14 on everything goes into `zapret-kvn`. After that the old reader code and the old repository's publishing are deleted (owner: the old code is completely deleted).
- One publisher, `tools/publish_release.py --channel dev|stable` (CT 201; replaces `publish_dev_release.py`): signs the list, publishes a draft to Forgejo, uploads and checks every asset, publishes, mirrors the files and the pointer to GitHub, refuses a `-dev` tag on stable and a stable tag on dev, then verifies from the real public addresses that the pointer names this release, and only then posts the announcement.

## The client

`UpdateService` (replaces `UpdateClient.FetchSignedAsync`'s role as the entry point; `UpdateClient`, `ReleaseManifest`, `UpdatePlan`, `PackFetcher`, `AppSwap` stay as they are):

1. **Find:** read `channel.json` from the first host that answers, in this order of routes: direct → the VPN's local HTTP port → bypass by name (trusted DoH + split ClientHello) → a neighbour on the local network (sharing: neighbours ask each other for the pointer too, newest `seq` wins; the signature decides). A host order is remembered per network, so a blocked host is not tried first again.
2. **Conditional requests:** `If-None-Match` (ETag) on the pointer: an unchanged channel costs one tiny answer.
3. **Fall back to the legacy list reader** only when no pointer host answers (old repositories, a host that does not serve `releases/latest/download`).
4. **Decide:** the pointer's version must be higher than the installed one (or the installed one is in `withdrawn`), `seq` must not go back, and the client must be in the `rollout` bucket. Then the signed manifest is fetched and verified as today.

## Auto-update (redesigned)

A small state machine in `UpdateVM`, persisted in `data\update-state.json`, no other behaviour:

`idle → checking → offered → downloading → staged → (applying) → applied | rolled-back`

Settings (one choice, «Обновления»; owner 2026-11-29: «always, or only in the background after restart, or at the first PC boot»):

- **«Сразу»:** check 60 s after the start, then every 6 h with a random 0–30 min jitter; stage in the background; restart into the new version as soon as it is staged (a short VPN break; the app comes back by itself).
- **«При следующем запуске»:** the same checks and staging, **no restart**: the launcher applies the staged update the next time the user starts the app (the app keeps working in the background until then).
- **«При первой загрузке ПК»:** the update is applied only by the first start of the app after the PC has booted (the autostart start), so a running session is never interrupted and a restart costs the user nothing.
- Reading to confirm: «only in the background after restart» is understood as the second mode (staged in the background, applied at the next start).
- «Только проверять» (shows the new version, downloads nothing) stays as a fourth, safe choice.
- Channel switch «Dev / Стабильный» next to it. Dev → stable is offered only when the stable version is higher; stable → Dev needs a confirmation (a Dev build may be less safe) and is never automatic.

Rules shared by all modes:

- **The server's word starts the same run at once** (`ReleaseWatcher` → `UpdateVM.OnReleaseSignal`, 1.0.10): it is given once per version, so it must check, download AND stage, not only check. Until 1.0.10 it only checked and the version waited for the six-hour timer (owner's PC, 2026-12-23). A signal during a running check or download is taken up when that ends; a failed background run is tried again after 30 minutes. Proof on win10: `tools/win10_update_signal.ps1`.
- **A swap that waits says why:** the launcher writes `update\wait.txt` (how long, which file, who held it) when the files of the program were not free for 3 s, and the new version puts it into its journal.

- A staged update that is overtaken by a newer release is re-staged from the staged copy (only the difference moves).
- A failed or stalled download resumes from the verified files; a 75 s stall abort and the retry through the VPN stay.
- **Outcome reports:** every outcome (offered, staged, applied, rolled back, and why) goes into the client report the app already sends, so a bad release is seen within hours; the publisher can then put the version into `withdrawn`.
- The `ok` marker after 20 s of life and the 3-start rollback stay (proven through the real launcher).
- The update never starts while the app is in a TUN session that is being switched, and never during the first-run tour.

## Telegram announcement (same channel)

- After the publisher verified the public pointer, it asks the bot over the existing bridge (`ssh kvn-bots kvn-publish …`) to post the Russian notes (`docs/release/devN-notes.md` or the stable notes) and the download links. The post carries the channel name («Dev» or «Стабильный») in the first line.
- **Needs a change on CT 202, which belongs to the bot's session:** `bots-bridge` accepts only `^\d+\.\d+\.\d+$` versions and the platform names `android|windows`; it needs a product (`windows-next`) and a channel flag, and a Dev version `0.9.0-devN`. I will not edit it myself: I send the bot's session the exact change and the tests I expect.
- The post text of a Dev release is the notes file as it is published on the release page: no separate hand-written text, so the two cannot differ.

## Compatibility and order of work

1. Pointer format, signer and verifier (`ChannelPointer`), `seq`/rollback tests on real captured pointers produced by the real publisher; **no synthetic pointers**.
2. Publisher `publish_release.py` (CT 201): Dev first, a **dry run against Forgejo only** (no public post), then the real Dev 13.
3. Client: `UpdateService` with the route ladder and the legacy reader as fallback; proven on win10 by (a) the real feed, (b) a really rate-limited address (done once on 2026-11-29: reproducible by calling the API 60 times), (c) a simulated name block, (d) the owner's network when the owner reports.
4. Auto-update state machine and the settings page; proven by the real self-update run (Dev N → N+1 with nothing clicked), plus the quiet-moment apply and a forced rollback.
5. Bot bridge change (the bot's session) and the first announced Dev release.
6. Stable flavour: same code, `Stable` record. **Nothing stable is published and the bridge is not started without the owner's explicit go** (unchanged).

## Open questions for the owner (asked in the chat)

- Answered 2026-11-29: direction approved; rollout and `withdrawn` from the first version; existing repositories; three apply modes (above).
- Still to ask, when the time comes: the explicit go and the plan for installed Python apps before the old code is removed from `zapret-kvn`; Authenticode signing of the setup (undecided, still blocks a smooth stable).

## Measured on the owner's real PC (2026-11-29, read-only, through the panel PC line)

Direct (no VPN, `curl.exe`, TLS to the real hosts), at 17:57 local:

| host | result |
|---|---|
| `github.com` pages, `releases.atom` | works (TLS 0.16 s) |
| `github.com/.../releases/download/...` | answers 302, then the redirect target fails |
| `release-assets.githubusercontent.com`, `objects.githubusercontent.com`, `gist.githubusercontent.com`, `raw.githubusercontent.com` | TLS reset in about 0.1 s (blocked by name) |
| `api.github.com` | TLS reset (this is why Dev 7 «Проверить» fails there) |
| `git.zapret.moe` (pointer, files, API) | TLS reset |

So on this network **every host of the pointer and of the release files is blocked directly**; only the GitHub HTML pages and the Atom feed answer. The only ways to the bytes are the VPN route and the bypass by name (trusted DoH + split ClientHello, proven so far only under a SIMULATED block). Consequences:

1. The route ladder is not an extra: it is the only path on the owner's network. It must be proven on THIS network (real block), not only on the simulated one.
2. The Atom feed on `github.com` is the one thing that always works directly: it names the tag. Keep it as the last-resort discovery (tag only; the signed list still has to arrive through a route).
3. The owner's installed app is Dev 7 (0.9.0.7, `C:\Users\Admin\Downloads\Zapret KVN`): its update check uses `api.github.com`, which is blocked, so it can never update itself. It needs one manual install of a newer build.
