# Startup, memory and size of the shipped Python app (v0.8.140 portable) against the new C# app (Dev build), same machine, clean data, elevated.
# Time to the first visible main window, then 10 s of idle: working set and CPU time summed over the whole process tree.
param([int]$Runs = 5)
$out = "C:\Users\privacy\kvn-startup-bench.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$base = "C:\Users\privacy\kvn-bench"
Get-Process ZapretKVN, python, pythonw -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
if (-not (Test-Path "$base\py\ZapretKVN.exe")) { Remove-Item "$base\py" -Recurse -Force -ErrorAction SilentlyContinue; Expand-Archive "$base\py.zip" "$base\py" -Force; $inner = Get-ChildItem "$base\py" -Directory | Where-Object { Test-Path "$($_.FullName)\ZapretKVN.exe" } | Select-Object -First 1; if ($inner) { Move-Item "$($inner.FullName)\*" "$base\py" -Force } }
function Tree($rootPid) {
  $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId; $ids = @($rootPid); $grew = $true
  while ($grew) { $grew = $false; foreach ($p in $all) { if ($ids -contains $p.ParentProcessId -and -not ($ids -contains $p.ProcessId)) { $ids += $p.ProcessId; $grew = $true } } }
  $ids
}
function Measure-App($name, $exe, $workdir, $vars) {
  $rows = @()
  for ($i = 1; $i -le $Runs; $i++) {
    foreach ($k in $vars.Keys) { Set-Item "env:$k" $vars[$k] }
    $sw = [Diagnostics.Stopwatch]::StartNew(); $p = Start-Process $exe -WorkingDirectory $workdir -PassThru
    $ready = $null
    while ($sw.Elapsed.TotalSeconds -lt 60) {
      $ids = Tree $p.Id; $w = @(Get-Process -Id $ids -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle.Length -gt 0 })
      if ($w.Count -gt 0) { $ready = $sw.ElapsedMilliseconds; break }; Start-Sleep -Milliseconds 25
    }
    Start-Sleep -Seconds 10
    $ids = Tree $p.Id; $procs = @(Get-Process -Id $ids -ErrorAction SilentlyContinue)
    $ws = [int](($procs | Measure-Object WorkingSet64 -Sum).Sum / 1MB)
    $cpu = [math]::Round(($procs | ForEach-Object { $_.TotalProcessorTime.TotalSeconds } | Measure-Object -Sum).Sum, 1)
    $rows += [pscustomobject]@{ Run = $i; ReadyMs = $ready; MB = $ws; Procs = $procs.Count; CpuSec = $cpu }
    L "$name run ${i}: window at $ready ms; after 10 s idle: $ws MB in $($procs.Count) process(es), CPU $cpu s"
    Get-Process -Id $ids -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 3
  }
  $ms = ($rows.ReadyMs | Sort-Object); L ("$name MEDIAN: window $($ms[[int]($ms.Count/2)]) ms; memory $((($rows.MB | Sort-Object)[[int]($rows.Count/2)])) MB; CPU $((($rows.CpuSec | Sort-Object)[[int]($rows.Count/2)])) s; processes $($rows[0].Procs)")
}
function Size($dir) { $f = Get-ChildItem $dir -Recurse -File; "{0} files, {1} MB" -f $f.Count, [int](($f | Measure-Object Length -Sum).Sum / 1MB) }
try {
  $newRoot = "C:\Users\privacy\kvn-upd-e2e\root"
  if (-not (Test-Path "$newRoot\app\ZapretKVN.exe")) { $zip = Get-ChildItem "C:\Users\privacy\kvn-releases\0.9.0-dev2\*portable*.zip" | Select-Object -First 1; Remove-Item $newRoot -Recurse -Force -ErrorAction SilentlyContinue; Expand-Archive $zip.FullName $newRoot -Force }
  L "size on disk: Python v0.8.140 = $(Size "$base\py"); new app = $(Size $newRoot)"
  $dataNew = "$base\data-new"; Remove-Item $dataNew -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $dataNew | Out-Null
  Measure-App "PYTHON v0.8.140" "$base\py\ZapretKVN.exe" "$base\py" @{}
  Measure-App "NEW C# Dev" "$newRoot\app\ZapretKVN.exe" "$newRoot\app" @{ KVN_DATA = $dataNew }
  Measure-App "PYTHON v0.8.140 (second pass)" "$base\py\ZapretKVN.exe" "$base\py" @{}
  Measure-App "NEW C# Dev (second pass)" "$newRoot\app\ZapretKVN.exe" "$newRoot\app" @{ KVN_DATA = $dataNew }
} catch { L ("FAILED: " + $_.Exception.GetType().Name + " " + $_.Exception.Message + " at " + ($_.InvocationInfo.PositionMessage -replace "\s+", " ")) }
L "STARTUPBENCHDONE"
