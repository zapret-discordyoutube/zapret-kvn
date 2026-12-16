# The REAL app at start removes the old (Python) app's download folders beyond the newest 10 (owner 2026-12-17). Folder names are the real 0.8 releases.
$root = "C:\Users\privacy\kvn-next"; $out = "C:\Users\privacy\kvn-store-prune-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$exe = (Get-ChildItem "$root\app\winui\bin" -Recurse -Filter ZapretKVN.exe | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-run-data5"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"AutoConnect":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$stores = "$data\runtime\app_update"; foreach ($v in 120..146) { $d = New-Item -ItemType Directory -Force "$stores\store-0.8.$v\files"; [IO.File]::WriteAllBytes("$d\piece.bin", (New-Object byte[] (1MB))) }; '{}' | Set-Content "$stores\hashes.json"
L "before: $(@(Get-ChildItem $stores -Directory).Count) store folders"
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core-min"
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 15
L "after start: $(@(Get-ChildItem $stores -Directory).Count) store folders: $((Get-ChildItem $stores -Directory | ForEach-Object Name | Sort-Object { [version]($_ -replace 'store-','') }) -join ' ')"
L "hashes.json kept: $(Test-Path "$stores\hashes.json")"
Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String 'старые папки обновлений' | ForEach-Object { L ("log: " + $_.Line) }
$null = $p.CloseMainWindow(); if (-not $p.WaitForExit(30000)) { $p.Kill() }
"PRUNEDONE" | Add-Content $out
