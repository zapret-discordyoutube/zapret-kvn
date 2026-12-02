# The update from the REAL public feed over the real network (no GUI): an older portable build is unpacked into a clean root and kvn-packtool stage-feed does what the «Обновления» button does.
param([string]$Old = '0.9.0-dev7', [string]$OldVersion = '0.9.0.7')
$rel = "C:\Users\privacy\kvn-releases"; $base = "C:\Users\privacy\kvn-feed-e2e"
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
Expand-Archive "$rel\$Old\ZapretKVN-$Old-portable-win-x64.zip" "$base\root" -Force
Set-Location C:\Users\privacy\kvn-next\app\packtool
& dotnet run -c Release -- stage-feed "$base\root" $OldVersion 2>&1 | Where-Object { $_ -notmatch 'warning' }
"journal: " + ((Get-Content "$base\root\update\journal.json" -Raw -ErrorAction SilentlyContinue) -replace '\s+', ' ')
"stage files: " + (Get-ChildItem "$base\root\update\stage" -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count
