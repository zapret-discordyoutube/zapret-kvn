# Proof with a REAL right click (interactive session, run through tools/win10_admin_ps1.sh): the icon of the app stands in the panel of hidden icons, the panel is opened by its own arrow,
# the menu must not overlap the panel and every point of the menu must belong to the menu (owner 2026-12-22: the menu opened UNDER the panel).
# Run: sh tools/win10_admin_ps1.sh tools/win10_tray_overflow.ps1 'C:\Users\privacy\kvn-tray-overflow\log.txt' OVERFLOWDONE 180
# KVN_PS_ARGS='-App C:\Users\privacy\kvn-next\dist\stage\app\ZapretKVN.exe' checks the program of a package (only a published build is trimmed) or of an older release.
param([string]$App = '')
$out = "C:\Users\privacy\kvn-tray-overflow"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null; $log = "$out\log.txt"
function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log -Encoding UTF8 }
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W {
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(P p);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string t);
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint ms, out IntPtr res);
  // Explorer drops the icon of a program that was killed only when the pointer passes over it; hundreds of them (a test machine) make the panel as big as the screen. The same pointer messages, without the pointer
  public static void Sweep(IntPtr panel) { var bar = FindWindowEx(panel, IntPtr.Zero, "ToolbarWindow32", null); if (bar == IntPtr.Zero) return; R c; IntPtr x; for (int pass = 0; pass < 40; pass++) { GetClientRect(bar, out c); int before = c.Rt * c.B; for (int j = 8; j < c.B; j += 16) for (int i = 8; i < c.Rt; i += 16) SendMessageTimeout(bar, 0x200, IntPtr.Zero, new IntPtr((j << 16) | i), 2, 500, out x); GetClientRect(bar, out c); if (c.Rt * c.B == before && pass > 1) break; } }
  [StructLayout(LayoutKind.Sequential)] struct Id { public uint Size; public IntPtr Window; public uint Number; public Guid Item; }
  [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref Id id, out R r);
  // the arrow is the first visible plain button of the notification area (Windows 10); the managed UI Automation of PowerShell sees no names there
  public static IntPtr Arrow() { var n = FindWindowEx(FindWindow("Shell_TrayWnd", null), IntPtr.Zero, "TrayNotifyWnd", null); var b = IntPtr.Zero; while ((b = FindWindowEx(n, b, "Button", null)) != IntPtr.Zero) if (IsWindowVisible(b)) return b; return IntPtr.Zero; }
  // the shell itself says where the icon stands (app/tray/Tray.cs: the hidden window «Zapret KVN tray», icon 1); while the panel is closed it answers with the place of the arrow
  public static bool Icon(int pid, out R r) { r = new R(); var h = IntPtr.Zero; while ((h = FindWindowEx(IntPtr.Zero, h, null, "Zapret KVN tray")) != IntPtr.Zero) { uint p; GetWindowThreadProcessId(h, out p); if (p != pid) continue; var id = new Id { Window = h, Number = 1 }; id.Size = (uint)Marshal.SizeOf(typeof(Id)); return Shell_NotifyIconGetRect(ref id, out r) == 0; } return false; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr Long(IntPtr h, int i);
  delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
  public static List<IntPtr> Visible(int pid) { var o = new List<IntPtr>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) o.Add(h); return true; }, IntPtr.Zero); return o; }
  public static bool Topmost(IntPtr h) { return (Long(h, -20).ToInt64() & 8) != 0; }
}
"@
[W]::SetProcessDPIAware() | Out-Null
function Rect($h) { $r = New-Object W+R; [W]::GetWindowRect($h, [ref]$r) | Out-Null; $r }
function Show($r) { "$($r.L),$($r.T)-$($r.Rt),$($r.B)" }
function Press($x, $y, $down, $up) { [W]::SetCursorPos($x, $y) | Out-Null; Start-Sleep -Milliseconds 300; [W]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100; [W]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero) }
function Panel() { foreach ($c in "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland") { $h = [W]::FindWindow($c, [NullString]::Value); if ($h -ne [IntPtr]::Zero) { return $h } }; [IntPtr]::Zero }
function OpenPanel() {
  $h = Panel; if ([W]::IsWindowVisible($h)) { return $h }
  $arrow = [W]::Arrow(); if ($arrow -eq [IntPtr]::Zero) { L "no arrow of hidden icons in the taskbar"; return [IntPtr]::Zero }
  $q = Rect $arrow; Press ([int](($q.L + $q.Rt) / 2)) ([int](($q.T + $q.B) / 2)) 2 4; Start-Sleep -Milliseconds 900; Panel
}
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = if ($App) { $App } else { (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName }
$data = "$out\data"; New-Item -ItemType Directory $data | Out-Null; '{"TourDone":true,"WinX":60,"WinY":40,"WinW":1000,"WinH":600}' | Set-Content "$data\settings.json" -Encoding UTF8
$env:KVN_DATA = $data; if (-not $App) { $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret" }   # a package runs on its own cores
$os = [Environment]::OSVersion.Version; L "Windows $os, build under test: $exe"
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 12
$before = [W]::Visible($p.Id); L "windows of the app before the click: $($before.Count)"
$panel = OpenPanel; if ($panel -ne [IntPtr]::Zero) { $was = Show (Rect $panel); [W]::Sweep($panel); Start-Sleep -Milliseconds 700; L "the panel without the icons of ended programs: $was -> $(Show (Rect $panel))" }
$ok = 0; $bad = 0
foreach ($try in 1..3) {
  # a notification of Windows stands over every window at the bottom right: close it by its cross (the window has wide clear edges), it is not what is checked here
  $toast = [W]::FindWindow("Windows.UI.Core.CoreWindow", "Новое уведомление"); if ($toast -ne [IntPtr]::Zero -and [W]::IsWindowVisible($toast)) { $h = Rect $toast; L "closing a notification of Windows at $(Show $h)"; Press ($h.Rt - 44) ($h.T + 96) 2 4; Start-Sleep -Milliseconds 1200 }
  $panel = OpenPanel; if ($panel -eq [IntPtr]::Zero -or -not [W]::IsWindowVisible($panel)) { L "try $($try): the panel of hidden icons did not open"; $bad++; continue }
  $q = New-Object W+R; $icon = [W]::Icon($p.Id, [ref]$q); $at = New-Object W+P; $at.X = [int](($q.L + $q.Rt) / 2); $at.Y = [int](($q.T + $q.B) / 2)
  if ($icon -and [W]::GetAncestor([W]::WindowFromPoint($at), 2) -ne $panel) { L "the icon at $(Show $q) is not over the panel"; $icon = $false }
  if (-not $icon) { L "try $($try): the icon is not in the panel"; $bad++; [Windows.Forms.SendKeys]::SendWait("{ESC}"); continue }
  Press $at.X $at.Y 8 16; Start-Sleep -Milliseconds 1800
  $menu = [W]::Visible($p.Id) | Where-Object { $before -notcontains $_ } | Select-Object -First 1
  if (-not $menu) { L "try $($try): no menu after the click at $($at.X),$($at.Y); windows: $(([W]::Visible($p.Id) | ForEach-Object { "$([W]::Class($_)) $(Show (Rect $_)) topmost=$([W]::Topmost($_))" }) -join ' | ')"; $bad++; continue }
  $m = Rect $menu; $h = Rect $panel; $panelShown = [W]::IsWindowVisible($panel)
  $overlap = $panelShown -and $m.L -lt $h.Rt -and $h.L -lt $m.Rt -and $m.T -lt $h.B -and $h.T -lt $m.B
  $covered = 0; $by = @{}; foreach ($i in 1..9) { foreach ($j in 1..9) { $pt = New-Object W+P; $pt.X = $m.L + [int](($m.Rt - $m.L) * $i / 10); $pt.Y = $m.T + [int](($m.B - $m.T) * $j / 10); $top = [W]::GetAncestor([W]::WindowFromPoint($pt), 2); if ($top -ne $menu) { $covered++; $by["$([W]::Class($top))"] = 1 } } }
  $area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea; $inside = $m.L -ge $area.Left -and $m.T -ge $area.Top -and $m.Rt -le $area.Right -and $m.B -le $area.Bottom
  L "try $($try): panel $([W]::Class($panel)) $(Show $h) shown=$panelShown; menu $(Show $m); overlap=$overlap; points of the menu under another window: $covered of 81 $($by.Keys -join ', '); inside the work area: $inside"
  if (-not $overlap -and $covered -eq 0 -and $inside) { $ok++ } else { $bad++ }
  try { $s = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $s.Width, $s.Height; $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save("$out\screen-$try.png"); $g.Dispose(); $bmp.Dispose() } catch { L "no picture: $($_.Exception.Message)" }
  Press ($area.Left + 20) ($area.Top + 20) 2 4; Start-Sleep -Milliseconds 900
}
L "RESULT ok=$ok bad=$bad"
if (-not $p.HasExited) { $p.Kill() }
L "OVERFLOWDONE"
