# Proof of "launching the same shortcut brings the running window forward" on REAL windows (owner 2026-12-02): tools/win10_admin_ps1.sh tools/win10_second_launch.ps1 'C:\Users\privacy\kvn-second-launch\log.txt' SECONDDONE 240
# Three situations, each with a real second start of the same exe: the window is behind another program, hidden in the tray (close-to-tray), minimized. The second start must make the FIRST copy's window visible and the foreground window of the system.
$out = "C:\Users\privacy\kvn-second-launch"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log; function L($t) { "$(Get-Date -Format HH:mm:ss) $t" | Add-Content $log -Encoding UTF8 }
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static uint ForegroundPid() { uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid; }
}
"@
Get-Process ZapretKVN, notepad -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "$out\data"; New-Item -ItemType Directory $data | Out-Null; '{"TourDone":true,"CloseToTray":true,"WinX":60,"WinY":40,"WinW":1200,"WinH":760}' | Set-Content "$data\settings.json" -Encoding UTF8
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$a = Start-Process $exe -PassThru; for ($i = 0; $i -lt 60 -and $a.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 500; $a.Refresh() }; Start-Sleep -Seconds 6; $a.Refresh(); $h = $a.MainWindowHandle
L "first copy pid $($a.Id), window $h, visible $([W]::IsWindowVisible($h))"
function SecondStart($label) {
  $b = Start-Process $exe -PassThru; Start-Sleep -Seconds 8; $a.Refresh()
  $fg = [W]::ForegroundPid(); $visible = [W]::IsWindowVisible($h); $iconic = [W]::IsIconic($h)
  $ok = $visible -and -not $iconic -and $fg -eq $a.Id
  L "$label : visible=$visible minimized=$iconic foreground-pid=$fg (first copy is $($a.Id)) -> $(if ($ok) { 'PASS' } else { 'FAIL' })"
}
# 1. behind another program: a notepad takes the foreground
$n = Start-Process notepad -PassThru; Start-Sleep -Seconds 3; L "notepad in front: foreground pid $([W]::ForegroundPid())"; SecondStart "1 behind another window"; Stop-Process -Id $n.Id -Force -ErrorAction SilentlyContinue
# 2. hidden in the tray: close-to-tray hides the window (WM_SYSCOMMAND SC_CLOSE)
[W]::PostMessage($h, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero) | Out-Null; Start-Sleep -Seconds 2; L "after close-to-tray: visible=$([W]::IsWindowVisible($h))"; SecondStart "2 hidden in the tray"
# 3. minimized
[W]::ShowWindow($h, 6) | Out-Null; Start-Sleep -Seconds 2; L "after minimize: minimized=$([W]::IsIconic($h))"; SecondStart "3 minimized"
Get-Content "$data\logs\app.log" -ErrorAction SilentlyContinue | Select-String "Повторный запуск|Окно показано" | Select-Object -Last 6 | ForEach-Object { L ("app log: " + $_.Line.Substring(0, [Math]::Min(150, $_.Line.Length))) }
Stop-Process -Id $a.Id -Force -ErrorAction SilentlyContinue; Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
"SECONDDONE" | Add-Content $log
