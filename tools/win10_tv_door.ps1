# The way in for a TV that has only a DNS field, in the REAL program on win10: a copy of the real data, the system proxy mode, auto-connect, the door on. The program stays up until the file stop appears (at most 6 minutes),
# so another computer of the network can play the TV (tools/tv_door_client.py ADDRESS). Needs the interactive session and administrator rights:
#   tools/win10_admin_ps1.sh tools/win10_tv_door.ps1 'C:\Users\privacy\kvn-tv-door\log.txt' DOORREADY 120
param([string]$Tun = 'false')
$out = "C:\Users\privacy\kvn-tv-door"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'HH:mm:ss') $m" | Add-Content $log -Encoding UTF8 }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "$out\data"; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
('{"CloseToTray":false,"Tun":TUNMODE,"AutoConnect":true,"StartMinimized":false,"TourDone":true,"TvDns":true}' -replace 'TUNMODE', $Tun) | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
function Rules { @(Get-NetFirewallRule -DisplayName "Zapret KVN TV*" -ErrorAction SilentlyContinue | ForEach-Object { "$($_.DisplayName):$($_.Enabled)" }) -join ", " }
function Ports { (@(Get-NetTCPConnection -State Listen -LocalPort 53, 80, 443 -ErrorAction SilentlyContinue | ForEach-Object { "tcp $($_.LocalAddress):$($_.LocalPort) $((Get-Process -Id $_.OwningProcess).ProcessName)" }) + @(Get-NetUDPEndpoint -LocalPort 53 -ErrorAction SilentlyContinue | ForEach-Object { "udp $($_.LocalAddress):53 $((Get-Process -Id $_.OwningProcess).ProcessName)" })) -join "; " }
L "before: ports [$(Ports)] rules [$(Rules)]"
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 25
L "during: alive=$(-not $p.HasExited) ports [$(Ports)] rules [$(Rules)] proxy=$((Get-ItemProperty $key).ProxyEnable)"
L "DOORREADY"
for ($i = 0; $i -lt 360 -and -not (Test-Path "$out\stop"); $i++) { Start-Sleep -Seconds 1 }
$null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { L "did not exit in 20 s"; $p.Kill() }
Start-Sleep -Seconds 2; L "after: ports [$(Ports)] rules [$(Rules)] proxy=$((Get-ItemProperty $key).ProxyEnable)"
if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String "телевизор|ERROR|Подключено" | Select-Object -First 30 | ForEach-Object { L ("  " + $_.Line) } }
Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue
L "DOORDONE"
