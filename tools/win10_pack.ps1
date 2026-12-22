# Builds the Dev package on win10: portable zip, installer, launcher. Usage: win10_pack.ps1 -Version 0.9.0-dev1
param([string]$Version = '0.9.0-dev1', [string]$Core = 'C:\Users\privacy\kvn-next-core-min', [string]$Zapret = 'C:\Users\privacy\kvn-zapret-src\zapret', [string]$Next = 'C:\Users\privacy\kvn-next', [switch]$Light)   # -Light: only the file pack and the signed list (no installer, no portable zip): for a Dev build that clients update by files (clients from Dev 23 on)
$ErrorActionPreference = 'Stop'
$Root = "$Next\app"; $out = "$Next\dist"; $log = "$out\pack.log"; $ver = $Version
# the channel of this package: a version with -devN is Dev, any other is stable (it is written into app\channel.txt and names the product of the signed list)
$channel = if ($ver -match '-dev\d+$') { 'dev' } else { 'stable' }; $product = if ($channel -eq 'stable') { 'zapret-kvn' } else { 'zapret-kvn-next' }
# 0.9.0-dev2 -> assembly/file version 0.9.0.2: the Dev line numbers its builds in the fourth part, so the updater sees dev2 as newer than dev1 (0.9.0.0)
$asmVer = if ($ver -match '^(\d+\.\d+\.\d+)-dev(\d+)$') { "$($Matches[1]).$($Matches[2])" } else { $plain = $ver -replace '-.*$',''; if ($plain -match '^\d+\.\d+\.\d+$') { "$plain.0" } else { $plain } }   # a stable version is FOUR numbers in the signed list, the pointer and the pack name, as the running app spells it (0.9.2.0): no string comparison can mismatch (owner 2026-12-02, after the 0.9.1 / 0.9.1.0 confirmation bug)
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $log }
New-Item -ItemType Directory $out -Force | Out-Null; "" | Set-Content $log
try {
  # a run of the app from the stage (pictures of the Zapret page) leaves its packet driver loaded from there, and Windows keeps the .sys file: the stage could not be removed (2026-12-22). Only a driver of THIS folder is stopped
  Get-CimInstance Win32_SystemDriver | Where-Object { $_.State -eq 'Running' -and "$($_.PathName)".IndexOf("$out\", [StringComparison]::OrdinalIgnoreCase) -ge 0 } | ForEach-Object { L "driver $($_.Name) is loaded from the old stage: stopping it"; sc.exe stop $_.Name | Out-Null; Start-Sleep -Seconds 2 }
  foreach ($d in "$out\stage", "$out\launcher", "$out\setup", "$out\release") { Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue }
  Remove-Item "$out\*.zip", "$out\*.exe", "$out\SHA256SUMS.txt" -ErrorAction SilentlyContinue
  New-Item -ItemType Directory "$out\stage" | Out-Null
  Set-Location "$Root\winui"
  L 'publish app'; & dotnet publish Spike.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:PublishReadyToRun=true "-p:Version=$asmVer" -nologo -v:m -o "$out\stage\app" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  if (-not (Test-Path "$out\stage\app\ZapretKVN.exe")) { throw 'app publish failed' }
  # the app is trimmed: the projections that are found by name at run time must be whole, or lists come up empty with no error (2026-12-22, docs/design/package-size.md)
  foreach ($whole in @{ 'Microsoft.WinUI.dll' = 10; 'WinRT.Runtime.dll' = 1.2 }.GetEnumerator()) { if ((Get-Item "$out\stage\app\$($whole.Key)").Length -lt $whole.Value * 1MB) { throw "$($whole.Key) was trimmed: TrimmerRootAssembly in Spike.csproj is not in effect" } }
  [System.IO.File]::WriteAllText("$out\stage\app\channel.txt", $channel)   # no newline, no BOM: the app reads the word
  $before = (Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  Get-ChildItem "$out\stage\app" -Directory | Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)*$' -and $_.Name -notmatch '^(en|en-US|ru|ru-RU)$' } | Remove-Item -Recurse -Force
  Get-ChildItem "$out\stage\app" -Recurse -Include *.pdb | Remove-Item -Force
  # the native cores (the pinned bundle) go to app\core, with their licenses
  New-Item -ItemType Directory "$out\stage\app\core" | Out-Null
  # without Xray's geodata (111 MB) and tun2socks (owner 2026-12-21 «размер пакета жирный»): the app builds every Xray config itself and routes only by inbound tag (XrayGeodataTests), the rule sets of sing-box are the small .srs files; tun2socks was the Python app's; libcronet.dll served sing-box's own naive outbound, which is not built any more (Naive is naive.exe)
  Copy-Item "$Core\*" "$out\stage\app\core" -Recurse -Exclude cache.db, geosite.dat, geoip.dat, tun2socks.exe, libcronet.dll
  Copy-Item "$Next\core-licenses\*" "$out\stage\app\core"
  # every core the app can ask for must be in the package: a package without naive.exe could never connect to a Naive server (Dev 1-5 shipped without it)
  foreach ($need in 'sing-box.exe', 'xray.exe', 'hysteria.exe', 'zapret-amnezia.exe', 'naive.exe', 'wintun.dll') { if (-not (Test-Path "$out\stage\app\core\$need")) { throw "the core bundle $Core lacks $need" } }
  # a core folder left from before 1.0.5 has the 99 MB sing-box with modules nothing uses: rebuild it with tools/win10_core_bundle.sh (docs/design/package-size.md)
  if ((Get-Content "$out\stage\app\core\sing-box.build.json" -Raw) -match 'with_tailscale') { throw "the core bundle $Core is the old large one: run tools/win10_core_bundle.sh" }
  # the Zapret bundle (winws2, WinDivert, strategies, presets, lists): without it the Zapret page says "not installed" and the strategy dialogs list nothing (Dev 1 and Dev 2 shipped without it)
  if (-not (Test-Path "$Zapret\exe\winws2.exe")) { throw "the Zapret bundle is missing: $Zapret" }
  Copy-Item $Zapret "$out\stage\app\zapret" -Recurse
  Copy-Item "$Next\docs\guides\first-steps.md" "$out\stage\GUIDE-ru.md"
  $after = (Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  L ("app files: {0} MB -> {1} MB after pruning locales and adding cores" -f [int]($before/1MB), [int]($after/1MB))
  Set-Location "$Root\launcher"
  L 'publish launcher'; & dotnet publish -c Release -r win-x64 "-p:Version=$asmVer" -nologo -v:m -o "$out\launcher" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  if (-not (Test-Path "$out\launcher\ZapretKVN.exe")) { throw 'launcher publish failed (native code needs the C++ tools of Visual Studio)' }
  Copy-Item "$out\launcher\ZapretKVN.exe" "$out\stage\ZapretKVN.exe"
  # the launcher also rides inside the signed pack: the app refreshes the launcher at the package root from this copy (AppSwap.RefreshLauncher), so an update brings a new icon and launcher fixes
  New-Item -ItemType Directory "$out\stage\app\launcher" -Force | Out-Null; Copy-Item "$out\launcher\ZapretKVN.exe" "$out\stage\app\launcher\ZapretKVN.exe"
  L ("launcher: {0:N1} MB" -f ((Get-Item "$out\stage\ZapretKVN.exe").Length / 1MB))
  # the installer's payload (Kvn.Swap.PayloadPack; owner 2026-12-21 «размер пакета жирный»): all the files as one stream, made by 7-Zip (2-3 minutes)
  if (-not $Light) { L 'pack the installer payload'; & dotnet run --project "$Root\zipdir" -c Release -- --pack "$out\stage" "$out\payload.kvnp" 2>&1 | ForEach-Object { L ([string]$_) }; if (-not (Test-Path "$out\payload.kvnp")) { throw 'the installer payload was not made' } }
  if (-not $Light) {
  New-Item -ItemType Directory "$out\stage\data" | Out-Null; "Здесь хранятся настройки, подписки и журнал портативной версии Zapret KVN." | Set-Content "$out\stage\data\README.txt" -Encoding UTF8
  $portable = "$out\ZapretKVN-$ver-portable-win-x64.zip"
  & dotnet run --project "$Root\zipdir" -c Release -- "$out\stage" $portable
  L ("portable zip: {0:N1} MB" -f ((Get-Item $portable).Length / 1MB))
  Set-Location "$Root\setup"
  L 'publish setup'; & dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true "-p:PayloadPack=$out\payload.kvnp" "-p:Version=$asmVer" -nologo -v:m -o "$out\setup" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  Copy-Item "$out\setup\ZapretKVN-Setup.exe" "$out\ZapretKVN-Setup-$ver.exe"
  L ("setup exe: {0:N1} MB" -f ((Get-Item "$out\ZapretKVN-Setup-$ver.exe").Length / 1MB))
  }
  # the file-level update: the pack of every file of app\ and the list to be signed (the signature is made on CT 201 with the owner's key, tools/publish_dev_release.py)
  $env:KVN_PACK_CACHE = 'C:\Users\privacy\kvn-pack-cache'   # compressed files are kept by content hash: only what changed is compressed again
  L 'pack files (the list to sign)'; $ptArgs = @("$out\stage\app", "$out\release", $asmVer, $product, $channel, "kvn-2026a"); if (-not $Light) { $ptArgs += "$out\ZapretKVN-Setup-$ver.exe" }; & dotnet run --project "$Root\packtool" -c Release -- @ptArgs 2>&1 | ForEach-Object { L ([string]$_) }
  if (-not (Test-Path "$out\release\update-manifest.json")) { throw 'the file list was not made' }
  Get-ChildItem $out -File | Where-Object { $_.Name -match 'Setup|portable' } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content "$out\SHA256SUMS.txt"
  # keep this build's release files in one folder (the next pack wipes dist\): the publish tool and the update check read them from here
  $keep = "C:\Users\privacy\kvn-releases\$ver"; Remove-Item -Recurse -Force $keep -ErrorAction SilentlyContinue; New-Item -ItemType Directory $keep -Force | Out-Null
  Copy-Item "$out\*.zip", "$out\*.exe", "$out\SHA256SUMS.txt" $keep -ErrorAction SilentlyContinue; Copy-Item "$out\release\*" $keep
  L "release files kept in $keep"
  L 'OK'
} catch { L ("FAILED: " + $_.Exception.Message) }
"PACKDONE" | Add-Content $log
