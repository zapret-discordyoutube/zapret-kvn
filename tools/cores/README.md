# Native cores: lock, patches, build scripts

Moved here on 2026-12-02 from the old Python tree (`windows/`, which is being deleted) so the cores of the Windows app stay buildable and pinned. Layout is the old one on purpose (the scripts find the lock and the patches relative to their own folder):

- `scripts/core-lock.windows-x64.json` is the pin of every core (sing-box-extended, Xray, Hysteria, Amnezia, Naive, geo data).
- `core-patches/` is the sing-box patch series applied on top of the pinned sing-box-extended.
- `scripts/` is the resolve / build / verify / freeze tooling (`resolve_core_versions.py`, `build_singbox_front.py`, `prepare_core_release.py`, `check_core_release_freeze.py`, `sync_update_core.py`, …).

Not moved: `verify_hysteria_windows_runtime.py`, which imports the Python app's own modules.

The pack of the app (`tools/win10_pack.ps1`) still copies a ready-made bundle from `kvn-next-core-min` on the build VM; this folder is where that bundle is pinned and rebuilt. A core freeze is paired with the Android app (owner rule 2026-12-02): both platforms freeze the same sing-box-extended tag.
