# Request to the bot's session: announce releases of the C# app (2026-11-29)

Context: owner decision 2026-11-29 (see `update-system-v2.md`): Dev and stable releases of the new C# app are announced **in the same Telegram channel** (@vpndpi), automatically, with the Russian release notes; the post says which update channel it is («Dev» or «Стабильный»).

What exists (read-only look, CT 202 `/root/bin/bots-bridge`): the `kvn` bridge allows `kvn-check`, `kvn-state`, `kvn-publish PLATFORM VERSION --change …` and rsync of exact file names into `windows/vX.Y.Z/` and `android/vX.Y.Z/`. `VERSION` must match `^\d+\.\d+\.\d+$` and `PLATFORM` is `android|windows`.

What the new app needs (the bot's session decides how, the shape is only a proposal):

1. A third platform name `windows-next` (the C# app), with its own publisher state file, so it never touches the numbering of the Python Windows releases.
2. A version form for the two channels: stable `X.Y.Z` as now, Dev `X.Y.Z-devN` (for example `0.9.0-dev13`), and a channel flag or two platform names (`windows-next`, `windows-next-dev`).
3. The post text is the release notes file as it is on the release page (`release-notes.md`, Russian, flat bullets); the first line names the channel.
4. The post links the installer and the portable zip on the release page (GitHub and Forgejo addresses) instead of rsyncing 260 MB files to CT 202: the files are public and already hashed in the signed list. If the bot must serve files itself, the rsync names and the size limit need a decision.
5. The publisher (`tools/publish_release.py`, CT 201) calls the bridge **last**, after the signed channel pointer is public and checked, and a failed announcement never undoes a release.

Tests expected on the bot's side: a Dev version is accepted and a plain stable `X.Y.Z` of the Python app keeps working unchanged; a Dev post never goes out for a stable tag and the other way round.
