# CPU of the open dashboard with the calm loop forced on (KVN_SHOT_IDLE_PHASE=run: the VM has no graphics card): the whole process and its busiest threads over a minute, after a warm-up. Elevated via tools/win10_admin_ps1.sh.
param([string]$Label = "run", [int]$Seconds = 60)
$log = "C:\Users\privacy\kvn-idle-cpu.txt"; "" | Set-Content $log
function Say($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Say "exe $($exe.LastWriteTime) $Label"
$data = "C:\Users\privacy\kvn-idle-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; New-Item -ItemType Directory $data | Out-Null
'{"TourDone": true, "AutoConnect": false}' | Set-Content "$data\settings.json"
$env:KVN_DATA = $data; $env:KVN_SHOT_IDLE_PHASE = "run"
$p = Start-Process $exe.FullName -PassThru
Start-Sleep 25
foreach ($round in 1..2) {
  $p.Refresh(); $t1 = @{}; foreach ($t in $p.Threads) { $t1[$t.Id] = $t.TotalProcessorTime.TotalMilliseconds }; $c1 = $p.TotalProcessorTime.TotalMilliseconds
  Start-Sleep $Seconds
  $p.Refresh(); $c2 = $p.TotalProcessorTime.TotalMilliseconds
  $rows = foreach ($t in $p.Threads) { $a = $t1[$t.Id]; if ($a -eq $null) { $a = 0 }; [pscustomobject]@{ Id = $t.Id; Pct = [math]::Round(($t.TotalProcessorTime.TotalMilliseconds - $a) / 10 / $Seconds, 1); Prio = $t.CurrentPriority } }
  Say ("round {0}: process {1:N1} % of a core" -f $round, (($c2 - $c1) / 10 / $Seconds))
  $rows | Sort-Object Pct -Descending | Select-Object -First 5 | ForEach-Object { Say ("  thread {0} prio {1}: {2} %" -f $_.Id, $_.Prio, $_.Pct) }
}
$p.Kill(); Start-Sleep 1
$perf = Get-Content "$data\logs\app.log" -Encoding UTF8 -ErrorAction SilentlyContinue | Select-String -Pattern 'perf     (процессор|потоки)|Отрисовка:' | Select-Object -Last 5
$perf | ForEach-Object { Say $_.Line.Substring(11, [Math]::Min(200, $_.Line.Length - 11)) }
Say "IDLECPUDONE"
