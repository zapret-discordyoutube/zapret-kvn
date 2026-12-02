param([int]$Seconds = 150, [string]$Marker = "C:\\Users\\privacy\\kvn-next\\tun.done")
# Watchdog for TUN tests: if the test has not finished (marker file) within $Seconds, kill the cores of the private bundle and the test host,
# which removes the TUN adapter and restores the machine's routes even when the test or the ssh connection hangs.
$log = "C:\\Users\\privacy\\kvn-next\\tun-watch.log"; "watchdog start $(Get-Date -Format T), limit ${Seconds}s" | Set-Content $log
for ($i = 0; $i -lt $Seconds / 2; $i++) { if (Test-Path $Marker) { "test finished, watchdog exits $(Get-Date -Format T)" | Add-Content $log; exit 0 }; Start-Sleep -Seconds 2 }
"TIMEOUT: killing cores and test host $(Get-Date -Format T)" | Add-Content $log
Get-Process | Where-Object { $_.ProcessName -match 'sing-box|xray|hysteria' -and $_.Path -like 'C:\\Users\\privacy\\kvn-next-core*' } | ForEach-Object { "kill $($_.ProcessName) $($_.Id)" | Add-Content $log; Stop-Process -Id $_.Id -Force }
Get-Process testhost*, dotnet, ZapretKVN -ErrorAction SilentlyContinue | ForEach-Object { "kill $($_.ProcessName) $($_.Id)" | Add-Content $log; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
