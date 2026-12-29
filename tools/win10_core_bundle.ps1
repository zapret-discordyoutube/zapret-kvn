param([string]$Stamp, [string]$Tree = 'kvn-next', [string]$Targets = 'kvn-next-core-min,kvn-next-core')
$env:GOMAXPROCS = '8'   # win10 shares its host with others: the Go tests took 27 of 28 threads (2026-12-29)
$root = 'C:\Users\privacy'; $log = "$root\kvn-core-bundle.log"
$p = Start-Process powershell -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',"$root\$Tree\tools\cores\scripts\build_core_bundle.ps1" -WorkingDirectory "$root\$Tree\tools\cores" -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -Wait -WindowStyle Hidden
Select-String -Path $log -Pattern '^ok |FAIL|panic|error' | Select-Object -First 30 | ForEach-Object { $_.Line }
if ($p.ExitCode -ne 0) { Get-Content $log -Tail 15; Get-Content "$log.err" -Tail 25; "BUNDLE FAILED $($p.ExitCode)"; exit 1 }
$x = "$root\kvn-core-bundle-x"; Remove-Item -Recurse -Force $x -ErrorAction SilentlyContinue
& 'C:\Program Files\7-Zip\7z.exe' x -y "-o$x" "$root\$Tree\tools\cores\.cache\core-bundle\core-windows-x64.7z" | Out-Null
$dirs = $Targets -split ','
foreach ($t in $dirs) {
  if (-not (Test-Path "$root\$t")) { Copy-Item "$root\kvn-next-core-min" "$root\$t" -Recurse }
  Get-ChildItem -Recurse -File $x | ForEach-Object {
    $rel = $_.FullName.Substring($x.Length + 1); $old = "$root\$t\$rel"
    # a file that is absent was left out of the slim folder on purpose
    if (-not (Test-Path $old)) { "absent $t\$rel"; return }
    if ((Get-FileHash $_.FullName).Hash -eq (Get-FileHash $old).Hash) { return }
    $bak = "$root\kvn-core-backup-$Stamp\$t\$rel"; New-Item -ItemType Directory -Force (Split-Path $bak) | Out-Null
    Copy-Item $old $bak; Copy-Item $_.FullName $old -Force
    if ((Get-FileHash $_.FullName).Hash -eq (Get-FileHash $old).Hash) { "replaced $t\$rel" } else { "MISMATCH $t\$rel"; $bad = 1 }
  }
}
& "$root\$($dirs[0])\sing-box.exe" version | Select-Object -First 1
if ($bad) { exit 1 }
"BUNDLE OK"
