#!/bin/sh
# Sync next/ to win10 and run the xUnit suite there (optionally with a --filter expression); prints the summary only.
# Usage: tools/win10_test.sh ["FullyQualifiedName~LinkCorpus"]
set -e
cd "$(dirname "$0")/.."
sh tools/sync_win10.sh
FILTER=""; [ -n "$1" ] && FILTER="--filter \"$1\""
cat <<PS | /root/bin/winps.sh
Set-Location C:\\Users\\privacy\\kvn-next\\tests\\Kvn.Tests
\$out = & dotnet test -nologo -v:q $FILTER --logger "console;verbosity=normal" 2>&1 | Out-String
\$lines = \$out -split "\`r?\`n"
\$lines | Where-Object { \$_.Trim().Length -gt 0 -and \$_ -notmatch 'warning|^\s+at |NativeCommand|Тестовый запуск|Общее количество' } | Select-Object -First 80 | ForEach-Object { \$_.Substring(0, [Math]::Min(400, \$_.Length)) }
PS
