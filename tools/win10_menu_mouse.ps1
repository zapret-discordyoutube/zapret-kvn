# Proof with REAL mouse input (SendInput-style events in the interactive session, run through tools/win10_admin_ps1.sh):
# 1) drag the right edge of the side menu 80 px -> the saved width follows and the menu really is wider; 2) click the hamburger -> the menu closes and the closed state is saved;
# 3) restart the app -> the menu comes back closed; 4) click the hamburger again -> open, and a restart brings it back open with the dragged width.
$log = "C:\Users\privacy\kvn-menu-log.txt"; Remove-Item $log -ErrorAction SilentlyContinue
function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log -Encoding UTF8 }
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class M {
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out P p);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(P p);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref P p);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  public static IntPtr Find(int pid) { IntPtr best = IntPtr.Zero; long area = 0; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var sb = new System.Text.StringBuilder(256); GetWindowText(h, sb, 256); R r; GetWindowRect(h, out r); long a = (long)(r.Rt - r.L) * (r.B - r.T); if (sb.Length > 0 && a > area) { area = a; best = h; } } return true; }, IntPtr.Zero); return best; } }
"@
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-menu-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; New-Item -ItemType Directory $data | Out-Null
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
'{"WinX":60,"WinY":40,"WinW":1300,"WinH":780,"NavPaneOpen":true,"NavPaneWidth":248,"CloseToTray":false,"TourDone":true}' | Set-Content "$data\settings.json" -Encoding UTF8
function Cfg() { $j = Get-Content "$data\settings.json" -Raw | ConvertFrom-Json; "NavOpen=$($j.NavPaneOpen) NavW=$($j.NavPaneWidth)" }
function Start-App() { $p = Start-Process $exe -PassThru; for ($i = 0; $i -lt 40 -and [M]::Find($p.Id) -eq [IntPtr]::Zero -and -not $p.HasExited; $i++) { Start-Sleep -Milliseconds 500 }; Start-Sleep -Seconds 4; $p }
function Applied() { $f = "$data\logs\app.log"; if (Test-Path $f) { (Get-Content $f -Encoding UTF8 | Select-String -Pattern "Меню: " | Select-Object -Last 1).Line -replace "^.*Меню: ", "" } else { "(no journal)" } }
function Origin($p) { $pt = New-Object M+P; [M]::ClientToScreen([M]::Find($p.Id), [ref]$pt) | Out-Null; $pt }
function CursorInfo() { $c = New-Object M+P; [M]::GetCursorPos([ref]$c) | Out-Null; $under = [M]::GetAncestor([M]::WindowFromPoint($c), 2); $fg = [M]::GetForegroundWindow(); "cursor $($c.X),$($c.Y) window-under=$under foreground=$fg" }
function Click($x, $y) { [M]::SetCursorPos($x, $y) | Out-Null; Start-Sleep -Milliseconds 250; [M]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 120; [M]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 700 }
$p = Start-App; [M]::SetForegroundWindow([M]::Find($p.Id)) | Out-Null; Start-Sleep -Milliseconds 500; $o = Origin $p
L "1 opened: applied at start: $(Applied); settings $(Cfg)   (client origin $($o.X),$($o.Y))"
# drag the right edge of the open menu (client x = pane width, y below the title bar)
$gx = $o.X + 248 - 2; $gy = $o.Y + 400; [M]::SetCursorPos($gx, $gy) | Out-Null; Start-Sleep -Milliseconds 300; L "  before the drag: $(CursorInfo); app window $([M]::Find($p.Id))"
[M]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
foreach ($d in 10, 25, 40, 55, 70, 80) { [M]::SetCursorPos($gx + $d, $gy) | Out-Null; Start-Sleep -Milliseconds 80 }
[M]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 1500
L "2 after dragging the edge by 80 px: applied: $(Applied); settings $(Cfg)"
Click ($o.X + 24) ($o.Y + 72); L "3 after clicking the hamburger: applied: $(Applied); settings $(Cfg)"
$p.Kill(); $p.WaitForExit(); Start-Sleep -Seconds 2
$p = Start-App; [M]::SetForegroundWindow([M]::Find($p.Id)) | Out-Null; $o = Origin $p; L "4 restarted: applied: $(Applied) (closed menu expected); settings $(Cfg)"
Click ($o.X + 24) ($o.Y + 72); L "5 hamburger again: applied: $(Applied) (open and as wide as dragged expected); settings $(Cfg)"
$p.Kill(); $p.WaitForExit(); Start-Sleep -Seconds 2
$p = Start-App; L "6 restarted again: applied: $(Applied); settings $(Cfg)"; $p.Kill(); $p.WaitForExit()
L "MENUDONE"
