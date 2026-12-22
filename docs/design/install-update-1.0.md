# Install, update and uninstall of Windows 1.0.0 (owner 2026-12-21)

Owner, 15:00-15:08 MSK, before releasing 1.0.0: «нормальный установщик», «нормальное обновление», «как полноценная программа», «без удаления всей папки загрузки, а то там баги были», answers to the questions: install over an existing copy without deleting it, a wizard with a folder choice, install for all users; neither the update folder nor the program folder is ever deleted whole.

## What was wrong (0.9.x)

- **Uninstall deleted the install folder recursively** (`launcher/Program.cs`: `Directory.Delete(dir, true)`). The folder is whatever the person chose or where they unpacked the portable zip. The owner's own copy lived in `Downloads\Zapret KVN`; a copy unpacked straight into `Downloads` would have taken the whole Downloads folder with it.
- **The installer deleted `app\` whole** before copying, so an install over a running or half-updated copy could leave nothing.
- **The update rebuilt a full copy of the program in `update\stage`** (hard links to the running app's files) and swapped folders by renames. The hard links to loaded DLLs made the stage undeletable while the app ran (owner's PC 2026-11-29 and 2026-12-02: «Access to the path ...\update\stage is denied», «файл не сошёлся со списком выпуска»), and three code paths deleted it recursively.
- Per-user only (`%LocalAppData%\Programs`), HKCU registration.

## The rule

**The program deletes only files it can name.** No `Directory.Delete(path, recursive: true)` anywhere in the launcher, the installer or the updater. A directory is removed only when it is empty after its own files went. The list of what the program owns is the **ledger** `<root>\install-files.txt` (one relative path per line, `\` separators): the launcher, every file of `app\` from the signed list of the installed version, the ledger itself. It is written by the installer and rewritten by every applied update, before the files change (a crash between leaves a ledger that names a superset, never less).

Folders that only the program creates (`app\` itself at uninstall, `update\files`, `update\backup`, the leftovers `app.prev`, `app.bad`, `update\stage*` of 0.9.x, and the user's data folder when they ask to remove settings) are emptied file by file through `OwnFiles.DeleteTree`, which also refuses any path that is not under the expected parent.

## Layout of a package root

`ZapretKVN.exe` (launcher, asks for administrator rights itself), `app\` (the program), `install-files.txt` (ledger), `update\` (`journal.json`, `plan.json`, `files\` new files waiting, `backup\` the replaced ones until the new version confirms itself). User data stays in `%APPDATA%\ZapretKVN-next` (portable: `data\` beside the launcher) and is never touched by install or update.

## Update: file by file

1. **Stage** (the app, elevated): the plan from the signed list against the installed files (`UpdatePlan`: keep, reuse, fetch). Only files that change are written, into `update\files\<path>` (fetched by ranges or from neighbours, or copied from another installed name), each checked against the signed size and SHA-256. A file already there with the right hash is kept (a retry resumes); a file there that the new plan does not want is deleted by name. `update\plan.json` lists the operations: `add` (new path), `replace` (changed content), `remove` (path the new version no longer has). No hard links, so nothing in `update\` is ever held by the running app.
2. **Apply** (the launcher, before it starts the app; the app is not running: `app\ZapretKVN.exe` opens exclusively): for each operation, the old file is moved to `update\backup\<path>`, the new one moved from `update\files\<path>` into `app\`. Moves on one volume are renames: fast and atomic per file. The journal says `swapped`; the ledger is rewritten first.
3. **Confirm**: the new app writes `update\ok` after it stayed up; the launcher's next start deletes the backup files by name.
4. **Roll back** (three starts without `ok`, or no program in `app\`): the operations are undone in reverse order from `update\backup`, the version is marked bad and never offered again.

A 0.9.x copy reaches 1.0.0 the old way (its own launcher swaps a full stage). The 1.0.0 launcher then finds `app.prev` (and maybe `update\stage`) of the old scheme: it confirms or rolls back that swap the old way (renames) and removes the leftovers file by file.

## Installer (ZapretKVN-Setup.exe)

- Asks for administrator rights; installs **for all users**: default `%ProgramFiles%\Zapret KVN`, registration in HKLM (64-bit view), shortcuts in the common Start menu and, if chosen, on the public desktop.
- **Wizard**: welcome (version, install or update), folder (default, or the folder of the copy already installed; a chosen folder that is not empty and not a Zapret KVN copy gets `\Zapret KVN` appended, so the program never shares a folder with other files), options (desktop shortcut, start with Windows), progress, done (start the program).
- **Over an existing copy**: the running program is closed, then files are compared with the payload by size and SHA-256; only different files are written (to `name.new`, then moved over), files the old ledger names and the new one does not are deleted by name. User data and settings stay.
- **A per-user copy of 0.9.x** (HKCU registration) is moved: the new copy goes to Program Files, then the old one is removed by its own ledger or, without one, by the files its signed list names, plus its launcher, its shortcuts and its HKCU entry. Autostart is the app's own scheduled task, which the app re-points at its new launcher on the next start.
- Silent mode unchanged: `/S [/DIR=...] [/NODESKTOP] [/AUTOSTART] [/RUN]`.

### Portable copy (owner 2026-12-22, instead of the separate zip)

- Chosen on the first page (or `/S /PORTABLE [/DIR=...] [/RUN]`). It is the same set of files plus a `data\` folder beside the launcher; the app keeps its settings there as soon as that folder exists. No registry, no shortcuts, no sign-in task; an installed copy, running or not, is not touched. A portable copy made from the old zip is the same thing: the installer updates it in place, and it goes on updating itself by files.
- The offered folder is beside the installer (`Zapret KVN` in its folder; never the root of a drive); an installer that lies inside a portable copy offers to update that copy.
- **Refused** in the folder of an ordinary copy (registered in Windows, or a program without `data\`): a `data\` folder there would switch the installed program to empty settings. `data\` is made before the files, so an interrupted copying never looks like an ordinary copy. The rules are `Kvn.Swap.SetupFolder`.
- Two copies on one computer: the sign-in task belongs to one of them. A copy leaves the task of another living copy alone at its start (`Autostart.IsAnotherCopy`); only the switch in its settings takes the task over. `--uninstall` of a portable copy keeps the installed one's shortcuts, registration, task and `%APPDATA%` settings.
- The settings are encrypted for the Windows account, so subscriptions and servers do not travel to another computer; the folder page says so.

## Uninstall (`ZapretKVN.exe --uninstall`)

Runs from a temporary copy. Closes the program, removes shortcuts (common and per-user), registration (HKLM and HKCU), the app's scheduled task, then the files of the ledger, the files of `update\`, and the directories that became empty. Anything else in the folder stays, and the closing message names the folder when something is left. «Delete settings too» empties `%APPDATA%\ZapretKVN-next` file by file.
