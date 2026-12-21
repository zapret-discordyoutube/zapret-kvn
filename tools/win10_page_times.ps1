# How fast every page of the app opens (owner 2026-12-21): the built app opens each section and tab twice and writes the window's own times (build, first frame) to pages.log; one run cold, one run after the warm-up of PageCache.
# tools/win10_admin_ps1.sh tools/win10_page_times.ps1 'C:\Users\privacy\kvn-page-times\log.txt' PAGESDONE 600
$out = "C:\Users\privacy\kvn-page-times"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_SHOT_PAGES = "1"; $env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($mode in 'cold', 'warm') {
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
  $env:KVN_SHOT_PAGES_WARM = $(if ($mode -eq 'warm') { '1' } else { '0' })
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$mode", "--theme", "dark" -PassThru
  if (-not $p.WaitForExit(300000)) { $p.Kill(); "timeout $mode" | Add-Content $log }
  "== $mode" | Add-Content $log
  if (Test-Path "$out\$mode\pages.log") { Get-Content "$out\$mode\pages.log" | Add-Content $log }
}
"PAGESDONE" | Add-Content $log
