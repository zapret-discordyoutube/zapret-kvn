# The subscription of the owner's report on a network where its server is a blackhole: an outbound firewall rule drops every packet to the host's addresses (a real silent block, the way an address block behaves), then the app's real add-subscription path is run. Elevated (tools/win10_admin_ps1.sh).
$out = "C:\Users\privacy\kvn-blocked-sub-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$urlFile = "C:\Users\privacy\owner-sub-url.txt"; $rule = "KvnBlockedSubTest"
try {
  $url = (Get-Content $urlFile -Raw).Trim(); $hostName = ([Uri]$url).Host
  $ips = @(Resolve-DnsName $hostName -ErrorAction Stop | Where-Object { $_.IPAddress } | ForEach-Object { $_.IPAddress })
  L "host resolves to $($ips.Count) address(es)"
  New-NetFirewallRule -DisplayName $rule -Direction Outbound -Action Block -RemoteAddress $ips | Out-Null
  L "block rule on: $((Get-NetFirewallRule -DisplayName $rule).Enabled)"
  Set-Location C:\Users\privacy\kvn-next\tests\Kvn.Tests; $env:KVN_SUB_URL_FILE = $urlFile
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $o = & dotnet test -nologo -v:q --filter "FullyQualifiedName~OwnerReportedSubscriptionTests" --logger "console;verbosity=normal" 2>&1 | Out-String
  L "test run took $([int]$sw.Elapsed.TotalSeconds) s"
  ($o -split "`r?`n") | Where-Object { $_ -match 'REPORT after' } | Select-Object -First 1 | ForEach-Object { L $_.Trim() }
} catch { L "ERROR: $_" }
finally { Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue; L "block rule removed: $(-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue))" }
L "BLOCKEDSUBDONE"
