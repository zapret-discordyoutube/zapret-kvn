# The real app with the real WebView2 and the shipped Monaco: opens Routing > Config, waits for the editor to report, then the Bypass page. Elevated (tools/win10_admin_ps1.sh).
$out = "C:\Users\privacy\kvn-editor-check.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
L "exe: $exe; monaco files: $((Get-ChildItem (Join-Path (Split-Path $exe) 'monaco') -ErrorAction SilentlyContinue | Measure-Object).Count)"
$log = "C:\Users\privacy\kvn-editor-trace.txt"; Remove-Item $log -ErrorAction SilentlyContinue
$data = "C:\Users\privacy\kvn-editor-data"; Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $data | Out-Null
$env:KVN_DATA = $data; $env:KVN_START_PAGE = "routing/config"; $env:KVN_EDITOR_LOG = $log; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"
$p = Start-Process $exe -PassThru; Start-Sleep 25
L "app alive: $(-not $p.HasExited)"; L "WebView2 processes: $((Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Measure-Object).Count)"
if (Test-Path $log) { Get-Content $log | ForEach-Object { L "trace: $_" } } else { L "no trace file: the editor never reported" }
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2
L "EDITORCHECKDONE"
