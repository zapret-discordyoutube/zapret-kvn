# Checks the PACKAGED app (not the build folder): unpack the portable zip, use its own core and template, run the real lifecycle, then install silently and uninstall.
$out = "C:\Users\privacy\kvn-pkg-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$zip = "C:\Users\privacy\kvn-next\dist\ZapretKVN-0.9.0-dev1-portable-win-x64.zip"; $root = "C:\Users\privacy\kvn-pkg\portable"
Remove-Item -Recurse -Force "C:\Users\privacy\kvn-pkg" -ErrorAction SilentlyContinue; New-Item -ItemType Directory $root -Force | Out-Null
Expand-Archive $zip $root; L ("unpacked: " + (Get-ChildItem $root -Name) -join ',')
L ("app\core: " + ((Get-ChildItem "$root\app\core" -Name) -join ','))
L ("template: " + (Test-Path "$root\app\templates\sing-box\default.json") + ", guide: " + (Test-Path "$root\GUIDE-ru.md") + ", data: " + (Test-Path "$root\data"))
Copy-Item C:\Users\privacy\kvn-run-data\state.dat "$root\data\state.dat"
'{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false}' | Set-Content "$root\data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0; Remove-ItemProperty $key ProxyServer -ErrorAction SilentlyContinue
Remove-Item Env:KVN_DATA, Env:KVN_CORE_DIR -ErrorAction SilentlyContinue
$launcher = Start-Process "$root\ZapretKVN.exe" -PassThru; Start-Sleep -Seconds 14
$app = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\app\*" } | Select-Object -First 1
L ("launcher exited: " + $launcher.HasExited + ", app running: " + [bool]$app)
$now = Get-ItemProperty $key; L "proxy during: enable=$($now.ProxyEnable) server=$($now.ProxyServer)"
L ("cores (from package): " + (@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' -and $_.Path -like "$root\*" } | ForEach-Object { $_.ProcessName }) -join ','))
try { $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 http://example.com/ -Proxy "http://$($now.ProxyServer)"; L "page via system proxy: $($r.StatusCode)" } catch { L "page FAILED: $($_.Exception.Message)" }
if ($app) { $null = $app.CloseMainWindow(); if (-not $app.WaitForExit(20000)) { L "app did not exit"; $app.Kill() } }
Start-Sleep -Seconds 2; $after = Get-ItemProperty $key; L "proxy after close: enable=$($after.ProxyEnable) server=$($after.ProxyServer)"
L ("data written in package folder: " + ((Get-ChildItem "$root\data" -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length + 1) }) -join ', '))
L ("cores left: " + @(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)
# silent install, start, uninstall
$inst = "C:\Users\privacy\kvn-pkg\installed"; $uk = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN"
$s = Start-Process "C:\Users\privacy\kvn-next\dist\ZapretKVN-Setup-0.9.0-dev1.exe" -ArgumentList "/S", "/DIR=$inst", "/NODESKTOP" -PassThru -Wait; L ("setup exit: " + $s.ExitCode)
L ("installed files: launcher=" + (Test-Path "$inst\ZapretKVN.exe") + " app=" + (Test-Path "$inst\app\ZapretKVN.exe") + " core=" + (Test-Path "$inst\app\core\sing-box.exe") + " template=" + (Test-Path "$inst\app\templates\sing-box\default.json") + " uninstall key=" + (Test-Path $uk))
Remove-Item "$env:APPDATA\ZapretKVN-next" -Recurse -Force -ErrorAction SilentlyContinue
$l2 = Start-Process "$inst\ZapretKVN.exe" -PassThru; Start-Sleep -Seconds 8
$a2 = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$inst\app\*" } | Select-Object -First 1
L ("installed app running: " + [bool]$a2 + ", data folder: " + (Test-Path "$env:APPDATA\ZapretKVN-next"))
if ($a2) { $null = $a2.CloseMainWindow(); if (-not $a2.WaitForExit(15000)) { $a2.Kill() } }
$u = Start-Process "$inst\ZapretKVN.exe" -ArgumentList "--uninstall", "--silent", "--purge" -PassThru -Wait; Start-Sleep -Seconds 6
L ("after uninstall: folder=" + (Test-Path $inst) + " key=" + (Test-Path $uk) + " appdata=" + (Test-Path "$env:APPDATA\ZapretKVN-next"))
"PKGDONE" | Add-Content $out
