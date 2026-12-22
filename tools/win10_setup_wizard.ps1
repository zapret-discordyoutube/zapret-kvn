# The WINDOW of the packed installer, walked the way a person does it: every page, the folder dialog, a real install into a folder of its own, «Готово», then the uninstall. The silent runs of win10_install_e2e.ps1 never open a form,
# and the installer is trimmed (1.0.5): a control that is found by name at run time would fail only here. First the installer draws its pages (--shot) into C:\Users\privacy\kvn-setup-shots.
# Elevated in the desktop session: KVN_PS_ARGS="-Exe C:\Users\privacy\kvn-releases\1.0.5\ZapretKVN-Setup-1.0.5.exe" tools/win10_admin_ps1.sh tools/win10_setup_wizard.ps1 'C:\Users\privacy\kvn-setup-wizard.txt' WIZARDDONE 240
param([Parameter(Mandatory)][string]$Exe)
$out = 'C:\Users\privacy\kvn-setup-wizard.txt'; '' | Set-Content $out; $base = 'C:\Users\privacy\kvn-setup-wizard'; $dir = "$base\Zapret KVN"; $shots = 'C:\Users\privacy\kvn-setup-shots'
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out -Encoding UTF8 }
function Check($what, $ok, $note = '') { L "$(if ($ok) { 'OK  ' } else { 'FAIL' }) $what $note" }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type 'using System; using System.Runtime.InteropServices; public static class W { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }'
$A = [Windows.Automation.AutomationElement]; $T = [Windows.Automation.TreeScope]
function Own { $A::RootElement.FindAll($T::Children, (New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty, $script:p.Id))) }
function All($root) { $root.FindAll($T::Descendants, [Windows.Automation.Condition]::TrueCondition) }
function Find($name, $sec = 10) { $end = (Get-Date).AddSeconds($sec); do { foreach ($w in Own) { foreach ($e in (All $w)) { if ($e.Current.Name -eq $name -and $e.Current.NativeWindowHandle -ne 0) { return $e } } }; Start-Sleep -Milliseconds 200 } while ((Get-Date) -lt $end); return $null }
function Press($e) { [void][W]::PostMessage([IntPtr]$e.Current.NativeWindowHandle, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 700 }   # posted: a click that opens a dialog must not hold this script
function Click($name) { $e = Find $name; if (-not $e) { throw "no button '$name'" }; Press $e }
$p = $null
try {
  Remove-Item $shots, $base -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $shots, $base | Out-Null
  $s = Start-Process $Exe -ArgumentList '--shot', $shots -PassThru; if (-not $s.WaitForExit(90000)) { $s.Kill() }; $n = @(Get-ChildItem $shots -Filter *.png).Count; Check 'the pages are drawn' ($n -eq 19) "$n of 19"
  $p = Start-Process $Exe -PassThru; Check 'the window opens' ([bool](Find 'Далее >' 40))
  Click 'Далее >'; $browse = Find 'Обзор…'; Check 'folder page' ([bool]$browse)
  $edit = @(Own)[0].FindFirst($T::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))); $value = $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern); Check 'the folder is filled in' ($value.Current.Value -match 'Zapret KVN') $value.Current.Value
  Press $browse; Start-Sleep 3; $dialog = $null; $cancel = $null
  foreach ($w in Own) { foreach ($e in @($w) + @(All $w)) { if ($e.Current.ClassName -eq '#32770') { $dialog = $e } } }
  if ($dialog) { foreach ($c in (All $dialog)) { if ($c.Current.AutomationId -eq '2' -and $c.Current.NativeWindowHandle -ne 0) { $cancel = $c } } }
  Check 'the folder dialog opens' ([bool]$dialog) "'$($dialog.Current.Name)', cancel button: $([bool]$cancel)"
  if ($cancel) { Press $cancel } elseif ($dialog) { [void][W]::PostMessage([IntPtr]$dialog.Current.NativeWindowHandle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }; Start-Sleep 1
  Check 'the dialog closes, the wizard goes on' (-not $p.HasExited -and $value.Current.Value -match 'Zapret KVN')
  $value.SetValue($dir); Click 'Далее >'; Check 'options page' ([bool](Find 'Ярлык на рабочем столе')); if (Find 'Установить' 2) { Click 'Установить' } else { Click 'Обновить' }
  Check 'the last page' ([bool](Find 'Готово' 120)); Check 'the program is in the chosen folder' ((Test-Path "$dir\ZapretKVN.exe") -and (Test-Path "$dir\app\ZapretKVN.exe")) "$(@(Get-ChildItem $dir -Recurse -File).Count) files"
  Click 'Готово'; Start-Sleep 10; Check 'the wizard ended' $p.HasExited "exit $($p.ExitCode)"
  $app = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" }; Check 'its last page started the program' ([bool]$app); $app | Stop-Process -Force; Start-Sleep 2

  # the portable mode, by the same clicks: the choice on the first page, its folder, no options page, and nothing registered in Windows
  if (Test-Path "$dir\ZapretKVN.exe") { Start-Process "$dir\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8 }
  $stick = "$base\stick\Zapret KVN"; $p = Start-Process $Exe -PassThru; $radio = Find 'Портативная версия' 40; Check 'portable: the choice is on the first page' ([bool]$radio)
  Press $radio; Click 'Далее >'; Check 'portable: folder page' ([bool](Find 'Папка портативной версии'))
  $edit = @(Own)[0].FindFirst($T::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))); $value = $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern); L "     offered folder: $($value.Current.Value)"
  $value.SetValue($stick); Click 'Скопировать'; Check 'portable: the last page' ([bool](Find 'Портативная версия готова' 120)); Click 'Готово'; Start-Sleep 12
  $app = Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$stick\*" }; Check 'portable: started from its folder' ([bool]$app); $app | Stop-Process -Force; Start-Sleep 2
  Check 'portable: settings beside it, nothing registered' ((Test-Path "$stick\data") -and -not (Test-Path 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN') -and -not (Test-Path (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Zapret KVN.lnk')))
  $p = Start-Process $Exe -PassThru; Press (Find 'Портативная версия' 40); Click 'Далее >'
  $edit = @(Own)[0].FindFirst($T::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))); $edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($stick)
  Check 'portable: the same folder again offers an update' ([bool](Find 'Обновить')); Click 'Отмена'; Start-Sleep 1; Check 'portable: cancel closes' $p.HasExited
} catch { L "FAIL $_" }
finally {
  if ($p -and -not $p.HasExited) { $p.Kill() }
  if (Test-Path "$dir\ZapretKVN.exe") { Start-Process "$dir\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8 }
  Check 'uninstalled' (-not (Test-Path "$dir\app\ZapretKVN.exe") -and -not (Test-Path 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN')) "left: $(@(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue).Count)"
  Remove-Item $base -Recurse -Force -ErrorAction SilentlyContinue
}
L 'WIZARDDONE'
