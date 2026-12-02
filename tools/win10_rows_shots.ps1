# The server list rows through a real connection and a real switch, drawn inside the app (window capture is blank on this VM): tools/win10_admin_ps1.sh tools/win10_rows_shots.ps1 'C:\Users\privacy\kvn-rows-shots-log.txt' ROWSDONE
$out = "C:\Users\privacy\kvn-rows-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "C:\Users\privacy\kvn-rows-shots-log.txt"; "" | Set-Content $log
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_ROWS = '1'; 
$env:KVN_ALLOW_CONNECT = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($theme in "dark", "light") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$theme", "--theme", $theme -PassThru
  if (-not $p.WaitForExit(90000)) { $p.Kill(); "timeout $theme" | Add-Content $log }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
}
"ROWSDONE" | Add-Content $log
