# Two packages of the app on the same machine and the same data: size on disk, time to the first window, memory and processor time after 10 s idle. The runs alternate (A B A B …), so a busy host slows both alike.
# Usage: KVN_PS_ARGS="-A 1.0.4 -B 1.0.5-dev1 -Runs 6" tools/win10_admin_ps1.sh tools/win10_startup_bench.ps1 'C:\Users\privacy\kvn-startup-bench.txt' STARTUPBENCHDONE 600
param([string]$A = '1.0.4', [string]$B = '1.0.5-dev1', [int]$Runs = 6)
$out = "C:\Users\privacy\kvn-startup-bench.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$base = "C:\Users\privacy\kvn-bench"; $rel = "C:\Users\privacy\kvn-releases"
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class BW { delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  public static bool Has(int pid) { bool found = false; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var sb = new System.Text.StringBuilder(64); GetWindowText(h, sb, 64); if (sb.Length > 0) found = true; } return !found; }, IntPtr.Zero); return found; } }
"@
function Median($v) { $s = @($v | Sort-Object); $s[[int][math]::Floor($s.Count / 2)] }
$rows = @{ $A = @(); $B = @() }
try {
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
  foreach ($v in $A, $B) {
    Remove-Item "$base\$v" -Recurse -Force -ErrorAction SilentlyContinue; Expand-Archive "$rel\$v\ZapretKVN-$v-portable-win-x64.zip" "$base\$v" -Force
    $f = Get-ChildItem "$base\$v" -Recurse -File; L ("{0}: {1} files, {2:N1} MB on disk" -f $v, $f.Count, (($f | Measure-Object Length -Sum).Sum / 1MB))
  }
  for ($i = 0; $i -le $Runs; $i++) {   # run 0 warms the disk cache and is not counted
    foreach ($v in $A, $B) {
      $data = "$base\data-$v"; Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
      '{"CloseToTray":false,"Tun":false,"AutoConnect":false,"TourDone":true}' | Set-Content "$data\settings.json" -Encoding UTF8; $env:KVN_DATA = $data
      $sw = [Diagnostics.Stopwatch]::StartNew(); $p = Start-Process "$base\$v\app\ZapretKVN.exe" -WorkingDirectory "$base\$v\app" -PassThru
      while (-not [BW]::Has($p.Id) -and $sw.Elapsed.TotalSeconds -lt 60 -and -not $p.HasExited) { Start-Sleep -Milliseconds 15 }
      $ms = $sw.ElapsedMilliseconds; Start-Sleep -Seconds 10; $p.Refresh()
      $r = [pscustomobject]@{ Ms = $ms; WS = [int]($p.WorkingSet64 / 1MB); Private = [int]($p.PrivateMemorySize64 / 1MB); Cpu = [math]::Round($p.TotalProcessorTime.TotalSeconds, 1) }
      L "run $i $v window $($r.Ms) ms, working set $($r.WS) MB, private $($r.Private) MB, CPU $($r.Cpu) s$(if ($i -eq 0) { ' (warm-up)' })"; if ($i -gt 0) { $rows[$v] += $r }
      Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2
    }
  }
  foreach ($v in $A, $B) { L ("MEDIAN {0}: window {1} ms, working set {2} MB, private {3} MB, CPU {4} s" -f $v, (Median $rows[$v].Ms), (Median $rows[$v].WS), (Median $rows[$v].Private), (Median $rows[$v].Cpu)) }
} catch { L ("FAILED: " + $_.Exception.Message + " at " + ($_.InvocationInfo.PositionMessage -replace "\s+", " ")) }
L "STARTUPBENCHDONE"
