# Every page of the installer wizard drawn to PNG by the installer itself (--shot), for the owner's rule «show every picture that changed». Run elevated in the desktop session: tools/win10_admin_ps1.sh tools/win10_setup_shots.ps1 'C:\Users\privacy\kvn-setup-shots\log.txt' SETUPSHOTDONE 120
$out = "C:\Users\privacy\kvn-setup-shots"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
$log = "$out\log.txt"; "" | Set-Content $log
# the packed installer when there is one (it knows its payload size), else the plain build
$plain = Get-ChildItem C:\Users\privacy\kvn-next\app\setup\bin -Recurse -Filter ZapretKVN-Setup.exe -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$packed = Get-ChildItem C:\Users\privacy\kvn-next\dist -Filter "ZapretKVN-Setup-*.exe" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$exe = if ($packed -and (-not $plain -or $packed.LastWriteTime -gt $plain.LastWriteTime)) { $packed } else { $plain }   # an older packed installer (0.9.x) has no --shot and would open its window
"setup: $($exe.FullName)" | Add-Content $log
$p = Start-Process $exe.FullName -ArgumentList "--shot", $out -PassThru
if (-not $p.WaitForExit(90000)) { $p.Kill(); "timeout" | Add-Content $log }
"exit=$($p.ExitCode) files=$((Get-ChildItem $out -Filter *.png).Count)" | Add-Content $log
"SETUPSHOTDONE" | Add-Content $log
