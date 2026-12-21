# The calm loop of the connection button, drawn inside the app (window capture is blank on this VM, and without a graphics card the loop is off by rule, so KVN_SHOT_IDLE_PHASE changes that here):
#   KVN_SHOT_IDLE_PHASE=<degrees>  holds the button at that point of its circle (pictures at 45/135/225/315 degrees show the lean and the rock);
#   KVN_SHOT_IDLE_PHASE=run        runs the real loop although there is no graphics card (two runs: the button must stand differently in the two pictures).
# tools/win10_admin_ps1.sh tools/win10_idle_shots.ps1 'C:\Users\privacy\kvn-idle-shots\log.txt' IDLEDONE 900
$out = "C:\Users\privacy\kvn-idle-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_FLOWS = "C:\Users\privacy\kvn-next\tests\Kvn.Tests\corpus\clash.recorded.json"; $env:KVN_SHOT_SCENE = '1'; $env:KVN_ALLOW_CONNECT = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
# the scheduled task does not inherit the caller's environment: the phases come from a file when it exists (for example 'run,run')
$phases = if (Test-Path C:\Users\privacy\kvn-idle-phases.txt) { (Get-Content C:\Users\privacy\kvn-idle-phases.txt -Raw).Trim() -split ',' } else { @('45', '135', '225', '315') }
$n = 0
foreach ($phase in $phases) {
  $n++; $env:KVN_SHOT_IDLE_PHASE = "$phase"
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\p$n", "--theme", "dark" -PassThru
  if (-not $p.WaitForExit(100000)) { $p.Kill(); "timeout $phase" | Add-Content $log }
  "run $n phase $phase exit=$($p.ExitCode) files=$((Get-ChildItem "$out\p$n" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
}
"IDLEDONE" | Add-Content $log
