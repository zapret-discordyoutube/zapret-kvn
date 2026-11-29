# The Updates page in its working states (looking, 27 %, 82 %, staged), drawn inside the app (window capture is blank on this VM): tools/win10_admin_ps1.sh tools/win10_update_shots.ps1 'C:\Users\privacy\kvn-update-shots-log.txt' SHOTSDONE
$out = "C:\Users\privacy\kvn-update-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "C:\Users\privacy\kvn-update-shots-log.txt"; "" | Set-Content $log
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_UPDATE = '1'; $env:KVN_SHOT_NOTES = "C:\Users\privacy\kvn-next\docs\release\dev15-notes.md"
$env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($theme in "dark", "light") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$theme", "--theme", $theme -PassThru
  if (-not $p.WaitForExit(90000)) { $p.Kill(); "timeout $theme" | Add-Content $log }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
}
"SHOTSDONE" | Add-Content $log
