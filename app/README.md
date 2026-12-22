# Zapret KVN for Windows (the new app, C#): the application

WinUI 3 (Windows App SDK 2.7, unpackaged, self-contained) front end over the services in `../src`. Everything on screen comes from real data: the
saved library of subscriptions and servers, the supervised native cores and the core's own traffic stream. Nothing here is sample data.

## Layout

- `core/` view-models and models (no UI types); `ServerMapper` turns stored servers into what the screens show, the native core of a server comes from
  `Kvn.Domain.ProtocolOwner`, never from its label.
- `ui-shared/` animation helper, converters, navigation (`Nav.cs`: only pages that act on real data), page code-behind, controls.
- `pages/`, `dialogs/` one XAML template per page; `tools/gen.py` turns each into `winui/Gen` (committed). Run `python3 tools/gen.py` after editing a template.
- `winui/` the shell (navigation, theme, toast, dialogs, tray wiring, `--shot` renderer), styles in `App.xaml`; the manifest asks for administrator rights.
- `tray/` notification-area icon. `launcher/` the one `ZapretKVN.exe` in the package root (starts `app\ZapretKVN.exe`, also the uninstaller). `setup/` the installer.
  `zipdir/` packs the installer's payload. `assets/` icon, flags, the shipped sing-box template.

## Build and check (Windows 10/11 VM `win10`, .NET 10 SDK)

The scripts in `../tools` are the harness: `sync_win10.sh` (copy, from the Linux side), `win10_build_app.ps1`, `win10_pack.ps1` (the installer, which also makes a portable copy, and the update pack),
`win10_install_e2e.ps1` (install for all users, install over, update by files, the 0.9.x path to 1.0, autostart, uninstall beside the person's files), `win10_setup_shots.ps1` (every page of the installer wizard), `win10_app_lifecycle.ps1` (launch with real data, connect, system proxy, close, crash recovery),
`win10_app_tun.ps1` (default TUN mode under a watchdog), `win10_app_shots.ps1` (real-data screenshots). Real data comes from `PrepareRealAppData`
(see `../docs/ARCHITECTURE.md`, "Dev 1 status").

## Switches

`--shot <dir> --theme light|dark` renders every page and the two dialogs to PNG, then ends (a screen capture shows blank windows on the VM, so the app
renders its own visual tree). `KVN_SHOT_DATA` names a prepared copy of real data to photograph (only read); a shot run never raises a TUN.
`KVN_DATA` and `KVN_CORE_DIR` point the data folder and the core bundle somewhere else.
