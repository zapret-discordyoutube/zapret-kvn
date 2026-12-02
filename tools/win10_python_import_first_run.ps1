# Proof of the AUTOMATIC import on the first start of the new app (owner 2026-12-02), on REAL old data: the REAL exe, a fresh empty data folder, the REAL state.enc files of the Python app that lie on win10 (copies are made; the originals are hashed before and after: they must stay as they are).
# Run: tools/win10_build_and_run.sh tools/win10_python_import_first_run.ps1 'C:\Users\privacy\kvn-pyimport\log.txt' PYIMPORTDONE 400
# Nothing secret is printed: counts, hashes, file names of our own test folders. Four first starts: a readable old install with subscriptions (must import by itself and refresh them), one with servers, a state protected by a data password (must NOT import: the banner is offered), a library that already has servers (must not be touched).
$out = "C:\Users\privacy\kvn-pyimport"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log; function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log -Encoding UTF8 }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$real = @("C:\Users\privacy\zk-ui-diag\data\state.enc", "C:\Users\privacy\kvn-bench\py\data\state.enc", "C:\Users\privacy\Downloads\ZapretKVN\data\state.enc")
function Counts($p) { try { $j = Get-Content $p -Raw -Encoding UTF8 | ConvertFrom-Json; "nodes=$(@($j.nodes).Count) subscriptions=$(@($j.subscriptions).Count) favourites=$(@($j.nodes | Where-Object { $_.is_favorite }).Count)" } catch { "unreadable: $($_.Exception.Message.Substring(0, 40))" } }
foreach ($r in $real) { L "real old state $(Split-Path (Split-Path $r) -Leaf)\...: $(if (Test-Path $r) { (Get-Item $r).Length.ToString() + ' bytes, ' + (Get-FileHash $r).Hash.Substring(0,12) + ', ' + (Counts $r) } else { 'missing' })" }
function Run($name, $oldState, $preload) {
  $old = "$out\$name-old\data"; New-Item -ItemType Directory $old | Out-Null; $data = "$out\$name-new"; New-Item -ItemType Directory $data | Out-Null
  Copy-Item $oldState "$old\state.enc"; (Get-Item "$old\state.enc").LastWriteTime = Get-Date   # the newest copy: the one the app takes first
  $before = (Get-FileHash "$old\state.enc").Hash
  $settings = '{"TourDone":true,"WinX":60,"WinY":40,"WinW":1200,"WinH":760}'; $settings | Set-Content "$data\settings.json" -Encoding UTF8
  (@{ data = $old } | ConvertTo-Json) | Set-Content "$data\import-from-python.json" -Encoding UTF8
  if ($preload) { Copy-Item $preload "$data\state.dat" }
  $env:KVN_DATA = $data; $p = Start-Process $exe -PassThru; Start-Sleep -Seconds 40
  $lines = Get-Content "$data\logs\app.log" -ErrorAction SilentlyContinue | Select-String "перенос|подписк|subs" | ForEach-Object { $_.Line.Substring(0, [Math]::Min(260, $_.Line.Length)) }
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2; Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
  L "[$name] app log lines about the transfer: $(@($lines).Count)"; foreach ($l in $lines) { L "[$name]   $l" }
  L "[$name] new data: state.dat $(if (Test-Path "$data\state.dat") { (Get-Item "$data\state.dat").Length.ToString() + ' bytes' } else { 'none' }); settings.json has PythonImportDismissed=$((Get-Content "$data\settings.json" -Raw) -match '"PythonImportDismissed":\s*true')"
  L "[$name] old state untouched: $((Get-FileHash "$old\state.enc").Hash -eq $before)"
}
# 1. a readable real old install, empty new library
Run "readable" $real[0] $null
Run "readable2" $real[1] $null
# 2. the real state protected by a data password (made by the real cipher)
Run "protected" "C:\Users\privacy\kvn-next\tests\Kvn.Tests\corpus\python-state.xfenc1.real.txt" $null
# 3. a library that already has servers: nothing is imported, nothing is touched (the banner stays as it was)
Run "nonempty" $real[2] "$out\readable2-new\state.dat"
"PYIMPORTDONE" | Add-Content $log
