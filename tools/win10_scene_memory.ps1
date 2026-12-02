# The memory of the dashboard (elevated: tools/win10_admin_ps1.sh): the built app is run in render mode with KVN_SOAK_MIN minutes of a connected dashboard at a trickle of traffic; the app writes soak.log (private memory every 15 s and after a full collection).
param([double]$Minutes = 6)
$out = "C:\Users\privacy\kvn-soak"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SOAK_MIN = "$Minutes"; $env:KVN_ALLOW_CONNECT = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\run", "--theme", "dark" -PassThru
if (-not $p.WaitForExit([int](($Minutes + 3) * 60000))) { $p.Kill(); "timeout" | Add-Content $log }
"exit=$($p.ExitCode)" | Add-Content $log
if (Test-Path "$out\run\soak.log") { Get-Content "$out\run\soak.log" | Add-Content $log }
"SOAKDONE" | Add-Content $log
