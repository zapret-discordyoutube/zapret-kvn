# Quick links on a REAL installed copy (docs/design/quick-links.md): the registration, a start by a link, the hand-over to a running copy, a link that tries to bring switches, the uninstall.
# Elevated in the desktop session: KVN_PS_ARGS="-V 1.0.27-dev1" tools/win10_admin_ps1.sh tools/win10_quick_links.ps1 'C:\Users\privacy\kvn-quick-links.txt' QUICKLINKSDONE 400
param([string]$V = '1.0.27-dev1')   # a package of win10_pack.ps1 in C:\Users\privacy\kvn-releases\<version>
$out = "C:\Users\privacy\kvn-quick-links.txt"; "" | Set-Content $out; $fails = 0
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out -Encoding UTF8 }
function Check($name, $ok, $detail = '') { if ($ok) { L "OK   $name $detail" } else { $script:fails++; L "FAIL $name $detail" } }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$pf = Join-Path $env:ProgramFiles 'Zapret KVN'; $setup = "C:\Users\privacy\kvn-releases\$V\ZapretKVN-Setup-$V.exe"; $classes = 'HKLM:\SOFTWARE\Classes'
function KillApp { Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
function Running { @(Get-Process ZapretKVN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$pf\app\ZapretKVN.exe" }) }
function Cmd($scheme) { try { (Get-ItemProperty "$classes\$scheme\shell\open\command" -ErrorAction Stop).'(default)' } catch { '' } }
function Names { $p = Running | Select-Object -First 1; if (-not $p) { return @() }
  $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
  $w = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $c); if (-not $w) { return @() }
  @($w.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { try { $_.Current.Name } catch { '' } } | Where-Object { $_ }) }
function Seen($text, $seconds = 25) { for ($i = 0; $i -lt $seconds; $i++) { if (Names | Where-Object { $_ -like "*$text*" }) { return $true }; Start-Sleep 1 }; return $false }
function Tap($link) { Start-Process $link; Start-Sleep 3 }
try {
  KillApp; Check 'package present' (Test-Path $setup) $setup
  $had = @('happ','vless','ss') | Where-Object { Test-Path "Registry::HKEY_CLASSES_ROOT\$_" }; L "schemes other programs have here: $($had -join ', ')"
  Check 'install' ((Start-Process $setup -ArgumentList '/S', '/NODESKTOP' -PassThru -Wait).ExitCode -eq 0)
  Check 'our scheme is registered by the installer' ((Cmd 'zapretkvn') -eq "`"$pf\ZapretKVN.exe`" --link `"%1`"") (Cmd 'zapretkvn')
  Check 'free schemes are taken' ((Cmd 'v2raytun') -like '*Zapret KVN*') (Cmd 'v2raytun')
  Remove-Item "$classes\zapretkvn" -Recurse -Force   # an update by files runs no installer: the program writes it itself
  Start-Process "$pf\ZapretKVN.exe"; Start-Sleep 25; Check 'the program registers it at its start' ((Cmd 'zapretkvn') -like '*--link*'); KillApp

  Tap 'zapretkvn://import?url=https%3A%2F%2Fpanel.example%2Fsub%2Fdemo&name=Demo'; Check 'started by a link: the window with the address' (Seen 'Добавить подписку по ссылке' 40); Check 'one copy' ((Running).Count -eq 1); $first = (Running)[0].Id
  L "on the screen: $((Names | Select-Object -Unique | Select-Object -First 60) -join ' | ')"
  KillApp; Start-Process "$pf\ZapretKVN.exe"; Start-Sleep 20; $first = (Running)[0].Id
  Tap 'zapretkvn://open?page=diagnostics'; Start-Sleep 5; Check 'a running copy gets the link, no second program' ((Running).Count -eq 1 -and (Running)[0].Id -eq $first); Check 'the page is open' (Seen 'Диагностика' 10)
  Tap 'v2raytun://import/https://panel.example/sub/other'; Check 'a link of another client opens the same window' (Seen 'Добавить подписку' 15)
  KillApp; Start-Process "$pf\ZapretKVN.exe"; Start-Sleep 20
  Tap 'zapretkvn://disconnect'; Check 'nothing to disconnect: only words' (Seen 'VPN уже отключён' 10)
  # what a quote inside a link would make of the command line
  Start-Process "$pf\ZapretKVN.exe" -ArgumentList '--link "zapretkvn://open?page=home" --uninstall --silent --purge' -Wait; Start-Sleep 6
  Check 'a link brings no switches: the program is still installed' ((Test-Path "$pf\app\ZapretKVN.exe") -and (Running).Count -eq 1)
  $data = Join-Path $env:APPDATA 'ZapretKVN-next'; $lines = @(Get-ChildItem $data -Recurse -File -Include *.log, *.txt -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Encoding UTF8 -ErrorAction SilentlyContinue } | Where-Object { $_ -match 'быстрая ссылка' })
  L "journal: $(($lines | Select-Object -Last 8) -join ' // ')"; Check 'the journal names no address' (-not (Get-ChildItem $data -Recurse -File -Include *.log, *.txt -ErrorAction SilentlyContinue | Select-String -SimpleMatch 'panel.example' -List))
  KillApp; Start-Process "$pf\ZapretKVN.exe" -ArgumentList '--uninstall', '--silent' -Wait; Start-Sleep 8
  Check 'the uninstall gives the schemes back' ((Cmd 'zapretkvn') -eq '' -and (Cmd 'v2raytun') -eq '')
  foreach ($h in $had) { Check "the owner of $h kept it" (Test-Path "Registry::HKEY_CLASSES_ROOT\$h") }
} catch { $fails++; L "ERROR $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)" }
KillApp; L "failures: $fails"; L 'QUICKLINKSDONE'
