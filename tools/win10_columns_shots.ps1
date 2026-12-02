# The server table with the columns the person chose (a narrower Protocol, and Port, Transport, SNI shown), drawn inside the app (window capture is blank on this VM).
$out = "C:\Users\privacy\kvn-cols-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"
$data = "C:\Users\privacy\kvn-run-data-cols"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item "C:\Users\privacy\kvn-run-data" $data -Recurse
$cfg = Get-ChildItem $data -Recurse -Filter settings.json | Select-Object -First 1
if ($cfg) {
  $j = Get-Content $cfg.FullName -Raw | ConvertFrom-Json
  $cols = '{"proto":{"w":96,"v":true},"port":{"w":70,"v":true},"transport":{"w":100,"v":true},"sni":{"w":190,"v":true},"address":{"w":150,"v":false}}'
  if ($j.PSObject.Properties.Name -contains 'ServerColumns') { $j.ServerColumns = $cols } else { $j | Add-Member -NotePropertyName ServerColumns -NotePropertyValue $cols }
  $j | ConvertTo-Json -Depth 20 | Set-Content $cfg.FullName -Encoding UTF8; "settings patched: $($cfg.FullName)" | Add-Content $log
} else {
  $cols = '{"proto":{"w":96,"v":true},"port":{"w":70,"v":true},"transport":{"w":100,"v":true},"sni":{"w":190,"v":true},"address":{"w":150,"v":false}}'
  @{ ServerColumns = $cols } | ConvertTo-Json | Set-Content "$data\settings.json" -Encoding UTF8; "settings.json created with the columns" | Add-Content $log
}
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$env:KVN_COLS_DEBUG = "$out\debug.txt"; $env:KVN_SHOT_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
foreach ($theme in "dark","light") {
  $p = Start-Process $exe.FullName -ArgumentList "--shot", "$out\$theme", "--theme", $theme -PassThru
  if (-not $p.WaitForExit(120000)) { $p.Kill(); "timeout $theme" | Add-Content $log }
  "$theme exit=$($p.ExitCode) files=$((Get-ChildItem "$out\$theme" -Filter *.png -ErrorAction SilentlyContinue).Count)" | Add-Content $log
}
if (Test-Path "$out\debug.txt") { Get-Content "$out\debug.txt" | Select-Object -First 12 | Add-Content $log }
"COLSDONE" | Add-Content $log
