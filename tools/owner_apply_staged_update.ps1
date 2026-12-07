# Restart the owner's running ZapretKVN into the update it already downloaded and verified (journal phase "staged", apply_at empty), the way a Windows shutdown and a login start do:
# WM_QUERYENDSESSION + WM_ENDSESSION to its window (the app puts the system proxy back and writes its settings, SessionEndHook), then the launcher with --apply-update --tray (waits for the
# old process, swaps app\ for update\stage, starts the new app hidden in the tray; AutoConnect reconnects), then the old process is ended. Used 2026-12-07 for the restore-freeze test, which
# needs the 0.9.28 stall lines. Run as administrator (the app is elevated: a window message from a lower level is dropped). Output is the new process version.
$p = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { "no ZapretKVN running"; exit }
$root = Split-Path (Split-Path $p.Path); "old $($p.Id) $($p.MainModule.FileVersionInfo.FileVersion) root-ok $(Test-Path (Join-Path $root 'ZapretKVN.exe'))"
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class E {
  delegate bool Cb(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(Cb cb, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  public static List<IntPtr> Of(uint pid) { var r = new List<IntPtr>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid) r.Add(h); return true; }, IntPtr.Zero); return r; }
}
'@
$wins = [E]::Of([uint32]$p.Id); "windows $($wins.Count)"
foreach ($h in $wins) { $r = [IntPtr]::Zero; [void][E]::SendMessageTimeout($h, 0x11, [IntPtr]::Zero, [IntPtr]::Zero, 2, 5000, [ref]$r) }
foreach ($h in $wins) { $r = [IntPtr]::Zero; [void][E]::SendMessageTimeout($h, 0x16, [IntPtr]1, [IntPtr]::Zero, 2, 10000, [ref]$r) }
"session end sent"
Start-Process -FilePath (Join-Path $root 'ZapretKVN.exe') -ArgumentList '--apply-update','--tray' -WorkingDirectory $root
Start-Sleep -Seconds 2
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
$until = (Get-Date).AddSeconds(90)
do { Start-Sleep -Seconds 3; $n = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $p.Id } | Select-Object -First 1 } while (-not $n -and (Get-Date) -lt $until)
if ($n) { Start-Sleep -Seconds 5; "new $($n.Id) $($n.MainModule.FileVersionInfo.FileVersion)" } else { "no new process after 90 s" }
Get-Content (Join-Path $root 'update\journal.json') -ErrorAction SilentlyContinue | Select-String phase,version
