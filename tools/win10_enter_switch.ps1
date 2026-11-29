# Enter in the server list on the real app and real servers (elevated: tools/win10_admin_ps1.sh): a REAL key press on a focused row connects to it, a second Enter on another row switches to it. Read from the app's journal and the system proxy.
# State is read through UI Automation (AutomationIds, patterns, button shapes) and from settings.json; mouse and key presses are injected with user32 as a real user would, and every step says whether the injected input reached the app.
$out = "C:\Users\privacy\kvn-enter-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class In { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
  public static void PostKey(IntPtr h, int vk) { PostMessage(h, 0x100, (IntPtr)vk, (IntPtr)0x00010001); System.Threading.Thread.Sleep(60); PostMessage(h, 0x101, (IntPtr)vk, unchecked((IntPtr)0xC0010001)); }
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
  public static void Key(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(60); keybd_event(vk, 0, 2, UIntPtr.Zero); } }
'@
[In]::SetProcessDPIAware() | Out-Null
$exe = (Get-ChildItem C:\Users\privacy\kvn-next\app\winui\bin -Recurse -Filter ZapretKVN.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$data = "C:\Users\privacy\kvn-enter-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
function Settings($extra) { ('{"CloseToTray":false,"Tun":false,"AutoConnect":false,"StartMinimized":false,"ListMode":"tree","GroupBy":""' + $extra + '}') | Set-Content "$data\settings.json" -Encoding UTF8 }
Settings ""
$env:KVN_DATA = $data; $env:KVN_CORE_DIR = "C:\Users\privacy\kvn-next-core"; $env:KVN_ZAPRET_DIR = "C:\Users\privacy\kvn-zapret-src\zapret"
$A = [Windows.Automation.AutomationElement]
function Start-App { $script:p = Start-Process $exe -PassThru; Start-Sleep 10; $script:win = $A::FromHandle($p.MainWindowHandle); [In]::SetForegroundWindow($p.MainWindowHandle) | Out-Null }
function ById($id) { $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id))) }
function Buttons { $win.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::Button))) }
function Cards { @(Buttons | Where-Object { $r = $_.Current.BoundingRectangle; $r.Height -gt 60 -and $r.Width -gt 120 -and ($r.Width / $r.Height) -gt 2.3 -and ($r.Width / $r.Height) -lt 2.8 }) }
function FolderToggle { Buttons | Where-Object { $pat = $null; $_.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$pat) -and ($_.Current.HelpText -match 'Папки' -or $_.Current.Name -match 'Папки') } | Select-Object -First 1 }
function ToggleState($el) { $el.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState }
function BackEnabled { (ById 'BackBtn').Current.IsEnabled }
function Depth { Start-Sleep 3; $v = OpenFolderSetting; if ($v -eq '' -or $v -eq $null) { 0 } else { @($v -split ' / ').Count } }
function OpenFolderSetting { try { (Get-Content "$data\settings.json" -Raw | ConvertFrom-Json).OpenFolder -replace "`n", ' / ' } catch { 'unreadable' } }
function Activate($el) { $pat = $null
  if ($el.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) { $pat.Invoke(); return 'invoke' }
  if ($el.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) { $pat.Select(); return 'select' }
  $r = $el.Current.BoundingRectangle; [In]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); return 'click' }
function ClickReal($el) { $r = $el.Current.BoundingRectangle; [In]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) }
function LogLines { $f = Join-Path $data 'logs\app.log'; if (Test-Path $f) { Get-Content $f -Encoding UTF8 | Where-Object { $_ -match 'Подключаюсь к серверу|Подключено: |Переключен|Ошибка|Не удалось' } | ForEach-Object { $_.Substring(11, [Math]::Min(150, $_.Length - 11)) } } }
function ServerItems { @($win.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem))) | Where-Object { $_.Current.BoundingRectangle.X -gt 280 -and $_.Current.BoundingRectangle.Width -gt 600 }) }
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"; Set-ItemProperty $key ProxyEnable 0
try {
  Start-App
  $nav = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::NameProperty, 'Серверы'))); $null = Activate $nav; Start-Sleep 3
  $items = ServerItems; L "list items found: $($items.Count)"; if ($items.Count -lt 6) { throw "no list items" }
  foreach ($idx in 2, 5) {
    $it = $items[$idx]; $pat = $null; if ($it.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) { $pat.Select() }; $it.SetFocus(); Start-Sleep 1
    $before = @(LogLines).Count; [In]::SetForegroundWindow($p.MainWindowHandle) | Out-Null; [In]::Key(0x0D); Start-Sleep 8
    $new = @(LogLines | Select-Object -Skip $before); L "Enter on list item #${idx}: proxy enable=$((Get-ItemProperty $key).ProxyEnable); journal: $($new -join ' | ')"
    $items = ServerItems
  }
} catch { L ("ERROR: " + $_.Exception.Message) }
finally { if ($p -and -not $p.HasExited) { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() } }; Set-ItemProperty $key ProxyEnable 0 }
L "ENTERDONE"
