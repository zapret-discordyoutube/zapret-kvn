# How long the real server page takes to open and react with many servers (one process per count). Usage: tools/win10_admin_ps1.sh tools/win10_biglist.ps1 'C:\Users\privacy\kvn-biglist\log.txt' BIGDONE 400
$root = "C:\Users\privacy\kvn-biglist"; Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue; New-Item -ItemType Directory $root | Out-Null; $log = "$root\log.txt"
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
# $env:KVN_ROW_VARIANTS = "C:\Users\privacy\kvn-next\tools\rowvariants"   # runtime-loaded variants cannot carry compiled bindings: measure the shipped template only
$env:KVN_BIGLIST_NAMES = "C:\Users\privacy\kvn-next\tests\Kvn.Tests\corpus\server-naming.golden.json"
foreach ($n in 20, 2000) {
  $env:KVN_BIGLIST = "$n"; $out = "$root\n$n"
  $p = Start-Process $exe.FullName -ArgumentList "--shot", $out, "--theme", "dark" -PassThru
  if (-not $p.WaitForExit(240000)) { $p.Kill(); "timeout $n" | Add-Content $log }
  if (Test-Path "$out\biglist.log") { Get-Content "$out\biglist.log" | Add-Content $log } else { "no result for $n" | Add-Content $log }
}
"BIGDONE" | Add-Content $log
