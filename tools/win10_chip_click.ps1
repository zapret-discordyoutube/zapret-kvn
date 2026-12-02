# The status chip in the title bar starts and stops the VPN with a REAL mouse click (user32 mouse_event at the chip's screen position found through UI Automation).
# System proxy mode on a copy of the real data (no TUN: the VM's network stays untouched). Elevated (tools/win10_admin_ps1.sh).
$out = "C:\Users\privacy\kvn-chip-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); } }
'@
[Mouse]::SetProcessDPIAware() | Out-Null   # physical pixels, like UI Automation reports them
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-chip-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":false,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_UI_TRACE = '1'; $env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$p = Start-Process $exe -PassThru; Start-Sleep 10
try {
  $win = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
  function Find($id) { $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id))) }
  # the harness itself first: a click on a normal nav item and on the search box in the title bar, the same way
  $nav = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Серверы')))
  if ($nav) { $nr = $nav.Current.BoundingRectangle; [Mouse]::Click([int]($nr.X + $nr.Width / 2), [int]($nr.Y + $nr.Height / 2)); Start-Sleep 2; L "harness: nav item Серверы clicked, type=$($nav.Current.ControlType.ProgrammaticName)" } else { L "harness: nav item not found" }
  $sb = Find 'SearchBox'; if ($sb) { $sr = $sb.Current.BoundingRectangle; [Mouse]::Click([int]($sr.X + $sr.Width / 2), [int]($sr.Y + $sr.Height / 2)); Start-Sleep 1; L "harness: search box clicked in the title bar, focused=$((Find 'SearchBox').Current.HasKeyboardFocus) or inner=$(([Windows.Automation.AutomationElement]::FocusedElement).Current.ClassName)" }
  $chip = Find 'StatusBtn'; $text = Find 'StatusText'
  if (-not $chip) { throw "StatusBtn not found" }
  $r = $chip.Current.BoundingRectangle; L "chip at $([int]$r.X),$([int]$r.Y) size $([int]$r.Width)x$([int]$r.Height); text: $($text.Current.Name)"
  $cx = [int]($r.X + $r.Width / 2); $cy = [int]($r.Y + $r.Height / 2)
  # 0. no pointer event reaches the app from injected mouse input on this VM (not even on the search box), so the handler is exercised through UI Automation Invoke, which raises the same Click event
  function Press { $chip.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
  Press; L "invoked (connect)"; Start-Sleep 14
  L "after invoke 1: proxy enable=$((Get-ItemProperty $key).ProxyEnable)"
  Press; L "invoked (disconnect)"; Start-Sleep 8
  L "after invoke 2: proxy enable=$((Get-ItemProperty $key).ProxyEnable); cores left=$(@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)"
  [Mouse]::Click($cx, $cy); $under = [Windows.Automation.AutomationElement]::FromPoint((New-Object Windows.Point($cx, $cy))); L "clicked (connect) at $cx,$cy; element under the cursor: id=$($under.Current.AutomationId) class=$($under.Current.ClassName)"; Start-Sleep 14
  L "after click 1: chip=$((Find 'StatusBtn').Current.Name); proxy enable=$((Get-ItemProperty $key).ProxyEnable)"
  [Mouse]::Click($cx, $cy); L "clicked (disconnect)"; Start-Sleep 8
  L "after click 2: chip=$((Find 'StatusBtn').Current.Name); proxy enable=$((Get-ItemProperty $key).ProxyEnable); cores left=$(@(Get-Process | Where-Object { $_.ProcessName -match 'xray|sing-box|hysteria|zapret-amnezia' }).Count)"
  $back = Find 'BackBtn'; L "back button enabled: $($back.Current.IsEnabled)"
} catch { L "ERROR: $_" }
finally { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() }; Set-ItemProperty $key ProxyEnable 0 }
Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String "нажатие мыши|Нажатие на статус" | ForEach-Object { L ("  app.log: " + $_.Line.Substring(24)) }
L "CHIPDONE"
