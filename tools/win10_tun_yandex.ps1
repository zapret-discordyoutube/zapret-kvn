# The REAL app in TUN mode with the default template (routing «Россия напрямую»): do Yandex mail and weather open, which outbound and rule did the core pick,
# what did the DNS answer. Field report 2026-12-17 (0.9.39, TUN, default routing: mail.yandex.ru and yandex.ru/pogoda do not open).
$root = "C:\Users\privacy\kvn-next"; $marker = "$root\tun.done"; $out = "C:\Users\privacy\kvn-tun-yandex-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
Remove-Item $marker -ErrorAction SilentlyContinue
Start-Process powershell -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $root\tools\tun_watch.ps1 -Seconds 150 -Marker $marker"; Start-Sleep -Seconds 2
function TunUp { @(Get-NetAdapter -Name 'xftun*' -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up').Count }
$exe = (Get-ChildItem "$root\app\winui\bin" -Recurse -Filter ZapretKVN.exe | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-run-data4"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
Remove-Item -Recurse -Force "$data\templates", "$data\templates-installed" -ErrorAction SilentlyContinue   # the shipped default template, as a fresh install has it
'{"CloseToTray":false,"Tun":true,"AutoConnect":true}' | Set-Content "$data\settings.json" -Encoding UTF8
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core-min"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
function Fetch($u) { $sw = [Diagnostics.Stopwatch]::StartNew(); try { $r = [Net.HttpWebRequest]::Create($u); $r.Proxy = $null; $r.Timeout = 15000; $r.AllowAutoRedirect = $true; $r.UserAgent = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36'; $resp = $r.GetResponse(); $s = "$([int]$resp.StatusCode) final=$($resp.ResponseUri.Host)$($resp.ResponseUri.AbsolutePath) in $($sw.ElapsedMilliseconds) ms"; $resp.Close(); $s } catch [Net.WebException] { if ($_.Exception.Response) { "$([int]$_.Exception.Response.StatusCode) in $($sw.ElapsedMilliseconds) ms" } else { "FAIL after $($sw.ElapsedMilliseconds) ms: $($_.Exception.Status) $($_.Exception.Message)" } } }
$urls = 'https://mail.yandex.ru/', 'https://yandex.ru/pogoda/', 'https://yandex.ru/', 'https://ya.ru/'
foreach ($u in $urls) { L "before the app: $u -> $(Fetch $u)" }
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 18
L "app alive: $(-not $p.HasExited), tun adapters up: $(TunUp)"
foreach ($h in 'mail.yandex.ru','yandex.ru','passport.yandex.ru','yastatic.net') { try { L ("dns in TUN {0}: {1}" -f $h, ((Resolve-DnsName $h -Type A -DnsOnly -ErrorAction Stop | Where-Object Type -eq 'A' | Select-Object -ExpandProperty IPAddress) -join ',')) } catch { L "dns in TUN $h FAILED: $($_.Exception.Message)" } }
foreach ($u in $urls) { L "through TUN: $u -> $(Fetch $u)" }
try { $conns = (Invoke-RestMethod -TimeoutSec 5 http://127.0.0.1:19090/connections).connections; foreach ($c in ($conns | Where-Object { $_.metadata.host -match 'yandex|ya\.ru|yastatic' } | Select-Object -First 12)) { L ("  core: {0}:{1} via {2} rule {3}" -f $c.metadata.host, $c.metadata.destinationPort, ($c.chains -join '>'), $c.rule) } } catch { L "clash api: $($_.Exception.Message)" }
if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String 'yandex|ya\.ru|yastatic' | Select-Object -Last 15 | ForEach-Object { L ("  log: " + $_.Line.Substring(0, [Math]::Min(220, $_.Line.Length))) } }
$null = $p.CloseMainWindow(); if (-not $p.WaitForExit(30000)) { L "app did not exit"; $p.Kill() } else { L "app exited" }
Start-Sleep -Seconds 2
L "after close: tun adapters up: $(TunUp)"
New-Item $marker -ItemType File -Force | Out-Null
"TUNYANDEXDONE" | Add-Content $out
