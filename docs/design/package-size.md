# Package size of the Windows app (owner 2026-12-22)

1.0.2: installer 172.5 MB, portable zip 169 MB, 432 MB on disk. The owner chose the first three measures of the proposal: trim the installer's shell, trim the app, drop the debugger files. Taking unused modules out of sing-box and one LZMA stream for the installer are separate later steps.

## What is done

- **The app is trimmed** (`Spike.csproj`: `PublishTrimmed`, `TrimMode=partial`). Only assemblies that declare themselves trimmable are cut: the .NET libraries and the Windows SDK projection (55 MB down to 1.4). The app's own assemblies stay whole, because `{Binding}` reads the view models by reflection.
- **The launcher is native code** (`PublishAot`): 2.9 MB instead of 12, and it is in the package twice (the root and `app\launcher`).
- **The installer's shell is trimmed**: 15 MB instead of 50. The list of the payload is read by generated JSON code (`PayloadJson`) and shortcuts are written through `IShellLinkW` directly (`ShellLink.cs`): `dynamic` over WScript.Shell needs reflection the trimmer cuts.
- **Debugger parts of the runtime** (mscordaccore, mscordbi, DiaSymReader, createdump) are not shipped.

## What trimming breaks silently, and the guards

- With the WinRT projections trimmed too, the server list was empty and the structure page crashed (`WinRT.ComWrappersSupport.GetInterfaceTableEntries`): their helper types are found by name at run time. They are kept whole (`TrimmerRootAssembly`); `win10_pack.ps1` refuses a package where they are small.
- A trimmed app switches runtime features off by default. Kept on by name: built-in COM (`NetworkConnectivity` asks Windows' network list and answers null without it), JSON by reflection (settings and statistics are read inside `catch`, so a failure would look like a fresh profile), event tracing.
- **Trimming exists only in a published build.** `dotnet build`, the unit tests and the pictures of `bin\` do not see it. Before a release: `KVN_PS_ARGS="-App <package>\app\ZapretKVN.exe"` with `win10_app_shots.ps1` and `win10_app_tun.ps1`, then `win10_install_e2e.ps1` from the released version and `win10_startup_bench.ps1`.
- A new library that finds types by name needs either a `TrimmerRootAssembly` line or generated code.

The update pack stays per-file Brotli: clients fetch single changed files from it.
