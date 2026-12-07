# The silent update, for real (elevated: tools/win10_admin_ps1.sh tools/win10_silent_update.ps1 'C:\Users\privacy\kvn-silent-update-log.txt' SILENTDONE 600): a portable Dev build is started
# hidden in the tray (as a login start) and left alone, with the waits of the silent update shortened (KVN_SILENT_UPDATE_SECONDS); it has to find the newer Dev on the REAL public feed, stage it and,
# with its window hidden, restart into it by itself, still in the tray. Nothing is clicked and nothing is restarted by this script.
param([string]$Old = '0.9.31-dev1', [string]$ExpectVersion = '0.9.31.2', [int]$WaitSeconds = 480)
$out = "C:\Users\privacy\kvn-silent-update-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$rel = "C:\Users\privacy\kvn-releases"; $base = "C:\Users\privacy\kvn-silent-e2e"; $root = "$base\root"
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
try {
  Expand-Archive "$rel\$Old\ZapretKVN-$Old-portable-win-x64.zip" $root -Force
  Remove-Item -Recurse -Force "$root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$root\data" | Out-Null
  $env:KVN_DATA = "$root\data"; $env:KVN_SILENT_UPDATE_SECONDS = "60"
  L "installed: $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion)"
  Start-Process "$root\ZapretKVN.exe" -ArgumentList '--tray'; $t0 = Get-Date; $first = $null
  for ($i = 0; $i -lt 30 -and -not $first; $i++) { Start-Sleep 2; $first = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" } | Select-Object -First 1 }
  L "first process: $($first.Id) $($first.MainModule.FileVersionInfo.FileVersion)"
  $done = $false
  for ($i = 0; $i -lt $WaitSeconds; $i += 5) {
    Start-Sleep 5
    $now = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" } | Select-Object -First 1
    if ($now -and $now.Id -ne $first.Id) { $v = (Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion; L "restarted by itself after $([int]((Get-Date) - $t0).TotalSeconds) s: process $($now.Id), on disk $v, window handle $($now.MainWindowHandle) (0 = hidden in the tray)"; $done = ($v -eq $ExpectVersion); break }
  }
  if (-not $done) { L "NO silent restart into $ExpectVersion within $WaitSeconds s; journal: $(if (Test-Path "$root\update\journal.json") { (Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ' } else { 'none' })" }
  Start-Sleep 10
  $log = Get-ChildItem "$root\data\logs" -Recurse -File -Filter app*.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 2
  foreach ($f in $log) { Get-Content $f.FullName | Where-Object { $_ -match 'update|тихое|запущен' } | Select-Object -Last 10 | ForEach-Object { L "  $_" } }
  L ($(if ($done) { "SILENT UPDATE OK" } else { "SILENT UPDATE FAILED" }))
} finally { Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; "SILENTDONE" | Add-Content $out }
