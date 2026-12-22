# A portable copy of a release in a folder, for the harness scripts: from the zip of the releases that had one (up to 1.0.5), else by the installer itself (/PORTABLE, owner 2026-12-22: the zip is gone).
# Usage: & "$PSScriptRoot\tools\win10_portable_copy.ps1" 1.0.5 C:\some\root       (elevated; a script run by win10_admin_ps1.sh lies in the root of the copied tree)
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$To, [string]$Rel = 'C:\Users\privacy\kvn-releases')
$zip = "$Rel\$Version\ZapretKVN-$Version-portable-win-x64.zip"; $setup = "$Rel\$Version\ZapretKVN-Setup-$Version.exe"
if (Test-Path $zip) { Expand-Archive $zip $To -Force }
else { $p = Start-Process $setup -ArgumentList '/S', '/PORTABLE', "/DIR=""$To""" -PassThru -Wait; if ($p.ExitCode -ne 0) { throw "the installer of $Version ended with $($p.ExitCode): $(Get-Content (Join-Path $env:TEMP 'zapretkvn-setup-error.txt') -First 1 -ErrorAction SilentlyContinue)" } }
if (-not (Test-Path "$To\data")) { throw "no portable copy in $To" }
