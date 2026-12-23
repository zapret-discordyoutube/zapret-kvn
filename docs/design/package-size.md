# Package size of the Windows app (owner 2026-12-22)

1.0.2: installer 172.5 MB, portable zip 169 MB, 432 MB on disk. **1.0.5: 79.7, 102.4 and 273 MB** (measured on 1.0.5-dev1; the update from 1.0.4 fetches 34 MB). The owner chose the first three measures of the proposal (trim the installer's shell, trim the app, drop the debugger files), and the same day the other two: one compressed stream for the installer and a sing-box without the modules nothing uses.

## What is done

- **The app is trimmed** (`Spike.csproj`: `PublishTrimmed`, `TrimMode=partial`). Only assemblies that declare themselves trimmable are cut: the .NET libraries and the Windows SDK projection (55 MB down to 1.4). The app's own assemblies stay whole, because `{Binding}` reads the view models by reflection.
- **The launcher is native code** (`PublishAot`): 2.9 MB instead of 12, and it is in the package twice (the root and `app\launcher`).
- **The installer's shell is trimmed**: 15 MB instead of 50. The list of the payload is read by generated JSON code (`PayloadJson`) and shortcuts are written through `IShellLinkW` directly (`ShellLink.cs`): `dynamic` over WScript.Shell needs reflection the trimmer cuts.
- **Debugger parts of the runtime** (mscordaccore, mscordbi, DiaSymReader, createdump) and the two spare garbage collectors (clrgc, clrgcexp: loaded only when a GCName setting asks) are not shipped.
- **The installer's payload is one .xz stream** (`PayloadPack`, `XzReader`): x86 filter + LZMA2 with a 128 MB dictionary, files ordered by kind. Measured on the package with the small sing-box: 95 MB as a file-by-file Brotli pack before, 71.2 / 69.4 / 68.2 MB with a 64 / 128 / 256 MB dictionary. 7-Zip makes it on the build machine (`KVN_7Z` names another place); the installer unpacks it with its own small reader, because .NET has no LZMA and SharpCompress 1.0.0 gave wrong bytes behind the x86 filter without an error. Unpacking: about 5 s of processor time for 315 MB, and the memory of the dictionary. Every file is checked against its SHA-256 as before.
- **sing-box is built without modules the app can never ask for**: tailscale, cloudflared, ccm, ocm, acme, usbip and the naive outbound (`UNUSED_BUILD_TAGS` in `tools/cores/scripts/build_singbox_front.py`): the exe is 71 MB instead of 99. Naive servers run on `naive.exe`, the official build, so `libcronet.dll` (9 MB) went with it; `tools browser-fetch` was the old Python app's and its patch is dropped. The core version, the lock and the freeze do not change. The app itself never asks for these modules, but the config editor lets a person write any config: a hand-written tailscale endpoint or sing-box naive outbound stops working. The owner accepted that (2026-12-22, it was named in the proposal). The refusal is in words (`MissingCoreModule`, for the editor's check and for a failed start), and the editor's schema no longer offers these types. Weight in the installer: tailscale 3.3 MB, naive outbound with libcronet 3.7 MB, the other five together 2.2 MB. Modules that a server of a subscription can need stay (call, mtproxy, trusttunnel, sudoku, openvpn, openconnect, masque), and so does dhcp (DNS of the local network).

## What trimming breaks silently, and the guards

- With the WinRT projections trimmed too, the server list was empty and the structure page crashed (`WinRT.ComWrappersSupport.GetInterfaceTableEntries`): their helper types are found by name at run time. They are kept whole (`TrimmerRootAssembly`); `win10_pack.ps1` refuses a package where they are small.
- A trimmed app switches runtime features off by default. Kept on by name: built-in COM (`NetworkConnectivity` asks Windows' network list and answers null without it), JSON by reflection (settings and statistics are read inside `catch`, so a failure would look like a fresh profile), event tracing.
- **Trimming exists only in a published build.** `dotnet build`, the unit tests and the pictures of `bin\` do not see it. Before a release: `KVN_PS_ARGS="-App <package>\app\ZapretKVN.exe"` with `win10_app_shots.ps1` and `win10_app_tun.ps1`, then `win10_install_e2e.ps1` from the released version and `win10_startup_bench.ps1`.
- A new library that finds types by name needs either a `TrimmerRootAssembly` line or generated code.

The update pack stays per-file Brotli: clients fetch single changed files from it. The separate portable .zip (102 MB in 1.0.5) is gone after 1.0.5: the installer makes the portable copy (`install-update-1.0.md`), so a release has one download of about 80 MB.

Start and memory against 1.0.4 (win10, 20 alternating pairs, 1.0.5-dev1): first window 881 ms against 811 (mean difference 49 ± 33 ms, inside the noise), working set 250 MB against 260, private memory 162 against 168.

## What is left

By weight: sing-box, Xray, Hysteria, naive and Amnezia are half of the package (official builds, or built from the pinned source), WinUI with .NET is most of the rest.

The launcher must stay small: it is native code and lies in the package twice. 1.0.8 shipped it as 6.5 MB instead of 2.7 (setup 82.2 MB instead of 79.8), because the uninstall of a portable copy asked for the registered sign-in task and `XDocument.Parse` pulled the XML library in. Fixed after 1.0.8 (`Autostart.CommandOf`); `tools/win10_pack.ps1` refuses a launcher above 3.5 MB.
