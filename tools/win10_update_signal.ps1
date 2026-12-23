# A program that runs while a release comes out: it starts with its network closed, so its own check after a minute fails (the owner's PC before the VPN was up, 2026-12-23), then the network opens and only the server's word can start the download.
param([string]$Old = '1.0.8', [string]$ExpectVersion = '1.0.9.0', [string]$Stage = '', [int]$ClosedSeconds = 80, [int]$WaitSeconds = 200)
$out = "C:\Users\privacy\kvn-signal-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$base = "C:\Users\privacy\kvn-signal-e2e"; $root = "$base\root"; $rule = 'kvn-signal-test'
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
try {
  & "$PSScriptRoot\tools\win10_portable_copy.ps1" $Old $root
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
  # a build of a branch in place of the released files: tools/win10_pack.ps1 -Light -Version 1.0.8-test -Next <the folder of the worktree>, then -Stage <that folder>\dist\stage
  if ($Stage) { Remove-Item -Recurse -Force "$root\app"; Copy-Item "$Stage\app" "$root\app" -Recurse; Copy-Item "$Stage\ZapretKVN.exe" "$root\ZapretKVN.exe" -Force; L "files of the branch from $Stage" }
  Remove-Item -Recurse -Force "$root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$root\data" | Out-Null; $env:KVN_DATA = "$root\data"
  L "installed: $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion)"
  New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program "$root\app\ZapretKVN.exe" -Action Block | Out-Null
  Start-Process "$root\ZapretKVN.exe"; $t0 = Get-Date; Start-Sleep $ClosedSeconds
  Remove-NetFirewallRule -DisplayName $rule; L "the network is open after $([int]((Get-Date) - $t0).TotalSeconds) s"
  $staged = $false
  for ($i = 0; $i -lt $WaitSeconds; $i += 3) {
    Start-Sleep 3; $j = if (Test-Path "$root\update\journal.json") { (Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ' } else { '' }
    if ($j -match '"phase": "staged"' -and $j -match [regex]::Escape($ExpectVersion)) { $staged = $true; L "STAGED after $([int]((Get-Date) - $t0).TotalSeconds) s"; break }
  }
  if (-not $staged) { L "NOT staged within $WaitSeconds s after the network opened" }
  $log = Get-ChildItem "$root\data\logs" -Recurse -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  Get-Content $log.FullName -Encoding UTF8 | Where-Object { $_ -match ' update |обновление' } | Select-Object -First 30 | ForEach-Object { L "  $($_.Substring(11, [Math]::Min(210, $_.Length - 11)))" }
  if ($staged) {
    # the swap with a file of the program held by another process for 8 s: the launcher waits, says who held it and then goes on
    $held = "$root\app\ZapretKVN.dll"; Get-Process ZapretKVN | Stop-Process -Force; Start-Sleep 3
    $holder = Start-Process powershell -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', "`$s=[IO.File]::Open('$held','Open','Read','Read'); Start-Sleep 8; `$s.Close()"; Start-Sleep 2
    Start-Process "$root\ZapretKVN.exe" -ArgumentList '--apply-update'; Start-Sleep 30
    L "holder process $($holder.Id); the launcher wrote: $(if (Test-Path "$root\update\wait.txt") { Get-Content "$root\update\wait.txt" -Encoding UTF8 } else { 'nothing' })"
    L "after the next start: on disk $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion); running: $([bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue))"
  }
} catch { L ("FAILED: " + $_.Exception.Message) }
Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
L "SIGNALDONE"
