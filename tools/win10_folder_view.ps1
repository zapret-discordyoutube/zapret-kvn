# The folder view of the server list on the real app and the real data (elevated: tools/win10_admin_ps1.sh): the toolbar switch, cards, open a folder, back button, Esc, the remembered folder after a restart.
# State is read through UI Automation (AutomationIds, patterns, button shapes) and from settings.json; mouse and key presses are injected with user32 as a real user would, and every step says whether the injected input reached the app.
$out = "C:\Users\privacy\kvn-folder-log.txt"; "" | Set-Content $out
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
$data = "C:\Users\privacy\kvn-folder-data"; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue; Copy-Item C:\Users\privacy\kvn-run-data $data -Recurse
function Settings($extra) { ('{"CloseToTray":false,"Tun":false,"AutoConnect":false,"StartMinimized":false,"ListMode":"tree","GroupBy":"country+type"' + $extra + '}') | Set-Content "$data\settings.json" -Encoding UTF8 }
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
try {
  Start-App
  $nav = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::NameProperty, 'Серверы'))); $how = Activate $nav; L "nav item Серверы activated by: $how, type $($nav.Current.ControlType.ProgrammaticName)"; Start-Sleep 3
  L "servers page open; back button enabled: $(BackEnabled); cards on screen in tree mode: $((Cards).Count)"
  $sw = FolderToggle
  if (-not $sw) {
    $tg = @(Buttons | Where-Object { $pat = $null; $_.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$pat) })
    L "FOLDER SWITCH NOT FOUND by name/help text; toggle buttons on the page: $($tg.Count)"
    foreach ($b in $tg) { $r = $b.Current.BoundingRectangle; L ("  toggle: id='$($b.Current.AutomationId)' name='$($b.Current.Name)' help='$($b.Current.HelpText)' class=$($b.Current.ClassName) at $([int]$r.X),$([int]$r.Y) $([int]$r.Width)x$([int]$r.Height) state=$($b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)") }
    $v = Buttons | Where-Object { $_.Current.Name -eq 'Вид' } | Select-Object -First 1
    if ($v) { $vr = $v.Current.BoundingRectangle; L "  the 'Вид' button is at $([int]$vr.X),$([int]$vr.Y) $([int]$vr.Width)x$([int]$vr.Height)" }
    throw "no switch"
  }
  L "folder switch found, state: $(ToggleState $sw)"
  # control experiment: F11 (full screen, Dev 4) is a keyboard shortcut known to work; does injected input reach the app at all?
  $r0 = $win.Current.BoundingRectangle; $child = [In]::FindWindowEx($p.MainWindowHandle, [IntPtr]::Zero, 'Microsoft.UI.Content.DesktopChildSiteBridge', $null)
  [In]::SetForegroundWindow($p.MainWindowHandle) | Out-Null; Start-Sleep 1; [In]::Key(0x7A); Start-Sleep 2; $r1 = $win.Current.BoundingRectangle
  L "control F11 via keybd_event: window $([int]$r0.Width)x$([int]$r0.Height) -> $([int]$r1.Width)x$([int]$r1.Height)"
  if ($r1.Width -eq $r0.Width -and $r1.Height -eq $r0.Height) { foreach ($h in @($child, $p.MainWindowHandle)) { if ($h -ne [IntPtr]::Zero) { [In]::PostKey($h, 0x7A); Start-Sleep 2; $r2 = $win.Current.BoundingRectangle; L "control F11 posted to window ${h}: $([int]$r2.Width)x$([int]$r2.Height)"; if ($r2.Width -ne $r0.Width) { break } } } }
  $r3 = $win.Current.BoundingRectangle; if ($r3.Width -ne $r0.Width -or $r3.Height -ne $r0.Height) { [In]::Key(0x7A); Start-Sleep 2 }
  # 1. a REAL mouse click on the switch
  ClickReal $sw; Start-Sleep 2; $st = ToggleState $sw; L "1. real mouse click on the switch: state now $st, cards: $((Cards).Count)"
  if ($st -ne 'On') { $sw.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep 2; L "   (injected click did not reach the app) toggled by UI Automation: state $(ToggleState $sw), cards: $((Cards).Count)" }
  $cards = Cards; if ($cards.Count -eq 0) { throw "no cards after the switch" }
  # 2. open a folder
  $before = BackEnabled; $null = Activate $cards[0]; Start-Sleep 2
  L "2. card opened: folder depth in settings.json: $(Depth) (the file is read 3 s after the click); cards now: $((Cards).Count)"
  # 3. Esc with a real key press
  [In]::SetForegroundWindow($p.MainWindowHandle) | Out-Null; Start-Sleep 1; [In]::Key(0x1B); Start-Sleep 2
  $d3 = Depth; L "3. real Esc key press (keybd_event): depth -> $d3"
  if ($d3 -ge 1) { $child = [In]::FindWindowEx($p.MainWindowHandle, [IntPtr]::Zero, 'Microsoft.UI.Content.DesktopChildSiteBridge', $null); foreach ($h in @($child, $p.MainWindowHandle)) { if ($h -ne [IntPtr]::Zero) { [In]::PostKey($h, 0x1B); $dn = Depth; L "   Esc posted to window ${h}: depth -> $dn"; if ($dn -lt $d3) { break } } } }
  # 4. open again and use the back button (UI Automation Invoke, then a real click)
  $cards = Cards; if ($cards.Count -gt 0) { $null = Activate $cards[0]; Start-Sleep 2 }
  L "4. folder reopened: depth $(Depth)"
  $null = Activate (ById 'BackBtn'); Start-Sleep 2; L "   back button invoked (UI Automation): depth -> $(Depth)"
  $cards = Cards; if ($cards.Count -gt 0) { $null = Activate $cards[0]; Start-Sleep 2 }
  ClickReal (ById 'BackBtn'); Start-Sleep 2; L "   real mouse click on the back button: depth -> $(Depth)"
  # 5. remembered folder: open one, close the app, check the file, start again
  $cards = Cards; if ($cards.Count -gt 0) { $null = Activate $cards[0]; Start-Sleep 2 }
  $inside = BackEnabled; $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill(); L "   app did not close in 20 s" }; Start-Sleep 2
  L "5. folder open before closing: $inside; OpenFolder in settings.json: '$(OpenFolderSetting)'"
  Start-App; $nav = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($A::NameProperty, 'Серверы'))); $how = Activate $nav; L "nav item Серверы activated by: $how, type $($nav.Current.ControlType.ProgrammaticName)"; Start-Sleep 3
  L "   after restart: folder depth in settings.json $(Depth); folder switch state: $(ToggleState (FolderToggle)); cards: $((Cards).Count)"
  # 6. switch off: the tree comes back
  $sw = FolderToggle; $sw.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep 2; L "6. switch off: state $(ToggleState $sw), cards $((Cards).Count), back enabled $(BackEnabled)"
} catch { L ("ERROR: " + $_.Exception.Message.Substring(0, [Math]::Min(120, $_.Exception.Message.Length)) + " AT " + ($_.InvocationInfo.PositionMessage -replace "\s+", " ")) }
finally { if ($p -and -not $p.HasExited) { $null = $p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() } } }
if (Test-Path "$data\logs\app.log") { Get-Content "$data\logs\app.log" -Encoding UTF8 | Select-String 'ERROR|Unhandled|Esc:' | Select-Object -First 5 | ForEach-Object { L ("  app.log: " + $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length))) } }
L "FOLDERDONE"
