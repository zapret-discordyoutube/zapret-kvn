# The REAL app in its default TUN mode, under the watchdog (tun_watch.ps1 kills the cores and the app if this script hangs).
param([string]$App = '')   # the program of a package; without it the build in bin\
$root = "C:\Users\privacy\kvn-next"; $marker = "$root\tun.done"; $out = "C:\Users\privacy\kvn-app-tun-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
Remove-Item $marker -ErrorAction SilentlyContinue
Start-Process powershell -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $root\tun_watch.ps1 -Seconds 150 -Marker $marker"; Start-Sleep -Seconds 2
function Get-Direct($u) { $w = New-Object Net.WebClient; $w.Proxy = $null; $w.DownloadString($u) }   # Windows PowerShell 5.1 has no -NoProxy
function PublicIp { foreach ($u in 'https://icanhazip.com','https://api64.ipify.org','https://ifconfig.co/ip') { try { return (Get-Direct $u).Trim() } catch { } }; return "none" }
function TunUp { @(Get-NetAdapter -Name 'xftun*' -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up').Count }
$exe = if ($App) { $App } else { (Get-ChildItem "$root\app\winui\bin" -Recurse -Filter ZapretKVN.exe | Select-Object -First 1).FullName }
$data = "C:\Users\privacy\kvn-run-data3"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":true,"AutoConnect":true}' | Set-Content "$data\settings.json" -Encoding UTF8
$env:KVN_DATA = $data; if (-not $App) { $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core-min" }   # a package runs on its own cores
$before = PublicIp; L "public address before: $(if ($before -ne 'none') { 'obtained' } else { 'NONE' }), tun adapters up: $(TunUp)"
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 15
L "app alive: $(-not $p.HasExited), tun adapters up: $(TunUp)"
$during = PublicIp; L "address changed through the tunnel: $($during -ne $before -and $during -ne 'none')"
function Fam($a) { if ($a -match ':') { 'IPv6' } elseif ($a -match '^\d+\.\d+\.\d+\.\d+$') { 'IPv4' } else { $a } }
L "families: before=$(Fam $before) during=$(Fam $during)"
foreach ($u in 'https://icanhazip.com','https://api64.ipify.org','https://ifconfig.co/ip','https://ipinfo.io/ip') { try { $a = (Get-Direct $u).Trim(); L ("  {0}: {1}, same as before: {2}" -f ([uri]$u).Host, (Fam $a), ($a -eq $before)) } catch { L ("  {0}: failed" -f ([uri]$u).Host) } }
# which outbound and which rule did the core pick for each echo host? Hold connections open and ask the clash API (the core's own account).
$held = @(); foreach ($h in 'icanhazip.com','api64.ipify.org','example.com') { try { $c = New-Object Net.Sockets.TcpClient; $c.Connect($h, 80); $st = $c.GetStream(); $req = [Text.Encoding]::ASCII.GetBytes("GET / HTTP/1.1`r`nHost: $h`r`nConnection: keep-alive`r`n`r`n"); $st.Write($req, 0, $req.Length); $held += $c } catch { L "  could not hold $h" } }
Start-Sleep -Seconds 1
try { $conns = (Invoke-RestMethod -TimeoutSec 5 http://127.0.0.1:19090/connections).connections; $routed = @($conns | Where-Object { $_.metadata.host -eq "example.com" -and ($_.chains -join ">") -like "*proxy" }).Count; L "example.com routed through the proxy outbound: $($routed -gt 0)"; foreach ($c in $conns) { if ($c.metadata.host -match 'icanhazip|ipify|example' -or $c.chains -contains 'direct') { L ("  core says: host={0} chains={1} rule={2} {3}" -f $(if ($c.metadata.host -match 'icanhazip|ipify|example') { $c.metadata.host } else { '(vpn server)' }), ($c.chains -join '>'), $c.rule, $c.rulePayload) } } } catch { L "  clash api: $($_.Exception.Message)" }
foreach ($c in $held) { $c.Close() }
Start-Sleep -Seconds 2
if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String 'icanhazip|ipify|ifconfig|ipinfo' | Select-Object -First 8 | ForEach-Object { L ("  log: " + $_.Line.Substring(24, [Math]::Min(150, $_.Line.Length - 24))) } }
try { $r = Get-Direct "http://example.com/"; L "page with no proxy setting: $(if ($r -match 'Example Domain') { 'ok' } else { 'wrong content' })" } catch { L "page FAILED: $($_.Exception.Message)" }
$ps = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; L "system proxy untouched in TUN mode: enable=$($ps.ProxyEnable)"
$null = $p.CloseMainWindow(); if (-not $p.WaitForExit(30000)) { L "app did not exit"; $p.Kill() } else { L "app exited" }
Start-Sleep -Seconds 2
L "after close: tun adapters up: $(TunUp), cores left: $(@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)"
$after = PublicIp; L "address back to direct: $($after -eq $before)"
New-Item $marker -ItemType File -Force | Out-Null
"TUNAPPDONE" | Add-Content $out
