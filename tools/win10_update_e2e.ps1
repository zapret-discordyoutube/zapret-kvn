# The file-level update through the REAL launcher and the REAL app, on a real package root (elevated: tools/win10_admin_ps1.sh).
# OLD = the portable zip of one real build, NEW = the release folder (pack + list) of the next real build, both kept by win10_pack.ps1 in C:\Users\privacy\kvn-releases\<version>.
param([string]$Old = '0.9.0-dev9', [string]$New = '0.9.0-dev10')
$out = "C:\Users\privacy\kvn-update-e2e-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$base = "C:\Users\privacy\kvn-upd-e2e"; Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
$rel = "C:\Users\privacy\kvn-releases"; $root = "$base\root"
try {
  Expand-Archive "$rel\$Old\ZapretKVN-$Old-portable-win-x64.zip" $root -Force
  $verOf = { param($r) (Get-Item "$r\app\ZapretKVN.exe").VersionInfo.FileVersion }
  L "old build: $(& $verOf $root)"
  # data of the portable copy: a clean one, so the app starts idle (nothing to connect to)
  Remove-Item -Recurse -Force "$root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$root\data" | Out-Null
  $env:KVN_DATA = "$root\data"
  # 1. the old app runs from its package root through the launcher
  Start-Process "$root\ZapretKVN.exe"; Start-Sleep 12
  $p = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }
  L "old app running: $([bool]$p)"
  # 2. stage the new version with the real fetch code (the pack file answers range requests from disk)
  & dotnet run --project C:\Users\privacy\kvn-next\app\packtool -c Release -- stage $root "$rel\$New" 2>&1 | ForEach-Object { L "stage: $_" }
  L ("journal after staging: " + ((Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' '))
  L ("stage folder files: " + (Get-ChildItem "$root\update\stage" -Recurse -File | Measure-Object).Count)
  $launcherBefore = (Get-FileHash "$root\ZapretKVN.exe" -Algorithm SHA256).Hash
  # 3. the app asks the launcher for the swap and exits (what FileUpdater.RequestRestart + the exit do)
  Start-Process "$root\ZapretKVN.exe" -ArgumentList '--apply-update'; Start-Sleep 2
  L "launcher waiting while the old app still runs: app folder untouched = $(Test-Path "$root\update\stage")"
  $p | Stop-Process -Force
  for ($i = 0; $i -lt 40 -and (Test-Path "$root\update\stage"); $i++) { Start-Sleep 1 }
  Start-Sleep 12
  $q = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }
  L "new build on disk: $(& $verOf $root); new app running: $([bool]$q); previous generation kept: $(Test-Path "$root\app.prev")"
  L ("journal after the swap: " + ((Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' '))
  # 4. the new app confirms itself after 20 s of life
  Start-Sleep 20
  L "ok marker: $(if (Test-Path "$root\update\ok") { (Get-Content "$root\update\ok" -Raw).Trim() } else { 'absent' })"
  # the launcher at the package root follows the launcher inside the new pack (a new icon after an update)
  $rootNow = (Get-FileHash "$root\ZapretKVN.exe" -Algorithm SHA256).Hash; $packCopy = if (Test-Path "$root\app\launcher\ZapretKVN.exe") { (Get-FileHash "$root\app\launcher\ZapretKVN.exe" -Algorithm SHA256).Hash } else { 'absent' }
  L "launcher: changed by the update=$($rootNow -ne $launcherBefore); equals the copy in the pack=$($rootNow -eq $packCopy); leftover .old/.new: $((Test-Path "$root\ZapretKVN.exe.old") -or (Test-Path "$root\ZapretKVN.exe.new"))"
  # 5. the next launcher start resolves it: confirmed, the previous generation is deleted
  $q | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 3
  Start-Process "$root\ZapretKVN.exe"; Start-Sleep 8
  L ("journal at the next start: " + ((Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ') + "; previous generation kept: $(Test-Path "$root\app.prev")")
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
} catch { L ("FAILED: " + $_.Exception.Message) }
L "UPDATEE2EDONE"
