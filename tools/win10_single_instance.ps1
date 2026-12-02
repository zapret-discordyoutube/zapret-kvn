# Proof of «one copy per installation»: the packaged app is started twice from the same folder; the second start must end by itself and the first must stay and be told to show its window (a journal line). Then the
# first copy is killed the way Task Manager does and a new start must come up as the one copy.
$out = "C:\Users\privacy\kvn-single-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$root = "C:\Users\privacy\kvn-single"; Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue; New-Item -ItemType Directory $root | Out-Null
Copy-Item "C:\Users\privacy\kvn-next\dist\stage\*" $root -Recurse
$exe = "$root\app\ZapretKVN.exe"
function Mine { @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -eq $exe }) }
$p1 = Start-Process $exe -WorkingDirectory "$root\app" -PassThru; Start-Sleep 14
L "first start: copies running = $((Mine).Count)"
$p2 = Start-Process $exe -WorkingDirectory "$root\app" -PassThru; Start-Sleep 8
L "after the second start: copies running = $((Mine).Count); first alive = $(-not $p1.HasExited); second ended = $($p2.HasExited)"
$log = Get-ChildItem "$root\data\logs\app.log" -ErrorAction SilentlyContinue
if ($log) { $hit = Select-String -Path $log.FullName -Pattern 'Повторный запуск' | Select-Object -Last 1; L ("journal: " + $(if ($hit) { $hit.Line.Substring(0, [Math]::Min(150, $hit.Line.Length)) } else { 'no line about a second start' })) } else { L "no journal at $root\data\logs" }
# a tray start while the first runs stays silent and ends too
$p3 = Start-Process $exe -ArgumentList '--tray' -WorkingDirectory "$root\app" -PassThru; Start-Sleep 6
L "a --tray start: ended = $($p3.HasExited); copies = $((Mine).Count)"
# Task Manager «End task»: the first copy is killed, the next start must be the one copy
Stop-Process -Id $p1.Id -Force; Start-Sleep 3
L "after the kill: copies = $((Mine).Count)"
$p4 = Start-Process $exe -WorkingDirectory "$root\app" -PassThru; Start-Sleep 14
L "start after the kill: copies = $((Mine).Count); alive = $(-not $p4.HasExited)"
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
L "SINGLEDONE"
