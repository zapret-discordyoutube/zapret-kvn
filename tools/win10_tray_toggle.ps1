# Proof of the tray-click toggle on a REAL window (owner 2026-12-02: one click hides the window to the tray, the next opens it). Run elevated: tools/win10_admin_ps1.sh tools/win10_tray_toggle.ps1 'C:\Users\privacy\kvn-tray-toggle\log.txt' TRAYDONE 120
# The app is started normally (a real window); KVN_TRAY_SELFTEST=1 makes it call the very handler the tray icon calls, four times, and write the real visibility after each click.
$out = "C:\Users\privacy\kvn-tray-toggle"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$data = "$out\data"; New-Item -ItemType Directory $data | Out-Null; '{"TourDone":true,"WinX":60,"WinY":40,"WinW":1200,"WinH":760}' | Set-Content "$data\settings.json" -Encoding UTF8
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"; $env:KVN_TRAY_SELFTEST = "1"; $env:KVN_TRAY_SELFTEST_LOG = $out
$p = Start-Process $exe.FullName -PassThru
if (-not $p.WaitForExit(90000)) { $p.Kill(); "timeout (app did not close itself)" | Add-Content $log }
"exit=$($p.ExitCode)" | Add-Content $log
if (Test-Path "$out\tray-toggle.log") { Get-Content "$out\tray-toggle.log" | Add-Content $log } else { "no tray-toggle.log: the self-test never ran" | Add-Content $log }
"TRAYDONE" | Add-Content $log
