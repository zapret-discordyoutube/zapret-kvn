# "The window opens slowly and goes black after a long time in the background" (owner 2026-12-06). Run elevated in the interactive session:
#   tools/win10_admin_ps1.sh tools/win10_hide_restore.ps1 'C:\Users\privacy\kvn-hide-restore\log.txt' HIDEDONE 4500
# The dev build starts on a copy of the real data, connected through a real server in system-proxy mode; KVN_HIDE_SELFTEST hides the window for each number of minutes and brings it back
# the way the tray icon does, logging when the window thread answered and when the first frame was drawn. The app's own journal (stall lines) is copied next to the log; read it on the Linux side (this file stays ASCII: Windows PowerShell 5 reads a BOM-less script as ANSI).
# "tray+trim:1,1,1" empties the app's working set before each restore (pages stay in RAM: standby or compressed); "tray+purge:1,1,1" also flushes them to the page file and
# empties the standby list, so the restore reads them from disk. 2026-12-08 win10: trim 44-48 ms, purge 228/316/688 ms to a free window thread (same 6-11 k page faults).
param([string]$Spec = $(if ($env:KVN_HIDE_SPEC) { $env:KVN_HIDE_SPEC } else { "tray:1,10,45" }))
$out = "C:\Users\privacy\kvn-hide-restore"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'HH:mm:ss.fff') $m" | Add-Content $log }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "$out\data"; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":true,"Tun":false,"AutoConnect":true,"StartMinimized":false,"TourDone":true,"WinX":40,"WinY":30,"WinW":1500,"WinH":900}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$env:KVN_HIDE_SELFTEST = $Spec; $env:KVN_HIDE_SELFTEST_LOG = $out
L "exe $exe, spec $Spec"
$p = Start-Process $exe -PassThru
if (-not $p.WaitForExit(4400000)) { L "timeout: the app did not close itself"; $p.Kill() }
L "exit $($p.ExitCode)"
Set-ItemProperty $key ProxyEnable 0
if (Test-Path "$out\hide-restore.log") { Get-Content "$out\hide-restore.log" | Where-Object { $_ -ne "HIDEDONE" } | Add-Content $log } else { L "no hide-restore.log: the self-test never ran" }
Copy-Item "$data\logs\app.log" "$out\app.log" -ErrorAction SilentlyContinue
L "HIDEDONE"
