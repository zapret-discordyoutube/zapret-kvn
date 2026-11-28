$out = "C:\Users\privacy\kvn-run-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-run-data2"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"
Set-ItemProperty $key ProxyEnable 0; Remove-ItemProperty $key ProxyServer -ErrorAction SilentlyContinue   # a clean start state
$before = (Get-ItemProperty $key).ProxyEnable; $beforeSrv = (Get-ItemProperty $key).ProxyServer
L "proxy before: enable=$before server=$beforeSrv"
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$p = Start-Process $exe -PassThru
Start-Sleep -Seconds 12
L "app alive: $(-not $p.HasExited)"
$now = Get-ItemProperty $key; L "proxy during: enable=$($now.ProxyEnable) server=$($now.ProxyServer)"
L ("cores running: " + (@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' } | ForEach-Object { $_.ProcessName }) -join ','))
try { $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 http://example.com/ -Proxy "http://$($now.ProxyServer)"; L "page via system proxy: $($r.StatusCode) len=$($r.Content.Length)" } catch { L "page via proxy FAILED: $($_.Exception.Message)" }
$null = $p.CloseMainWindow()
if (-not $p.WaitForExit(20000)) { L "did not exit in 20 s; killing"; $p.Kill() } else { L "exit code: $($p.ExitCode)" }
Start-Sleep -Seconds 2
$after = Get-ItemProperty $key; L "proxy after: enable=$($after.ProxyEnable) server=$($after.ProxyServer)"
L ("cores left: " + @(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)
L ("backup file left: " + (Test-Path "$data\system-proxy-backup.json"))
L ("app.log tail:"); if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String "Выход|стоп" | ForEach-Object { L ("  " + $_.Line) } }
L ("stats saved: " + (Test-Path "$data\stats.json"))

# ---- phase 2: the app dies while connected (a crash): the job object must take the cores with it, the proxy stays on until the next launch restores it ----
L "phase 2: crash while connected"
$p2 = Start-Process $exe -PassThru; Start-Sleep -Seconds 12
L ("phase 2 proxy during: enable=" + (Get-ItemProperty $key).ProxyEnable)
Stop-Process -Id $p2.Id -Force; Start-Sleep -Seconds 2
L ("after crash: proxy enable=" + (Get-ItemProperty $key).ProxyEnable + ", cores left=" + @(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count + ", backup file=" + (Test-Path "$data\system-proxy-backup.json"))
'{"CloseToTray":false,"Tun":false,"AutoConnect":false,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$p3 = Start-Process $exe -PassThru; Start-Sleep -Seconds 8
L ("next launch recovered: proxy enable=" + (Get-ItemProperty $key).ProxyEnable + ", backup file=" + (Test-Path "$data\system-proxy-backup.json"))
$null = $p3.CloseMainWindow(); if (-not $p3.WaitForExit(20000)) { $p3.Kill() }
"RUNDONE" | Add-Content $out
