# CPU of the app while connected with a REALISTIC number of connections (elevated: tools/win10_admin_ps1.sh). The owner's PC shows 12-16 % of a core with the window open on the servers page and no animation frames drawn; an idle VM shows far less,
# so the difference is what a busy machine adds (hundreds of live connections). N connections are held open through the app's HTTP proxy (real CONNECT tunnels to a real host) and a slow download runs; the app's CPU is read over 40 s windows,
# for variants of KVN_PERF_BISECT: '' (everything), 'T' (no traffic stream), 'P' (no per-program polling), 'TP' (neither). The window is open on the servers page, not minimized.
param([string]$Variants = ',T,P,TP', [int]$Conns = 300)
$out = "C:\Users\privacy\kvn-load-cpu-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-load-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false,"ProxyHttpPort":14391,"ProxySocksPort":14390}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"; $env:KVN_START_PAGE = 'servers/list'
function Cpu { $ps = @(Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*kvn-next*' }); if ($ps.Count) { [math]::Round(($ps | Measure-Object CPU -Sum).Sum, 2) } else { 0 } }
function Window($secs, $label) { $a = Cpu; Start-Sleep $secs; $b = Cpu; L "$label over ${secs} s: app $([math]::Round($b - $a, 2)) s CPU ($([math]::Round(100 * ($b - $a) / $secs, 1)) % of one core)" }
foreach ($v in ($Variants -split ',')) {
  $env:KVN_PERF_BISECT = $v; Set-ItemProperty $key ProxyEnable 0
  $p = Start-Process $exe -PassThru; $socks = @()
  try {
    Start-Sleep 25; L "variant '$v': proxy enable=$((Get-ItemProperty $key).ProxyEnable)"
    # hold $Conns real tunnels open through the proxy
    for ($i = 0; $i -lt $Conns; $i++) { try { $c = New-Object Net.Sockets.TcpClient('127.0.0.1', 14391); $s = $c.GetStream(); $b = [Text.Encoding]::ASCII.GetBytes("CONNECT example.com:80 HTTP/1.1`r`nHost: example.com:80`r`n`r`n"); $s.Write($b, 0, $b.Length); $socks += $c } catch { break } }
    L "  held connections: $($socks.Count)"
    $dl = Start-Process curl.exe -ArgumentList '-s', '-o', 'NUL', '--limit-rate', '1500k', '--max-time', '120', '-x', 'http://127.0.0.1:14391', 'http://speed.cloudflare.com/__down?bytes=200000000' -PassThru -WindowStyle Hidden
    Start-Sleep 10
    foreach ($k in 1..2) { Window 40 "variant '$v' window $k" }
    if (-not $dl.HasExited) { $dl.Kill() }
  } catch { L "ERROR: $_" }
  finally { foreach ($c in $socks) { try { $c.Close() } catch { } }; $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() }; Set-ItemProperty $key ProxyEnable 0; Start-Sleep 3 }
}
L "LOADCPUDONE"
