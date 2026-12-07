# Restore-freeze test on the OWNER's PC (owner 2026-12-07: 'test while I am away'), sent through the panel PC line (pc.pull op=sh, away:true) and run detached.
# Minimises the running ZapretKVN window (and later hides it, like the tray) for the given minutes, brings it back the way Windows does for a taskbar click, and writes the times to
# %TEMP%\kvn-restore-test.log. Run it as administrator (pc.pull admin:true): the app is elevated, and window messages from a lower level are dropped. The app's own journal then holds the stall lines of each restore, with the Windows modules the window thread was in (0.9.28 ThreadSampler).
param([string]$Plan = "min:30,hide:30,min:60")
$log = Join-Path $env:TEMP "kvn-restore-test.log"; "" | Set-Content $log
function L($m) { "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff') $m" | Add-Content $log }
try { Add-Type -ErrorAction Stop -TypeDefinition '
using System; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  delegate bool Cb(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(Cb cb, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
  public static IntPtr Find(uint pid) { IntPtr found = IntPtr.Zero; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); var c = new System.Text.StringBuilder(256); GetClassName(h, c, 256); if (p == pid && c.ToString() == "WinUIDesktopWin32WindowClass") { found = h; return false; } return true; }, IntPtr.Zero); return found; }
  public static double Answer(IntPtr h) { var sw = System.Diagnostics.Stopwatch.StartNew(); IntPtr r; SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0, 30000, out r); return sw.Elapsed.TotalMilliseconds; }
}
' } catch { L "Add-Type failed: $($_.Exception.Message)"; L "RESTOREDONE"; exit }   # Add-Type treats warnings as errors (a static Main() is one)
# the main window is found by its WinUI class, not by MainWindowHandle: that is 0 while the window is hidden in the tray, which is where the app usually sits (login start with --tray)
$p = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Select-Object -First 1
$h = if ($p) { [W]::Find([uint32]$p.Id) } else { [IntPtr]::Zero }
if (-not $h -or $h -eq [IntPtr]::Zero) { L "no ZapretKVN window"; L "RESTOREDONE"; exit }
L "process $($p.Id) version $($p.MainModule.FileVersionInfo.FileVersion) window $h plan $Plan"
foreach ($step in $Plan.Split(',')) {
  $kind, $min = $step.Split(':'); $min = [double]$min
  if ($kind -eq 'hide') { [void][W]::ShowWindow($h, 0) } else { [void][W]::ShowWindow($h, 6) }   # SW_HIDE (as the tray does) / SW_MINIMIZE
  L "$kind for $min min (visible=$([W]::IsWindowVisible($h)) iconic=$([W]::IsIconic($h)))"
  Start-Sleep -Seconds ([int]($min * 60))
  $sw = [Diagnostics.Stopwatch]::StartNew()
  if ($kind -eq 'hide') { [void][W]::ShowWindow($h, 5) } else { [void][W]::ShowWindow($h, 9) }   # SW_SHOW / SW_RESTORE
  [void][W]::SetForegroundWindow($h); $shown = $sw.Elapsed.TotalMilliseconds
  $first = [W]::Answer($h); Start-Sleep -Milliseconds 300; $second = [W]::Answer($h)
  L "back after $min min: ShowWindow returned at $([int]$shown) ms, window answered a message after $([int]$first) ms (again $([int]$second) ms)"
  Start-Sleep -Seconds 20
}
L "RESTOREDONE"
