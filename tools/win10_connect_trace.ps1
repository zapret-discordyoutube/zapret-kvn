# What the window thread does while it freezes after a connect (owner 2026-12-05: 0.4-0.7 s «интерфейс не отвечал … вне отслеживаемых операций» right after every «Подключено»).
# Run elevated in the interactive session: tools/win10_admin_ps1.sh tools/win10_connect_trace.ps1 'C:\Users\privacy\kvn-connect-trace\log.txt' TRACEDONE 300
# The dev build starts under dotnet-trace (CPU samples of every managed thread + GC events) on a copy of the real data in system-proxy mode with auto-connect; it connects once at start and
# then twice more through the self-test hook. The app's own journal (stall lines with wall-clock times) and the trace (speedscope) are left in the output folder.
$out = "C:\Users\privacy\kvn-connect-trace"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'HH:mm:ss.fff') $m" | Add-Content $log }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "$out\data"; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false,"TourDone":true,"WinX":40,"WinY":30,"WinW":1500,"WinH":900}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$env:KVN_RECONNECT_SELFTEST = "2"   # 12 s after the start: off, 4 s later on, twice
$trace = "$out\connect.nettrace"; $tool = "$env:USERPROFILE\.dotnet\tools\dotnet-trace.exe"
L "exe $exe"
$t = Start-Process $tool -ArgumentList @('collect', '--providers', 'Microsoft-DotNETCore-SampleProfiler,Microsoft-Windows-DotNETRuntime:0x1:4', '--duration', '00:00:55', '--show-child-io', 'false', '-o', $trace, '--', $exe) -PassThru -WindowStyle Hidden -RedirectStandardOutput "$out\trace-out.txt" -RedirectStandardError "$out\trace-err.txt"
if (-not $t.WaitForExit(120000)) { L "trace did not finish in 120 s"; $t.Kill() }
L "trace exit $($t.ExitCode), file $((Get-Item $trace -ErrorAction SilentlyContinue).Length) bytes"
Get-Process ZapretKVN -ErrorAction SilentlyContinue | ForEach-Object { $null = $_.CloseMainWindow(); if (-not $_.WaitForExit(20000)) { $_.Kill() } }
Set-ItemProperty $key ProxyEnable 0
& $tool convert --format Speedscope -o "$out\connect.speedscope.json" $trace 2>&1 | Select-Object -Last 2 | ForEach-Object { L "convert: $_" }
Copy-Item "$data\logs\app.log" "$out\app.log" -ErrorAction SilentlyContinue
L "TRACEDONE"
