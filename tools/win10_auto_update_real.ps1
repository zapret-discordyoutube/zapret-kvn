# The background update, for real (elevated: tools/win10_admin_ps1.sh): a portable Dev N is started from a clean root with a normal window and left alone; the app has to find the newer release on the REAL public feed
# by itself (its timer fires a minute after the start), download the changed files and stage them. Nothing is clicked. Afterwards the launcher is started the way a user's next start would, and the new version has to come up.
param([string]$Old = '0.9.0-dev42', [string]$ExpectVersion = '0.9.0.43', [int]$WaitSeconds = 180)
$out = "C:\Users\privacy\kvn-auto-update-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$rel = "C:\Users\privacy\kvn-releases"; $base = "C:\Users\privacy\kvn-auto-e2e"; $root = "$base\root"
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
try {
  Expand-Archive "$rel\$Old\ZapretKVN-$Old-portable-win-x64.zip" $root -Force
  Remove-Item -Recurse -Force "$root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$root\data" | Out-Null; $env:KVN_DATA = "$root\data"
  L "installed: $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion)"
  Start-Process "$root\ZapretKVN.exe"; $t0 = Get-Date
  $staged = $false
  for ($i = 0; $i -lt $WaitSeconds; $i += 5) {
    Start-Sleep 5; $j = if (Test-Path "$root\update\journal.json") { (Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ' } else { '' }
    if ($j -match '"phase": "staged"' -and $j -match [regex]::Escape($ExpectVersion)) { $staged = $true; L ("staged by the app itself after $([int]((Get-Date) - $t0).TotalSeconds) s: $j"); break }
  }
  if (-not $staged) { L "NOT staged within $WaitSeconds s; journal: $(if (Test-Path "$root\update\journal.json") { (Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ' } else { 'none' })" }
  $log = Get-ChildItem "$root\data\logs" -Recurse -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if ($log) { L "app log lines about the update:"; Get-Content $log.FullName | Where-Object { $_ -match 'update' } | Select-Object -First 8 | ForEach-Object { L "  $_" } }
  foreach ($w in 0, 15) { if ($w) { Start-Sleep $w }; $ps = @(Get-Process ZapretKVN -ErrorAction SilentlyContinue); L "processes named ZapretKVN after +$w s: $($ps.Count); " + (($ps | ForEach-Object { "$($_.Id) $($_.Path) responding=$($_.Responding)" }) -join ' | ') }
  L "app still running from the package root: $([bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }))"
  Get-ChildItem "$root\data\logs" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { L "log file: $($_.FullName) $($_.Length) bytes" }
  $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $t0 } -ErrorAction SilentlyContinue | Where-Object { $_.Message -match 'ZapretKVN' } | Select-Object -First 3
  foreach ($e in $ev) { L "event: $($e.TimeCreated.ToString('T')) $($e.ProviderName) $(($e.Message -split "`n")[0])" }
  # the next start of the user: close the app, start the launcher, it swaps and starts the new version
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 3
  Start-Process "$root\ZapretKVN.exe"; Start-Sleep 20
  L "after the next start: on disk $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion); running: $([bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }))"
} catch { L ("FAILED: " + $_.Exception.Message) }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
L "AUTOUPDATEDONE"
