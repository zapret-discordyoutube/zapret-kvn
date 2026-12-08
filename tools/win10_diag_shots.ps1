# The whole cycle of the diagnostics upload: a real built app presses «Отправить диагностику» against the live intake (tools/win10_admin_ps1.sh tools/win10_diag_shots.ps1 'C:\Users\privacy\kvn-diag-shots\log.txt' DIAGDONE 600)
$out = "C:\Users\privacy\kvn-diag-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
Remove-Item "C:\Users\privacy\kvn-run-data\client-reports\diagnostics-limits.json" -ErrorAction SilentlyContinue   # the app's own 5-a-day count of this test install (the intake keeps its own)
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_DIAG = '1'; $env:KVN_DIAG_LIVE_SECONDS = '75'; $env:KVN_ALLOW_CONNECT = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($theme in "dark", "light") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$theme", "--theme", $theme -PassThru
  if (-not $p.WaitForExit(200000)) { $p.Kill(); "timeout $theme" | Add-Content $log }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
  if (Test-Path "$out\$theme\diag.log") { Get-Content "$out\$theme\diag.log" | Add-Content $log }
}
"DIAGDONE" | Add-Content $log
