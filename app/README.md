# Zapret KVN: Windows UI prototype (WPF vs WinUI 3)

A design and framework comparison for a possible rewrite of the Windows app UI.
Windows 11 style, light and dark themes, 13 pages, 5 dialogs, tray icon, toasts, live animations.

**This is a UI prototype on invented sample data.** It does not start Xray, sing-box, Hysteria or any
other core, does not touch the network and does not read the real subscription. Connecting only runs a
state machine with delays. Server names, addresses and keys are made up.

## Layout

- `core/` shared view-models, sample data, commands, settings (JSON in `%APPDATA%\KvnSpike`). No UI types.
- `ui-shared/` animation helper, converters, navigation, page code-behind. Compiled into both apps (`#if WPF` / `#if WINUI`).
- `pages/`, `dialogs/` one XAML template per page; `tools/gen.py` turns each into WPF and WinUI 3 XAML
  (`wpf/Gen`, `winui/Gen`, committed). Re-run `python3 tools/gen.py` after editing a template.
- `wpf/`, `winui/` the two shells (navigation, theme, toast, dialogs, tray wiring, `--shot` renderer), styles in `App.xaml`.
- `tray/` notification-area icon (WinForms `NotifyIcon`), used by both.

## Build (Windows, .NET 10 SDK)

    dotnet build wpf\Spike.csproj -c Release
    dotnet build winui\Spike.csproj -c Release -p:Platform=x64

Self-contained: `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true`
(WPF also `-p:PublishSingleFile=true`; WinUI 3 is an unpackaged app, `-p:Platform=x64`).

## Switches

`--shot <dir> --theme light|dark` renders every page and two dialogs to PNG, then exits
(screen capture shows blank windows on the test VM, so the app renders its own visual tree).

## Known limits

- Mica backdrop: WinUI 3 enables it on Windows 11 only; not verified on a real Windows 11 machine. WPF uses the solid Mica-like colour (no supported backdrop property found in this .NET build).
- WPF has no ToggleSwitch, placeholder text or NavigationView: the switch and the navigation item style are hand-made.
- Language is Russian only; no localisation layer yet.
- WinUI 3 `Environment.Exit` right after rendering ended with a fail-fast exit code; a normal window close was not stress-tested.
