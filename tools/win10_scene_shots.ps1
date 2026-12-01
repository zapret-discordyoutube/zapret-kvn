# The dashboard picture through a REAL connection at five traffic speeds (idle, trickle, browsing, download, saturated), drawn inside the app (window capture is blank on this VM): tools/win10_admin_ps1.sh tools/win10_scene_shots.ps1 'C:\Users\privacy\kvn-scene-shots\log.txt' SCENEDONE 300
$out = "C:\Users\privacy\kvn-scene-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_FLOWS = "C:\Users\privacy\kvn-next\tests\Kvn.Tests\corpus\clash.recorded.json"; $env:KVN_SHOT_SCENE = '1'; $env:KVN_ALLOW_CONNECT = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($theme in "dark", "light") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$theme", "--theme", $theme -PassThru
  if (-not $p.WaitForExit(150000)) { $p.Kill(); "timeout $theme" | Add-Content $log }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
  if (Test-Path "$out\$theme\scene.log") { Get-Content "$out\$theme\scene.log" | Add-Content $log }
}
"SCENEDONE" | Add-Content $log
