# The status chip in the title bar starts and stops the VPN with a REAL mouse click (user32 mouse_event at the chip's screen position found through UI Automation).
# System proxy mode on a copy of the real data (no TUN: the VM's network stays untouched). Elevated (tools/win10_admin_ps1.sh).
$out = "C:\Users\privacy\kvn-chip-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse { [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); } }
'@
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-chip-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":false,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$p = Start-Process $exe -PassThru; Start-Sleep 10
try {
  $win = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
  function Find($id) { $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id))) }
  $chip = Find 'StatusBtn'; $text = Find 'StatusText'
  if (-not $chip) { throw "StatusBtn not found" }
  $r = $chip.Current.BoundingRectangle; L "chip at $([int]$r.X),$([int]$r.Y) size $([int]$r.Width)x$([int]$r.Height); text: $($text.Current.Name)"
  $cx = [int]($r.X + $r.Width / 2); $cy = [int]($r.Y + $r.Height / 2)
  [Mouse]::Click($cx, $cy); L "clicked (connect)"; Start-Sleep 14
  L "after click 1: text=$((Find 'StatusText').Current.Name); proxy enable=$((Get-ItemProperty $key).ProxyEnable)"
  [Mouse]::Click($cx, $cy); L "clicked (disconnect)"; Start-Sleep 8
  L "after click 2: text=$((Find 'StatusText').Current.Name); proxy enable=$((Get-ItemProperty $key).ProxyEnable); cores left=$(@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)"
  $back = Find 'BackBtn'; L "back button enabled: $($back.Current.IsEnabled)"
} catch { L "ERROR: $_" }
finally { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() }; Set-ItemProperty $key ProxyEnable 0 }
L "CHIPDONE"
