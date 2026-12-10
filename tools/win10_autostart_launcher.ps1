# The sign-in task must start a package through its LAUNCHER, or a staged update is never applied at sign-in (owner's PC 2026-12-10: a reboot left 0.9.30 running with 0.9.33 staged,
# because the task named app\ZapretKVN.exe). Run elevated in the interactive session:
#   tools/win10_build_and_run.sh tools/win10_autostart_launcher.ps1 'C:\Users\privacy\kvn-autostart-e2e\log.txt' AUTOSTARTDONE 600
# The same harness twice, on a real portable package whose task is pre-pointed at app\ZapretKVN.exe (the owner's state): BEFORE = the released build in app\, AFTER = the dev build of this
# tree copied over app\. Each start runs the app's own start-up repair of the task; the log says which program the task starts afterwards (ASCII only: PowerShell 5 reads it as ANSI).
param([string]$Release = $(if ($env:KVN_AUTOSTART_RELEASE) { $env:KVN_AUTOSTART_RELEASE } else { "" }))
$base = "C:\Users\privacy\kvn-autostart-e2e"; Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
$log = "$base\log.txt"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'HH:mm:ss') $m" | Add-Content $log }
$task = "ZapretKVN Next Autostart"
function TaskCommand { $x = schtasks /Query /TN $task /XML 2>$null; if ($LASTEXITCODE -ne 0) { return "no task" }; ([xml]($x -join "`n")).Task.Actions.Exec.Command }
if (-not $Release) { $Release = (Get-ChildItem C:\Users\privacy\kvn-releases -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } | Select-Object -Last 1).Name }
$zip = "C:\Users\privacy\kvn-releases\$Release\ZapretKVN-$Release-portable-win-x64.zip"
$build = Split-Path (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
try {
  foreach ($case in "before", "after") {
    $root = "$base\$case"; Expand-Archive $zip $root -Force
    if ($case -eq "after") { robocopy $build "$root\app" /E /NFL /NDL /NJH /NJS /NP | Out-Null }
    $data = "$root\data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse; $env:KVN_DATA = $data   # real prepared data: an empty folder would import the old Python app's settings (autostart off) at first start
    '{"LaunchOnStartup":true,"AutoConnect":false,"TourDone":true,"CloseToTray":true}' | Set-Content "$data\settings.json" -Encoding UTF8
    schtasks /Create /TN $task /TR "`"$root\app\ZapretKVN.exe`" --tray" /SC ONLOGON /RL HIGHEST /F | Out-Null
    L "$case : app $((Get-Item "$root\app\ZapretKVN.exe").VersionInfo.FileVersion) ($(if ($case -eq 'after') { 'dev build of this tree' } else { "release $Release" })); task starts $(TaskCommand)"
    Start-Process "$root\ZapretKVN.exe"; Start-Sleep 30
    $cmd = TaskCommand; $ok = $cmd -eq "$root\ZapretKVN.exe"
    L "$case : after one start the task starts $cmd -> $(if ($ok) { 'the LAUNCHER (staged updates apply at sign-in)' } else { 'NOT the launcher (a staged update is skipped at sign-in)' })"
    Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 3
  }
} catch { L ("FAILED: " + $_.Exception.Message) }
schtasks /Delete /TN $task /F 2>$null | Out-Null
L "AUTOSTARTDONE"
