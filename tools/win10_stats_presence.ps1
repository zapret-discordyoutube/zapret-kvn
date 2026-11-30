# Proof that the real app holds the long question to the statistics server and is counted on the site (channel dev): run through tools/win10_build_and_run.sh (WinUI needs the interactive session).
$log = "C:\Users\privacy\kvn-presence-log.txt"; Remove-Item $log -ErrorAction SilentlyContinue
function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log }
function Stats() { try { $j = Invoke-RestMethod "https://git.zapret.moe/api/zapret/kvn/stats.json" -TimeoutSec 20; $v = ($j.online.versions | ForEach-Object { "$($_.channel) $($_.version) x$($_.count)" }) -join "; "; "online total=$($j.online.total) stable=$($j.online.stable) dev=$($j.online.dev) busy=$($j.online.busy) | $v | updates: done=$($j.updates_24h.done)" } catch { "stats unavailable: $($_.Exception.Message)" } }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-presence-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; New-Item -ItemType Directory $data | Out-Null
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
'{"AutoUpdate":true,"TourDone":true,"CloseToTray":false}' | Set-Content "$data\settings.json" -Encoding UTF8
L "before the app:  $(Stats)"
$p = Start-Process $exe -PassThru
foreach ($i in 1..12) { Start-Sleep -Seconds 10; L "app running +$($i * 10) s:  $(Stats)" }
$p.Kill(); $p.WaitForExit(); Start-Sleep -Seconds 15
L "app stopped +15 s:  $(Stats)"
if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String -Pattern "update:|update " | Select-Object -First 8 | ForEach-Object { L ("journal: " + $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length))) } } else { L "no journal file" }
L "PRESENCEDONE"
