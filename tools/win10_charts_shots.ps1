# The traffic charts of «История» and of a program's details (2026-12-13), drawn from a REAL traffic history: KVN_CHART_HISTORY (default: the owner's
# history pulled through the panel PC line, kept only on the VM) is put into the shot data folder for the run and the VM's own file is put back after.
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$out = "C:\Users\privacy\kvn-shots-charts"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$data = "C:\Users\privacy\kvn-run-data"; $hist = if ($env:KVN_CHART_HISTORY) { $env:KVN_CHART_HISTORY } else { "C:\Users\privacy\kvn-private\traffic_history-owner.json" }
$own = Join-Path $data "traffic_history.json"; $backup = "C:\Users\privacy\kvn-private\traffic_history-vm-backup.json"
if (Test-Path $own) { Copy-Item $own $backup -Force }
Copy-Item $hist $own -Force
$env:KVN_SHOT_CHARTS = "1"; $env:KVN_SHOT_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
try {
  foreach ($theme in "light","dark") {
    $p = Start-Process $exe.FullName -ArgumentList "--shot","$out\$theme","--theme",$theme -PassThru
    if (-not $p.WaitForExit(180000)) { $p.Kill(); "timeout $theme" | Add-Content "$out\log.txt" }
    "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content "$out\log.txt"
  }
} finally {
  if (Test-Path $backup) { Copy-Item $backup $own -Force } else { Remove-Item $own -Force -ErrorAction SilentlyContinue }
}
Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter crash.txt -ErrorAction SilentlyContinue | ForEach-Object { "CRASH FILE $($_.FullName)" | Add-Content "$out\log.txt" }
"SHOTDONE" | Add-Content "$out\log.txt"
