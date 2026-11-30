# Proof that the window comes back where it was left (run through tools/win10_admin_ps1.sh: WinUI needs the interactive session):
# 1) a settings file with a saved place -> the real app opens exactly there; 2) the window is moved and resized by Win32 -> the settings file follows; 3) maximized -> saved as maximized, the normal place is kept; 4) restart -> comes back maximized.
$log = "C:\Users\privacy\kvn-winmem-log.txt"; Remove-Item $log -ErrorAction SilentlyContinue
function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log }
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W { [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  /// The biggest visible top-level window with a title of the process (WinUI keeps its own window class, Process.MainWindowHandle misses it).
  public static IntPtr Find(int pid) { IntPtr best = IntPtr.Zero; long area = 0; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var sb = new System.Text.StringBuilder(256); GetWindowText(h, sb, 256); R r; GetWindowRect(h, out r); long a = (long)(r.Rt - r.L) * (r.B - r.T); if (sb.Length > 0 && a > area) { area = a; best = h; } } return true; }, IntPtr.Zero); return best; } }
"@
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-winmem-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; New-Item -ItemType Directory $data | Out-Null
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
'{"WinX":120,"WinY":90,"WinW":1100,"WinH":760,"WinMaximized":false,"NavPaneOpen":true,"NavPaneWidth":300,"CloseToTray":false,"TourDone":true}' | Set-Content "$data\settings.json" -Encoding UTF8
function Hwnd($p) { [W]::Find($p.Id) }
function Rect($p) { $r = New-Object W+R; [W]::GetWindowRect((Hwnd $p), [ref]$r) | Out-Null; "{0},{1} {2}x{3}" -f $r.L, $r.T, ($r.Rt - $r.L), ($r.B - $r.T) }
function Cfg() { $j = Get-Content "$data\settings.json" -Raw | ConvertFrom-Json; "WinX=$($j.WinX) WinY=$($j.WinY) WinW=$($j.WinW) WinH=$($j.WinH) Max=$($j.WinMaximized) NavOpen=$($j.NavPaneOpen) NavW=$($j.NavPaneWidth)" }
function Start-App() { $p = Start-Process $exe -PassThru; for ($i = 0; $i -lt 40 -and (Hwnd $p) -eq [IntPtr]::Zero -and -not $p.HasExited; $i++) { Start-Sleep -Milliseconds 500 }; Start-Sleep -Seconds 3; if ($p.HasExited) { L "  (process exited with $($p.ExitCode))" }; $p }
$p = Start-App; L "1 opened at:   $(Rect $p)   (saved 120,90 1100x760)"
[W]::SetWindowPos((Hwnd $p), [IntPtr]::Zero, 220, 140, 1000, 700, 0x14) | Out-Null; Start-Sleep -Seconds 3; L "2 moved to:    $(Rect $p)"; L "  settings:    $(Cfg)"
[W]::ShowWindow((Hwnd $p), 3) | Out-Null; Start-Sleep -Seconds 3; L "3 maximized:   zoomed=$([W]::IsZoomed((Hwnd $p)))"; L "  settings:    $(Cfg)"
$p.Kill(); $p.WaitForExit(); Start-Sleep -Seconds 2
$p = Start-App; L "4 restarted:   zoomed=$([W]::IsZoomed((Hwnd $p))) rect $(Rect $p)"
[W]::ShowWindow((Hwnd $p), 9) | Out-Null; Start-Sleep -Seconds 2; L "5 restored:    $(Rect $p)   (should be the place of step 2)"
$p.Kill(); $p.WaitForExit()
L "WINMEMDONE"
