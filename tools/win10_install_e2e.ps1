# Install, install over, update by files, the 0.9.x path to 1.0, autostart and uninstall of Windows 1.0 on REAL packages (owner 2026-12-21: «нормальный установщик», «нормальное обновление», «без удаления всей папки»).
# Elevated in the desktop session: tools/win10_admin_ps1.sh tools/win10_install_e2e.ps1 'C:\Users\privacy\kvn-install-e2e.txt' INSTALLE2EDONE 1500
# A and B: two packages of the new code (win10_pack.ps1 keeps them in C:\Users\privacy\kvn-releases\<version>); Old: the last 0.9.x package (per-user installer, whole-folder swap).
# The installer that RUNS here is A's, and the 0.9.x path ends in A too: one run with A = the released version checks only the update to B. Before a release run it a second time with A = the build to be released
# (KVN_PS_ARGS="-A 1.0.5-dev1 -B 1.0.5-dev2"), otherwise the new Setup.exe was never started (2026-12-22).
param([string]$A = '1.0.4', [string]$B = '1.0.5-dev1', [string]$Old = '0.9.57')   # A = the version people have now, B = the build to be released (KVN_PS_ARGS="-A 1.0.3 -B 1.0.5"); installers before 1.0.2-dev1 have no packed payload
$out = "C:\Users\privacy\kvn-install-e2e.txt"; "" | Set-Content $out
$fails = 0
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
function Check($name, $ok, $detail = '') { if ($ok) { L "OK   $name $detail" } else { $script:fails++; L "FAIL $name $detail" } }
$rel = "C:\Users\privacy\kvn-releases"; $pf = Join-Path $env:ProgramFiles 'Zapret KVN'; $base = "C:\Users\privacy\kvn-install-e2e"; $legacy = "$base\legacy"; $down = "$base\Downloads"
$ukUser = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN"; $ukMachine = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN"
$startMenu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Zapret KVN.lnk'; $task = 'ZapretKVN Next Autostart'
$setupA = "$rel\$A\ZapretKVN-Setup-$A.exe"; $setupOld = "$rel\$Old\ZapretKVN-Setup-$Old.exe"
function AsmOf($v) { if ($v -match '^(\d+\.\d+\.\d+)-dev(\d+)$') { "$($Matches[1]).$($Matches[2])" } elseif ($v -match '^\d+\.\d+\.\d+$') { "$v.0" } else { $v } }
function KillApp { Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
function Setup($exe, $argList) { $p = Start-Process $exe -ArgumentList $argList -PassThru -Wait; return $p.ExitCode }
function Ledger($root) { if (Test-Path "$root\install-files.txt") { Get-Content "$root\install-files.txt" } else { @() } }
function AppRunning($root) { [bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$root\app\ZapretKVN.exe" }) }
function Ver($root) { (Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion }
function Journal($root) { if (Test-Path "$root\update\journal.json") { ((Get-Content "$root\update\journal.json" -Raw) -replace '\s+', ' ') } else { 'none' } }
function OnDisk($root) { @(Get-ChildItem $root -Recurse -File | Where-Object { $_.FullName -notlike "$root\update\*" }).Count }
try {
  KillApp
  Check 'packages present' ((Test-Path $setupA) -and (Test-Path "$rel\$B\update-manifest.json") -and (Test-Path $setupOld)) "$setupA / $B / $setupOld"
  # a clean start: no earlier e2e copy
  foreach ($r in $pf, $legacy) { if (Test-Path "$r\ZapretKVN.exe") { Start-Process "$r\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 6 } }
  Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
  $data = Join-Path $env:APPDATA 'ZapretKVN-next'; New-Item -ItemType Directory $data -Force | Out-Null; 'e2e' | Set-Content "$data\e2e-marker.txt"

  # 1. the 0.9.x per-user copy, then the 1.0 installer moves it to Program Files
  Check 'old per-user install' ((Setup $setupOld @('/S', "/DIR=$legacy", '/NODESKTOP')) -eq 0 -and (Test-Path "$legacy\app\ZapretKVN.exe") -and (Test-Path $ukUser))
  Check 'install 1.0 (all users)' ((Setup $setupA @('/S', '/NODESKTOP')) -eq 0)
  Check 'installed in Program Files' (Test-Path "$pf\app\ZapretKVN.exe") $pf
  Check 'registered for all users (HKLM)' ((Get-ItemProperty $ukMachine -ErrorAction SilentlyContinue).InstallLocation -eq $pf)
  Check 'common Start menu shortcut' (Test-Path $startMenu)
  $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut($startMenu)   # read by Windows itself: the installer writes it through its own IShellLinkW calls
  Check 'shortcut points at the launcher' ($lnk.TargetPath -eq "$pf\ZapretKVN.exe" -and $lnk.WorkingDirectory -eq $pf -and $lnk.IconLocation -eq "$pf\ZapretKVN.exe,0" -and $lnk.Description -eq 'Zapret KVN') "$($lnk.TargetPath) | $($lnk.WorkingDirectory) | $($lnk.IconLocation) | $($lnk.Description)"
  $ledger = Ledger $pf; $n = OnDisk $pf
  Check 'ledger names every installed file' ($ledger.Count -gt 100 -and $ledger.Count -eq $n) "ledger $($ledger.Count), on disk $n"
  Check 'old per-user copy removed' (-not (Test-Path "$legacy\app") -and -not (Test-Path "$legacy\ZapretKVN.exe")) "left: $((Get-ChildItem $legacy -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName.Substring($legacy.Length) }) -join ', ')"
  Check 'old HKCU registration removed' (-not (Test-Path $ukUser))
  Check 'user data kept' (Test-Path "$data\e2e-marker.txt")

  # 2. the program starts from Program Files
  Start-Process "$pf\ZapretKVN.exe"; Start-Sleep 15; Check 'app starts from Program Files' (AppRunning $pf) (Ver $pf)
  KillApp

  # 3. the same installer over the same copy: unchanged files are not written again
  $probe = "$pf\app\ZapretKVN.dll"; $before = (Get-Item $probe).LastWriteTimeUtc
  Check 'install over' ((Setup $setupA @('/S', '/NODESKTOP')) -eq 0)
  Check 'unchanged file not rewritten' ((Get-Item $probe).LastWriteTimeUtc -eq $before) "$before"

  # 4. update A -> B by files: only changed files are staged; the launcher puts them in place and keeps the old ones aside until the new build confirms itself
  & dotnet run --project C:\Users\privacy\kvn-next\app\packtool -c Release -- stage $pf "$rel\$B" 2>&1 | ForEach-Object { L "stage: $_" }
  $staged = @(Get-ChildItem "$pf\update\files" -Recurse -File -ErrorAction SilentlyContinue).Count; $total = @(Get-ChildItem "$pf\app" -Recurse -File).Count
  Check 'only changed files staged' ($staged -gt 0 -and $staged -lt $total) "staged $staged of $total"
  Check 'journal says staged' ((Journal $pf) -match '"phase": "staged"') (Journal $pf)
  Start-Process "$pf\ZapretKVN.exe" -ArgumentList '--apply-update'; Start-Sleep 15
  Check 'new build in place and running' ((AppRunning $pf) -and (Ver $pf) -eq (AsmOf $B)) "version $(Ver $pf), journal $(Journal $pf)"
  Check 'old files kept aside until confirmed' (Test-Path "$pf\update\backup") "backup files: $(@(Get-ChildItem "$pf\update\backup" -Recurse -File -ErrorAction SilentlyContinue).Count)"
  Start-Sleep 25; Check 'new build confirmed itself' (Test-Path "$pf\update\ok")
  KillApp; Start-Process "$pf\ZapretKVN.exe"; Start-Sleep 10
  Check 'confirmed at the next start, backup deleted by name' (((Journal $pf) -match '"phase": "confirmed"') -and -not (Test-Path "$pf\update\backup")) (Journal $pf)
  $ledgerB = Ledger $pf; $nB = OnDisk $pf
  $extra = @(Get-ChildItem $pf -Recurse -File | Where-Object { $_.FullName -notlike "$pf\update\*" } | ForEach-Object { $_.FullName.Substring($pf.Length + 1) } | Where-Object { $ledgerB -notcontains $_ })
  Check 'ledger follows the update' ($ledgerB.Count -eq $nB) "ledger $($ledgerB.Count), on disk $nB, not in the ledger: $($extra -join ', ')"
  KillApp

  # 5. autostart through the installer: the app's own sign-in task, pointed at the Program Files launcher
  Check 'install with autostart' ((Setup $setupA @('/S', '/NODESKTOP', '/AUTOSTART')) -eq 0)
  $xml = (schtasks /Query /TN $task /XML 2>$null) -join ''
  Check 'autostart task points at the launcher' ($xml -match [regex]::Escape("$pf\ZapretKVN.exe"))
  Check 'autostart request for the app' ((Get-Content "$pf\update\autostart.txt" -ErrorAction SilentlyContinue) -eq 'on')

  # 6. the person's folder: install straight into a folder with their own files, then uninstall: only the program's files go
  New-Item -ItemType Directory "$down\photos" -Force | Out-Null; Copy-Item C:\Users\privacy\kvn-next\README.md "$down\README.md"; Copy-Item C:\Users\privacy\kvn-next\docs\ARCHITECTURE.md "$down\photos\ARCHITECTURE.md"
  $mine = @{ "$down\README.md" = (Get-FileHash "$down\README.md").Hash; "$down\photos\ARCHITECTURE.md" = (Get-FileHash "$down\photos\ARCHITECTURE.md").Hash }
  Check 'install into the folder with the person''s files' ((Setup $setupA @('/S', "/DIR=$down", '/NODESKTOP')) -eq 0 -and (Test-Path "$down\app\ZapretKVN.exe"))
  Start-Process "$down\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8
  Check 'uninstall removed the program' (-not (Test-Path "$down\app") -and -not (Test-Path "$down\ZapretKVN.exe") -and -not (Test-Path "$down\install-files.txt"))
  $kept = $true; foreach ($f in $mine.Keys) { if (-not (Test-Path $f) -or (Get-FileHash $f).Hash -ne $mine[$f]) { $kept = $false } }
  Check 'the person''s files and folder stay' ($kept -and (Test-Path $down)) "$((Get-ChildItem $down -Recurse -File | ForEach-Object { $_.FullName.Substring($down.Length + 1) }) -join ', ')"
  Check 'autostart task removed by uninstall' (-not (((schtasks /Query /TN $task 2>$null) -join '') -match 'ZapretKVN'))

  # 7. the Program Files copy: uninstall leaves nothing, the folder goes because it held only the program
  Start-Process "$pf\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8
  Check 'Program Files copy fully removed' (-not (Test-Path $pf)) "left: $((Get-ChildItem $pf -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }) -join ', ')"
  Check 'user data kept without --purge' (Test-Path "$data\e2e-marker.txt")

  # 8. the 0.9.x path to 1.0: the OLD launcher swaps a full stage of the new build (what a 0.9.57 app stages), the new app replaces the launcher, the NEW launcher confirms and removes app.prev file by file
  Check 'old per-user install again' ((Setup $setupOld @('/S', "/DIR=$legacy", '/NODESKTOP')) -eq 0)
  & "$PSScriptRoot\tools\win10_portable_copy.ps1" $A "$base\portableA"
  $verA = (Get-Item "$base\portableA\app\ZapretKVN.exe").VersionInfo.FileVersion
  Copy-Item "$base\portableA\app" "$legacy\update\stage" -Recurse
  [IO.File]::WriteAllText("$legacy\update\stage.complete", $verA); [IO.File]::WriteAllText("$legacy\update\journal.json", "{""phase"":""staged"",""version"":""$verA"",""attempts"":0,""bad_version"":"""",""apply_at"":""""}")
  Start-Process "$legacy\ZapretKVN.exe" -ArgumentList '--apply-update'; Start-Sleep 15
  Check 'old launcher swapped in the new build' ((AppRunning $legacy) -and (Ver $legacy) -eq $verA -and (Test-Path "$legacy\app.prev")) "version $(Ver $legacy)"
  Start-Sleep 25; KillApp
  Check 'new app replaced the launcher at the root' ((Get-FileHash "$legacy\ZapretKVN.exe").Hash -eq (Get-FileHash "$legacy\app\launcher\ZapretKVN.exe").Hash)
  Start-Process "$legacy\ZapretKVN.exe"; Start-Sleep 10
  Check 'new launcher confirmed the old-style swap and removed app.prev' (((Journal $legacy) -match '"phase": "confirmed"') -and -not (Test-Path "$legacy\app.prev")) (Journal $legacy)
  Check 'ledger written for the copy that came from 0.9.x' ((Ledger $legacy).Count -gt 100)
  KillApp; Start-Process "$legacy\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8
  Check 'that copy uninstalls fully' (-not (Test-Path "$legacy\app"))

  # 9. the portable mode of the installer (since the release after 1.0.5; the ones before had a zip): one folder, nothing of an installed copy is touched, neither by the copying nor by the update and the removal
  if (Test-Path "$rel\$A\ZapretKVN-$A-portable-win-x64.zip") { L "SKIP portable mode: $A is older than it (run again with -A = the build to be released)" }
  else {
    $stick = "$base\stick\Zapret KVN"
    function Installed { $l = (New-Object -ComObject WScript.Shell).CreateShortcut($startMenu); "$((Get-ItemProperty $ukMachine -ErrorAction SilentlyContinue).InstallLocation) | $(Test-Path $startMenu) $($l.TargetPath) | $(((schtasks /Query /TN $task /XML 2>$null) -join '') -match [regex]::Escape("$pf\ZapretKVN.exe")) | $(@(Get-ChildItem $pf -Recurse -File -ErrorAction SilentlyContinue).Count) | $(Test-Path "$pf\data")" }
    Check 'portable: an installed copy beside it' ((Setup $setupA @('/S', '/NODESKTOP', '/AUTOSTART')) -eq 0); $was = Installed
    Check 'portable: made by the installer' ((Setup $setupA @('/S', '/PORTABLE', "/DIR=""$stick""")) -eq 0 -and (Test-Path "$stick\app\ZapretKVN.exe") -and (Test-Path "$stick\data\README.txt")) "$(@(Get-ChildItem $stick -Recurse -File -ErrorAction SilentlyContinue).Count) files"
    Check 'portable: the installed copy is untouched' ((Installed) -eq $was) (Installed)
    $code = Setup $setupA @('/S', '/PORTABLE', "/DIR=""$pf"""); Check 'portable: refused in the folder of the installed copy' ($code -eq 1 -and -not (Test-Path "$pf\data") -and (Installed) -eq $was) "exit $code"
    Start-Process "$stick\ZapretKVN.exe"; Start-Sleep 20; Check 'portable: starts' (AppRunning $stick) (Ver $stick); KillApp
    $own = @(Get-ChildItem "$stick\data" -Recurse -File | Where-Object Name -ne 'README.txt'); Check 'portable: keeps its settings beside itself' ($own.Count -gt 0) "$($own.Count) files: $(($own | Select-Object -First 6 -ExpandProperty Name) -join ', ')"
    $mark = "$stick\data\e2e-marker.txt"; 'mine' | Set-Content $mark; $exeTime = (Get-Item "$stick\app\ZapretKVN.dll").LastWriteTimeUtc
    Check 'portable: laid over itself, settings and equal files stay' ((Setup $setupA @('/S', '/PORTABLE', "/DIR=""$stick""")) -eq 0 -and (Test-Path $mark) -and (Get-Item "$stick\app\ZapretKVN.dll").LastWriteTimeUtc -eq $exeTime)
    & dotnet run --project C:\Users\privacy\kvn-next\app\packtool -c Release -- stage $stick "$rel\$B" 2>&1 | ForEach-Object { L "stage: $_" }
    Start-Process "$stick\ZapretKVN.exe" -ArgumentList '--apply-update'; Start-Sleep 20
    Check 'portable: updates itself by files' ((AppRunning $stick) -and (Ver $stick) -eq (AsmOf $B) -and (Test-Path $mark)) "version $(Ver $stick)"; KillApp
    Check 'portable: the installed copy is still untouched' ((Installed) -eq $was) (Installed)
    Start-Process "$stick\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8
    Check 'portable: its removal leaves the installed copy and the settings' (-not (Test-Path "$stick\app") -and (Test-Path $mark) -and (Installed) -eq $was) (Installed)
    Start-Process "$pf\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8; Check 'portable: the installed copy uninstalls fully' (-not (Test-Path $pf) -and -not (Test-Path $ukMachine))
  }
} catch { $fails++; L ("FAILED: " + $_.Exception.Message + " at " + $_.InvocationInfo.PositionMessage) }
L "failures: $fails"
L "INSTALLE2EDONE"
