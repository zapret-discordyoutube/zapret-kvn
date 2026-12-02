# Automatic import of the old Python app's data (2026-12-02)

Owner: "IT MUST FORCE-UPDATE WITHOUT A BRIDGE while preserving all subscriptions and keys". The new-app half: the first start of the new app brings the old data over by itself, with no dialog.

## Rule (`Kvn.Services.Migration.PythonAutoImport.Decide`, pure, tested on the real state files)
- The library of the new app must be EMPTY (no server, no subscription); otherwise nothing is read and the old opt-in banner stays.
- The copies of the old `state.enc` that `PythonDataFinder` finds (hint file of the bridge first, then the usual places) are looked at newest first. The first copy readable without a password that holds subscriptions or servers is imported; an older copy is never taken instead of a newer one.
- The newest copy protected by a data password (`XFENC1`) or not readable now (locked, damaged) is NOT imported and NOT passed over: the banner of the opt-in page is offered, where the password is asked for. Nothing is lost silently.
- A copy that holds only settings (a Python app never used) is passed over for an older one with data; if no copy holds any, its settings are imported.
- After an import: one log line (`перенос … автоматически при первом запуске`), one toast with the counts, `PythonImportDismissed` set, and, when subscriptions came, `UpdateAllSubs` runs at once (the servers of a subscription are made by the new parser from its address; nothing to press).
- The old files are only read: hashed before and after in the win10 run.

## Proof (win10, real exe, fresh data folder, real old state files lying on the machine; `tools/win10_python_import_first_run.ps1`)
- readable state with 2 subscriptions: imported by itself, the refresh started by itself (it then failed honestly: the names of that diagnostic copy's subscriptions do not resolve);
- readable state with 6 servers: 6 servers + 20 settings imported, no dialog;
- protected state: not imported, offer logged, nothing dismissed, no library written;
- library that already has servers: untouched, no line;
- every old file byte-identical afterwards.
- The first run of this proof found a wrong rule (an older copy with servers was taken instead of the newer protected one); fixed, and pinned by `The_newest_copy_decides...`.

## Not proven
- A real subscription refresh that SUCCEEDS right after the import (the only real old copy with subscriptions has unresolvable names; the refresh path itself is the ordinary one).
- Servers of a real Python app whose nodes carry links: the real state with 40 nodes was a sanitized diagnostic copy (empty links and outbounds), so the node re-parse is proven only on the real links of the test person placed in a state written like the Python app writes it.
- The updater side (what a 0.8.145 does on the new latest release) is a separate research item.
