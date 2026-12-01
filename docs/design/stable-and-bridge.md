# Stable channel and the bridge release (design, 2026-11-28)

Owner decisions of 2026-11-28 (answers to the design questions):

1. The new app takes over the update identity **product `zapret-kvn`, channel `stable`**, signed with the same keys, so Python apps see it as an update.
2. The Python apps are replaced by the **bridge release automatically, in place**. (I recommended an opt-in dialog and flagged that an automatic replacement leaves no way back; the safety measures below are what makes the automatic replacement acceptable.)
3. The new app **offers to import** servers, subscriptions, favourites and the main settings from the Python app on its first start.
4. Dev builds keep their own identity: product `zapret-kvn-next`, channel `dev`, GitHub pre-releases. They never see a stable list and stable never sees a dev list.

## How the Python app updates (what the bridge has to ride on)

Facts read from `windows/xray_fluent/updates` and `zapret_update`:

- The feed is the latest release of `zapretkvn/zapret-kvn` on Forgejo (`/api/v1/repos/zapretkvn/zapret-kvn/releases/latest`), with the same files mirrored to the GitHub repository `zapret-discordyoutube/zapret-kvn` (downloads come from GitHub first).
- The release holds `update-manifest.json` and `.sig`. The app verifies the signature with the two trusted keys (`kvn-2026a`, `kvn-reserve-1`), checks `product = zapret-kvn`, `channel = stable` and that the version is newer than the installed one, then takes the **archive** named in the signed list (`installer` entry), checks its size and SHA-256, unpacks it into a temporary folder and starts the `ZapretKVN.exe` of the unpacked build with `--apply-update`. That new build replaces the files of the installed copy while it is closed, with a journal and a rollback (`zapret_update.apply`, `updates/installer`), then starts it.
- So an update is "a new Python build that installs itself". The bridge is therefore **a Python build whose installer also installs the new app**.

## The one rule that keeps old and new apart: two feeds

Python apps read the latest release of the OLD repository. If the C# app published its stable releases there, every Python app would see a manifest whose archive is not a Python build and would try to install it. So:

- **The old repository ends with the bridge release.** The bridge is just the newest Python release (version 0.8.141 or higher), so every Python app updates to it like to any update. Nothing after it is ever published there.
- **The C# stable line is published in a NEW repository** (`zapretkvn/zapret-kvn-next`, mirrored to GitHub the same way). Its manifests say `product = zapret-kvn`, `channel = stable`, version `0.9.x` and higher, so they are newer than any Python version and the C# app's own updater accepts them. A Python app never reads that repository.
- A C# app that looked at the old repository would see the bridge (0.8.141), which is older than it, and ignore it.

## The new app: stable and dev

- `UpdateSettings` takes product, channel, feed and trusted keys from one record chosen by the build flavour: `Dev` (`zapret-kvn-next`/`dev`, GitHub) and `Stable` (`zapret-kvn`/`stable`, Forgejo with the GitHub mirror for downloads, like the Python app). A setting «Канал обновлений» (stable/dev) switches a copy between them; a dev build moved to stable is offered the stable list only when its version is lower.
- The release tools gain a `stable` mode: `tools/publish_stable_release.py` (CT 201) signs with the owner-held key, publishes to the new repository as a normal (not pre-)release, mirrors to GitHub, and refuses a `-dev` tag. It is never run for a dev build; the gates of the release flow (clean main, hashed pack, signed list verified from the real feed) stay.
- The launcher, the pack and the file-level update are the same for both channels.

## The bridge release (the last Python release)

New code in the Python repository (`windows/`, released by the normal Windows release flow; **this is the one place where the new work touches `windows/`, and it needs its own task and the usual gates**):

1. The bridge archive carries, besides the Python build, the signed C# setup (`ZapretKVN-Setup-<version>.exe`) and its hash. The signed list names both.
2. In `--apply-update` mode, after the Python files are swapped as usual, a new step `migrate_to_next` runs:
   - checks the machine (Windows 10 1809+, x64, disk space, the C# setup hash);
   - installs the C# app silently beside the Python one (`/S`, its own folder under `%LOCALAPPDATA%\Programs\Zapret KVN`);
   - writes `import-from-python.json` (where the Python data lives) for the new app;
   - turns the Python autostart task off and lets the new app register its own;
   - starts the new app instead of the Python one.
3. **Safety, because the replacement is automatic and has no confirmation:**
   - the Python app is never deleted by the bridge: its folder stays as the way back (the user can remove it later from the new app);
   - a failure at any step (setup exit code, no confirmation within 3 minutes) rolls back: the Python autostart is restored, the Python app starts as before and the bridge does not try again until the next version;
   - the new app confirms itself with the same `ok` marker the file-level updater uses; the bridge waits for it;
   - a fresh Python start after the migration shows one screen «Zapret KVN переехал в новое приложение» with two buttons: open the new app, or return to this one (which re-enables the Python autostart);
   - a TUN or Zapret session that is running at the moment of the update is stopped cleanly first (the Python updater already does that).
4. The client reports of both apps carry the bridge outcome (migrated, rolled back and why), so a problem is seen within hours, not from complaints.

## Import on the first start of the new app

**Corrected 2026-12-01 against the real loader (`profiles/storage.py`, `platform/windows/security.py`) and a real state file:** the Python state file (`data/state.enc`, next to the exe: the app is portable) is **plain JSON** by default. With a data password the file is `XFENC1:<salt b64>:<Fernet token>` (PBKDF2-SHA256, 480 000 iterations, 16-byte salt, key = urlsafe base64 of the 32 derived bytes; Fernet = AES-128-CBC + HMAC-SHA256). Only a legacy file is a base64 DPAPI blob with the entropy `xray-fluent`. The importer therefore reads the three forms in this order: starts with `{` (plain), starts with `XFENC1:` (ask for the password, decrypt Fernet by hand in C#), anything else (try `ProtectedData.Unprotect` with the entropy). The earlier text of this paragraph (everything is DPAPI) was wrong. The first-start page «Перенос из прежнего приложения» (shown only when `import-from-python.json` or a Python data folder is found) lists what it found and imports on «Перенести»:

- subscriptions (addresses, names, intervals, profiles), manually added servers, favourites, the selected server;
- the main settings that exist in both apps (TUN/proxy, autostart, tray, notifications, auto-switch, subscription schedule, masking choices, Zapret preset and strategies, service slots);
- nothing is deleted from the Python data, and the import can be repeated.

What the new app cannot carry over is shown, not hidden: a list of settings that were skipped and why.

## Order of work

1. Stable flavour of the updater (channel setting, feed, tools) and the new repository. Dev 3 is the first build with it, shipped to the dev channel only.
2. The importer in the new app with real data: a real Python state file produced by the real Python app on win10 (`tools/golden_state.py` style recorder), imported by C#, compared field by field.
3. The bridge step in the Python repository, tested on win10: Python 0.8.140 → bridge → new app, with a deliberately failing setup to prove the rollback.
4. A staged check on real machines (the owner's, then a few volunteers) before the bridge is published to everyone: publishing the bridge is the moment of no return for the old feed, so it is the one step that waits for an explicit go from the owner.

## Not decided / unproven

- Whether the bridge may skip machines where Zapret or TUN is running (the Python updater stops them; to be proven).
- A fallback for users on machines where the C# setup cannot run (SmartScreen policy, no WinUI runtime prerequisites): the bridge then leaves Python as it is and says so.
- The exe files are not Authenticode-signed (no certificate in the pipeline); SmartScreen may warn on the setup. Needs the owner's decision on a code-signing certificate before the stable release.
