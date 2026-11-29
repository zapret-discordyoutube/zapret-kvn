# «При входе в Windows» (Settings.UpdateMode = login), for real (elevated: tools/win10_admin_ps1.sh): a portable Dev N finds Dev N+1 by itself (real pointer on the real hosts), stages it marked for the sign-in, and the REAL launcher then
# (1) started by hand leaves it staged and starts the old build, (2) started the way the autostart starts it (--tray) swaps it in and starts the new build.
param([string]$Old = '0.9.0-dev13', [string]$ExpectVersion = '0.9.0.14', [int]$WaitSeconds = 180)
$out = "C:\Users\privacy\kvn-login-mode-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$rel = "C:\Users\privacy\kvn-releases"; $base = "C:\Users\privacy\kvn-login-e2e"; $root = "$base\root"
function Journal { if (Test-Path "$root\update\journal.json") { (Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ' } else { 'none' } }
function OnDisk { (Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion }
function Running { [bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }) }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
try {
  Expand-Archive "$rel\$Old\ZapretKVN-$Old-portable-win-x64.zip" $root -Force
  Remove-Item -Recurse -Force "$root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$root\data" | Out-Null; $env:KVN_DATA = "$root\data"
  '{"UpdateMode":"login"}' | Set-Content "$root\data\settings.json" -Encoding UTF8
  L "installed: $(OnDisk)"
  Start-Process "$root\ZapretKVN.exe"; $t0 = Get-Date; $staged = $false
  for ($i = 0; $i -lt $WaitSeconds; $i += 5) { Start-Sleep 5; $j = Journal; if ($j -match '"phase": "staged"' -and $j -match [regex]::Escape($ExpectVersion)) { $staged = $true; L "staged by the app itself after $([int]((Get-Date) - $t0).TotalSeconds) s: $j"; break } }
  if (-not $staged) { L "NOT staged within $WaitSeconds s; journal: $(Journal)" }
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 3
  Start-Process "$root\ZapretKVN.exe"; Start-Sleep 20
  L "1. launcher started by hand: on disk $(OnDisk) (must still be the old one), running=$(Running), journal: $(Journal)"
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 3
  Start-Process "$root\ZapretKVN.exe" -ArgumentList '--tray'; Start-Sleep 25
  L "2. launcher started with --tray (the autostart start): on disk $(OnDisk), running=$(Running), journal: $(Journal)"
} catch { L ("FAILED: " + $_.Exception.Message) }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
L "LOGINDONE"
