# Elevated TUN test run: build first (no network change), start the watchdog, run only the TUN test, tell the watchdog we are done.
$root = "C:\\Users\\privacy\\kvn-next"; $marker = "$root\\tun.done"; $log = "$root\\tun-test.log"
Remove-Item $marker, $log, "$env:TEMP\\kvn-m3-timings.log" -ErrorAction SilentlyContinue; "" | Set-Content $log
Set-Location "$root\\tests\\Kvn.Tests"
& dotnet build -nologo -v:q 2>&1 | Select-Object -Last 3 | Add-Content $log
Start-Process powershell -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $root\\tun_watch.ps1 -Seconds 1000 -Marker $marker"
Start-Sleep -Seconds 2
$env:KVN_E2E_TUN = "1"; $env:KVN_TUN_WATCHDOG = $marker
& dotnet test --no-build -nologo -v:m --filter "FullyQualifiedName~fresh_names_resolve_through_the_tunnel_over_plain_DNS" --logger "console;verbosity=normal" 2>&1 | Add-Content $log
New-Item $marker -ItemType File -Force | Out-Null
"TUNTESTDONE" | Add-Content $log
