# The REAL installers on win10: an old setup installs into a custom folder, the new setup updates it silently the way the app launches it
# (/S /RUN /DIR=<root>), then once more with no arguments at all, then the interactive window is opened and its folder box is read. Elevated (tools/win10_admin_ps1.sh).
# OLD / NEW = the folders of two real builds kept by win10_pack.ps1 in C:\Users\privacy\kvn-releases\<version>.
param([string]$Old = '0.9.0-dev4', [string]$New = '0.9.0-dev5')
$out = "C:\Users\privacy\kvn-setup-e2e-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$rel = "C:\Users\privacy\kvn-releases"; $base = "C:\Users\privacy\kvn-setup-e2e"; $dir = "$base\Custom Folder"
$defaultDir = Join-Path $env:LOCALAPPDATA 'Programs\Zapret KVN'
$desktopLnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Zapret KVN.lnk'; $startLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Zapret KVN.lnk'
$uninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN'; $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Clean {
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
  Remove-Item -Recurse -Force $base, $defaultDir -ErrorAction SilentlyContinue
  Remove-Item $uninst -ErrorAction SilentlyContinue; Remove-ItemProperty $run -Name ZapretKVN -ErrorAction SilentlyContinue
  Remove-Item $desktopLnk, $startLnk -ErrorAction SilentlyContinue
}
function Ver($d) { (Get-Item "$d\app\ZapretKVN.exe").VersionInfo.FileVersion }
function Runs($d) { [bool](Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$d\app\ZapretKVN.exe" }) }
function Setup($ver, $argList) {
  # what UpdateSettings.LaunchInstaller does: no shell, no window, the argument list of UpdateSettings.InstallerArguments
  $psi = New-Object System.Diagnostics.ProcessStartInfo("$rel\$ver\ZapretKVN-Setup-$ver.exe"); $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
  # Windows PowerShell 5.1 has no ArgumentList: the same quoting by hand (an argument with a space is wrapped whole, as .NET does)
  $psi.Arguments = ($argList | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
  $sw = [Diagnostics.Stopwatch]::StartNew(); $p = [Diagnostics.Process]::Start($psi); $windows = 0
  while (-not $p.HasExited) { $p.Refresh(); if ($p.MainWindowHandle -ne 0) { $windows++ }; Start-Sleep -Milliseconds 200 }
  L ("  setup $ver $($argList -join ' '): exit $($p.ExitCode) in $([int]$sw.Elapsed.TotalSeconds) s, window seen in $windows samples")
}
try {
  Clean; $env:KVN_DATA = "$base\data"; New-Item -ItemType Directory $base | Out-Null
  L "1. the old setup installs into a folder with a space in its name, with autostart"
  Setup $Old @('/S', '/AUTOSTART', "/DIR=$dir"); L "  old version on disk: $(Ver $dir); autostart entry: $([bool](Get-ItemProperty $run -Name ZapretKVN -ErrorAction SilentlyContinue)); InstallLocation: $((Get-ItemProperty $uninst).InstallLocation)"
  Remove-Item $desktopLnk -ErrorAction SilentlyContinue   # the user deleted the desktop shortcut: an update must not bring it back
  Start-Process "$dir\ZapretKVN.exe"; Start-Sleep 12; L "  old app running from the custom folder: $(Runs $dir)"
  L "2. the new setup, started the way the app starts it"
  Setup $New @('/S', '/RUN', "/DIR=$dir"); Start-Sleep 12
  L "  new version on disk: $(Ver $dir); app running again from the same folder: $(Runs $dir)"
  L "  autostart kept: $([bool](Get-ItemProperty $run -Name ZapretKVN -ErrorAction SilentlyContinue)); desktop shortcut not brought back: $(-not (Test-Path $desktopLnk)); no app\app folder: $(-not (Test-Path "$dir\app\app")); default folder untouched: $(-not (Test-Path $defaultDir))"
  L "3. the new setup with no arguments but /S: it finds the installed folder by itself"
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
  Setup $New @('/S'); L "  default folder still untouched: $(-not (Test-Path $defaultDir)); InstallLocation: $((Get-ItemProperty $uninst).InstallLocation)"
  L "4. the interactive window: the folder box and the checkboxes"
  Add-Type -AssemblyName UIAutomationClient
  $p = Start-Process "$rel\$New\ZapretKVN-Setup-$New.exe" -PassThru; Start-Sleep 5; $p.Refresh()
  $root = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
  $edit = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))
  L "  window title: $($p.MainWindowTitle); folder box: $($edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value)"
  $checks = $root.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::CheckBox)))
  foreach ($c in $checks) { L "  checkbox '$($c.Current.Name)': $($c.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" }
  Stop-Process -Id $p.Id -Force
} catch { L "ERROR: $_" }
finally { Clean }
L "SETUPE2EDONE"
