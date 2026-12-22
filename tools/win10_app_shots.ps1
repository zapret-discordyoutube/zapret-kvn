# -App: the program of a PACKAGE (dist\stage\app\ZapretKVN.exe). Only a published build is trimmed, so before a release the pictures are taken from the package: a type the trimmer cut shows as an empty list, with no error (docs/design/package-size.md).
param([string]$App = '')
$exe = if ($App) { Get-Item $App } else { Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1 }
$out = "C:\Users\privacy\kvn-shots-real"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$env:KVN_SHOT_VIA = "1"; $env:KVN_SHOT_NOTES = "C:\Users\privacy\kvn-next\docs\release\dev5-notes.md"   # a REAL release note, drawn on the Updates page
$env:KVN_SHOT_DATA = "C:\Users\privacy\kvn-run-data"; if (-not $App) { $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret" }   # a package runs on its own cores and Zapret bundle
foreach ($theme in "light","dark") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot","$out\$theme","--theme",$theme -PassThru
  if (-not $p.WaitForExit(420000)) { $p.Kill(); "timeout $theme" | Add-Content "$out\log.txt" }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content "$out\log.txt"
}
Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' } | ForEach-Object { "LEFTOVER $($_.ProcessName)" | Add-Content "$out\log.txt" }
if ($App) { Get-ChildItem (Split-Path $App) -Filter crash*.txt | ForEach-Object { "CRASH FILE $($_.FullName)"; Get-Content $_.FullName -TotalCount 12 } | Add-Content "$out\log.txt" }
elseif (Test-Path C:\Users\privacy\kvn-next\app\winui\bin) { Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter crash.txt | ForEach-Object { "CRASH FILE $($_.FullName)" | Add-Content "$out\log.txt" } }
"SHOTDONE" | Add-Content "$out\log.txt"
