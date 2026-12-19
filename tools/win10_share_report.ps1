# End-to-end proof of client-reports schema 5 (`shared_devices`, the phones that use this PC): the real dev build, the vpnbot test person's servers, «Прокси для устройств в сети» on and one paired
# phone login. A device of the local network (CT 201) uses the phones' port with that login while the app runs, so the count is real; the app connects at start and once more through the self-test hook,
# and every connect writes a real report that the app sends to the intake. Run elevated in the interactive session (the firewall rule needs it):
#   tools/win10_admin_ps1.sh tools/win10_share_report.ps1 'C:\Users\privacy\kvn-share-report\log.txt' SHAREDONE 300
# The phone link is written to $out\link.txt for the device and deleted at the end; the app's journal and its report queue stay in the output folder.
$out = "C:\Users\privacy\kvn-share-report"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'HH:mm:ss.fff') $m" | Add-Content $log }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "$out\data"; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
$abc = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray()
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
function Rnd($n) { $b = New-Object byte[] $n; $rng.GetBytes($b); -join ($b | ForEach-Object { $abc[$_ % $abc.Length] }) }   # Windows PowerShell 5 has no GetInt32
$user = "phone-" + (Rnd 6); $pass = Rnd 20; $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$settings = [ordered]@{ CloseToTray = $false; Tun = $false; AutoConnect = $true; StartMinimized = $false; TourDone = $true; WinX = 40; WinY = 30; WinW = 1500; WinH = 900; LanProxy = $true
    SharedPhones = @(@{ Name = ([string][char]0x0422 + [char]0x0435 + [char]0x043B + [char]0x0435 + [char]0x0444 + [char]0x043E + [char]0x043D + " 1"); User = $user; Password = $pass; AddedAt = $now }) }
$settings | ConvertTo-Json -Depth 4 | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$env:KVN_RECONNECT_SELFTEST = "3"   # every 16 s after the start: off, 4 s later on, three times (the device is seen by the second or third)
$addr = (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -like "10.10.10.*" } | Select-Object -First 1).IPAddress
"socks5://${user}:${pass}@${addr}:1392" | Set-Content "$out\link.txt" -Encoding ASCII
L "exe $exe; install $(Get-Content "$data\client-reports\install-id")"
$p = Start-Process $exe -PassThru
L "LINKREADY"
Start-Sleep 150
$null = $p.CloseMainWindow(); if (-not $p.WaitForExit(30000)) { $p.Kill() }
Set-ItemProperty $key ProxyEnable 0
Remove-Item "$out\link.txt" -ErrorAction SilentlyContinue
Copy-Item "$data\logs\app.log" "$out\app.log" -ErrorAction SilentlyContinue
Select-String -Path "$out\app.log" -Pattern "client-report|report\]|phone|Connected|LanProxy|lan-phones" | Select-Object -Last 40 | ForEach-Object { L ("app: " + $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length))) }
L "SHAREDONE"
