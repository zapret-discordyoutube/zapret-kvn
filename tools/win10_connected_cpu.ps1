# CPU of the app WHILE CONNECTED and idle (elevated: tools/win10_admin_ps1.sh): the dev build runs on a copy of the real data in system-proxy mode (no TUN), connects to the selected real server and sits still.
# CPU seconds of the app and of every core process are read over 40 s with the window shown, then 40 s with the window minimized.
$out = "C:\Users\privacy\kvn-connected-cpu-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-cpu-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
'{"CloseToTray":false,"Tun":false,"AutoConnect":true,"StartMinimized":false}' | Set-Content "$data\settings.json" -Encoding UTF8
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class W { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); }
'@
function Cpu { $r = @{}; foreach ($n in 'ZapretKVN', 'xray', 'sing-box', 'hysteria', 'zapret-amnezia', 'naive') { $ps = @(Get-Process $n -ErrorAction SilentlyContinue); if ($ps.Count) { $r[$n] = [math]::Round(($ps | Measure-Object CPU -Sum).Sum, 2) } }; $r }
function Window($secs, $label) {
  $a = Cpu; Start-Sleep $secs; $b = Cpu; $parts = foreach ($k in $b.Keys) { $d = $b[$k] - $(if ($a.ContainsKey($k)) { $a[$k] } else { 0 }); "$k $([math]::Round($d, 2)) s CPU ($([math]::Round(100 * $d / $secs, 2)) % of one core)" }
  L "$label over $secs s: $($parts -join '; ')"
}
$p = Start-Process $exe -PassThru
try {
  Start-Sleep 30
  $proxy = (Get-ItemProperty $key).ProxyEnable; L "after 30 s: system proxy enable=$proxy; processes: $((Cpu).Keys -join ', ')"
  if ($proxy -ne 1) { L "NOT CONNECTED: the numbers below are not the connected state" }
  Add-Type -AssemblyName UIAutomationClient
  $A = [Windows.Automation.AutomationElement]; $win = $A::FromHandle($p.MainWindowHandle)
  $items = @($win.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem))) | Where-Object { $pat = $null; $_.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat) -and $_.Current.BoundingRectangle.X -lt 300 })
  L "sidebar items: $(($items | ForEach-Object { $_.Current.Name }) -join ' | ')"
  foreach ($it in $items) { $name = $it.Current.Name; if ($name -eq '') { continue }; try { $it.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { continue }; Start-Sleep 3; Window 15 "page '$name'" }
  Window 40 "window shown, connected"
  [W]::ShowWindow($p.MainWindowHandle, 6) | Out-Null; Start-Sleep 5
  Window 40 "window minimized, connected"
} catch { L "ERROR: $_" }
finally { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() }; Set-ItemProperty $key ProxyEnable 0 }
L "CPUDONE"
