# The MainVM wrapper leak (owner 2026-12-05, heap dump of his PC: one ComWrappers+ManagedObjectWrapperHolder[] of 134 MB rooted at Kvn.Core.MainVM). Elevated (tools/win10_admin_ps1.sh): the dev build runs on a copy of the real data in
# system-proxy mode, connects to the selected real server and sits on the dashboard; after KVN_SOAK_MIN minutes a dotnet-gcdump of the live process gives the size of the biggest wrapper-holder array and of the GC heap, and the app log gives the
# perf lines (raise rate, listeners, heap vs outside). Run twice: debugger support as built (false) and switched back on in a copy of runtimeconfig.json (the old behaviour of the runtime).
$out = "C:\Users\privacy\kvn-leak-soak-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$min = if ($env:KVN_SOAK_MIN) { [int]$env:KVN_SOAK_MIN } else { 6 }
$tool = "C:\Users\privacy\kvn-gcdump-tool"
if (-not (Test-Path "$tool\tools\net8.0\any\dotnet-gcdump.dll")) { New-Item -ItemType Directory -Force $tool | Out-Null; Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/dotnet-gcdump/9.0.661903/dotnet-gcdump.9.0.661903.nupkg" -OutFile "$tool\t.zip"; Expand-Archive "$tool\t.zip" $tool -Force }
$gcdump = "$tool\tools\net8.0\any\dotnet-gcdump.dll"
$built = Split-Path (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"
foreach ($variant in @('false', 'true')) {
  $app = "C:\Users\privacy\kvn-leak-app-$variant"; Remove-Item -Recurse -Force $app -ErrorAction SilentlyContinue; Copy-Item $built $app -Recurse
  $rc = "$app\ZapretKVN.runtimeconfig.json"; (Get-Content $rc -Raw) -replace '"System.Diagnostics.Debugger.IsSupported": false', "`"System.Diagnostics.Debugger.IsSupported`": $variant" | Set-Content $rc -Encoding UTF8
  L "variant debugger-support=${variant}: $((Select-String -Path $rc -Pattern 'Debugger.IsSupported').Line.Trim())"
  $data = "C:\Users\privacy\kvn-leak-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
  '{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
  Set-ItemProperty $key ProxyEnable 0
  $env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
  $p = Start-Process "$app\ZapretKVN.exe" -PassThru
  try {
    Start-Sleep 30
    # steady real traffic through the system proxy, so the traffic tick has something to show
    $traffic = Start-Job { $end = (Get-Date).AddMinutes($using:min); while ((Get-Date) -lt $end) { try { Invoke-WebRequest "https://speed.cloudflare.com/__down?bytes=2000000" -UseBasicParsing -TimeoutSec 20 | Out-Null } catch { }; Start-Sleep 3 } }
    Start-Sleep ($min * 60)
    Stop-Job $traffic -ErrorAction SilentlyContinue; Remove-Job $traffic -Force -ErrorAction SilentlyContinue
    $p.Refresh(); L "private $([int]($p.PrivateMemorySize64 / 1MB)) MB, working set $([int]($p.WorkingSet64 / 1MB)) MB after $min min"
    $dump = "C:\Users\privacy\kvn-leak-$variant.gcdump"; & dotnet $gcdump collect -p $p.Id -o $dump 2>&1 | Out-Null
    $report = & dotnet $gcdump report $dump 2>&1
    L "gcdump: $(($report | Select-Object -First 1).Trim())"
    $report | Where-Object { $_ -match 'ManagedObjectWrapperHolder\[\]' } | Select-Object -First 3 | ForEach-Object { L "holder array: $($_.Trim())" }
    Get-Content "$data\logs\app.log" -Encoding UTF8 | Where-Object { $_ -match 'perf     (работа|куча)' } | Select-Object -Last 6 | ForEach-Object { L $_.Substring(0, [Math]::Min(420, $_.Length)) }
    Remove-Item $dump -Force -ErrorAction SilentlyContinue
  } catch { L "ERROR: $_" }
  finally { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() }; Set-ItemProperty $key ProxyEnable 0; Start-Sleep 3 }
}
L "LEAKSOAKDONE"
