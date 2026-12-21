# File-level updater (design, 2026-11-28)

Owner decision 2026-11-28: the file-level updater of the C# app is a new design written properly in C#, not a port of the Python `delta_zip` / `app_updater` / `auto_update`.

## Why not whole installers

A Dev package is about 100 MB, of which the native cores (sing-box, Xray, Hysteria, Amnezia, naive, winws2) are most. Between two versions the cores almost never change, the app files change every time. Downloading the installer again moves 100 MB for a 5 MB change, and it is also the only thing a peer on the local network could hand out.

## Shape

1. **One pack, fetched by ranges.** A release is a signed list (`update-manifest.json`, the Ed25519 check already in `ReleaseManifest`) of files: path, size, SHA-256, and where the file lies in one **pack file** (`package-<version>.pack`: every file Brotli-compressed, one after another; `offset` and `zsize` per file in the list). One release asset, not hundreds, so the release page stays readable and GitHub's limit on assets is never in play; a client downloads only the byte ranges of the files it lacks (neighbouring files share one request). Brotli is built into .NET: no extra native code. The installer stays as the first-install and fallback asset.
2. **Plan, pure and tested.** `UpdatePlan.Make(manifest, inventory)` takes the signed list and the hashes of the installed files and returns the files to keep, to reuse under another name, to download (with the compressed size), and whether the installer is cheaper (more than 70% of the pack changed, or the release has no pack).
3. **Fetch.** `PackFetcher` asks neighbours first (the existing sharing client, `ShareClient.PrefillAsync`, by hash), then the release host by ranges. Every file is checked against the size and SHA-256 of the signed list the moment it is written, and the whole staging folder once more at the end. The address and the server are not trusted, only the hashes: a hacked mirror or a neighbour cannot hand out a wrong file.
4. **Stage.** `<root>\update\stage` is built beside the running app: unchanged files are hard-linked (copied when the volume has no links). Nothing of the running app is touched until the whole folder is verified.
5. **Swap by the launcher.** A folder with a running exe cannot be renamed, and the app cannot swap itself. The package root already holds `ZapretKVN.exe`, the small launcher outside `app\`. The app writes the journal (`update\journal.json`, phase `staged`) and starts `ZapretKVN.exe --apply-update`; the launcher waits until `app\` can be renamed (a running exe keeps it busy: that is the check), renames `app` to `app.prev` and `stage` to `app`, and starts the app. A normal launch resolves a pending journal first too, so a staged update is also applied by the next start. Every step is journaled; `Kvn.Swap.AppSwap` is a dependency-free library used by the launcher and the app.
6. **Health and rollback.** The new app writes `update\ok` after 20 s of life. A journal in phase `swapped` without it counts launcher starts; after three unconfirmed starts the launcher swaps `app.prev` back, marks the version bad (not offered again) and starts the old one. A confirmed start deletes `app.prev`. One previous generation is kept.
7. **User data** (`%APPDATA%\ZapretKVN-next` or `data\` beside a portable copy) is outside `app\`, so a swap never touches it. The new version adopts its own signed list for the sharing at its first start (`update\next-manifest.json` is copied to `data\runtime\installed-manifest.json`).

Not covered by files: the launcher itself (`ZapretKVN.exe`) and the uninstaller. A release that changes them goes by the installer; the list says nothing about them.

## A route that goes silent (2026-12-22)

`HttpClient.Timeout` ends with the headers when the body is read as a stream, so a server or a path that stopped in the middle of a file held a download for ever. `StallGuard` puts a limit of 25 s on the wait for the headers and on every single read of a body. A silent read is an `IOException`: the fetcher asks for the rest again (Range), and after its retries goes to the next route. The retries are counted from the last file that arrived, so a slow but moving download is never given up. Proof: `UpdaterTests.A_download_that_goes_silent_is_asked_again_and_a_route_that_stays_silent_is_given_up` on the real packages 1.0.0 and 1.0.1.

## What stays separate

- The signed list reader and the key check: `ReleaseManifest`, `Ed25519` (already proven against the real v0.8.140 list).
- Announcing and downloading policy (when to check, when to ask the user): the existing Updates page and `UpdateSettings`.
- The release side: `tools/win10_pack.ps1` builds the package and runs `kvn-packtool` (`PackBuilder`) to write the pack and the list; `tools/publish_dev_release.py` (CT 201) signs the list with the owner-held key and publishes a draft that becomes a pre-release only after every asset is uploaded and checked. The list names `product=zapret-kvn-next`, `channel=dev`; stable channels never see a Dev list.

## Tests (real data only)

- `UpdatePlan` on two real package folders (the real Dev 1 and the real Dev 2 outputs): the plan's download size equals the sum of the files that really differ.
- Fetch and stage against a real socket server that answers HTTP ranges over the real pack, with a cut connection in the middle (resumed) and with one flipped byte (refused, the file does not stay in staging).
- Swap on a real package root holding the real Dev 1 folder: the new folder is staged, swapped, confirmed; a build that never confirms is rolled back; a folder with a file in use waits and loses nothing. Run through the real launcher exe in the real-app check.
- Peer path: the real `ShareServer` serves the new folder by hash and the fetcher takes the files from it with the release host closed.
- Unproven until done on the real thing: a real second computer for the peer path, and the Windows installer-only first install path (unchanged).
