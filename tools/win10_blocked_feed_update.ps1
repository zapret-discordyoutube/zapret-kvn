# The update when the network closes the release host by NAME (elevated: tools/win10_admin_ps1.sh). The names GitHub serves releases from are pointed at a dead address in the hosts file, so the direct route fails;
# the bypass route takes its address from trusted DoH (it never reads the hosts file) and must still reach the feed and download the pack. The hosts file is restored afterwards, whatever happens.
$out = "C:\Users\privacy\kvn-blocked-feed-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$hosts = "$env:SystemRoot\System32\drivers\etc\hosts"; $backup = Get-Content $hosts -Raw
$names = 'api.github.com', 'github.com', 'objects.githubusercontent.com', 'release-assets.githubusercontent.com', 'github-releases.githubusercontent.com'
try {
  Add-Content $hosts ("`r`n" + (($names | ForEach-Object { "127.0.0.1 $_" }) -join "`r`n") + "`r`n"); ipconfig /flushdns | Out-Null
  L "hosts: $($names -join ', ') -> 127.0.0.1 (a dead address: the direct route cannot work)"
  L ("plain request to api.github.com: " + $(try { (Invoke-WebRequest https://api.github.com -UseBasicParsing -TimeoutSec 8).StatusCode } catch { "FAILS (" + $_.Exception.Message.Substring(0, [Math]::Min(80, $_.Exception.Message.Length)) + ")" }))
  & C:\Users\privacy\kvn-next\tools\win10_real_feed_update.ps1 2>&1 | ForEach-Object { L "  $_" }
} catch { L "ERROR: $_" }
finally { Set-Content $hosts $backup -NoNewline; ipconfig /flushdns | Out-Null; L "hosts restored: $((Get-Content $hosts -Raw) -eq $backup)" }
L "BLOCKEDDONE"
