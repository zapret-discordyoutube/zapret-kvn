#!/bin/sh
# Sync next/ to win10 and run the xUnit suite there (optionally with a --filter expression); prints the summary only.
# KVN_WIN_BRIEF=1 hides the passed tests (a full run prints only failures and the totals).
# Usage: tools/win10_test.sh ["FullyQualifiedName~LinkCorpus"]   (KVN_WIN_ENV="A=1;B=2" sets environment variables for the run on win10)
set -e
cd "$(dirname "$0")/.."
sh tools/sync_win10.sh
FILTER=""; [ -n "$1" ] && FILTER="--filter \"$1\""
cat <<PS | /root/bin/winps.sh
Set-Location C:\\Users\\privacy\\${KVN_WIN_DIR:-kvn-next}\\tests\\Kvn.Tests
foreach (\$kv in "$KVN_WIN_ENV".Split(';')) { if (\$kv -match '=') { \$p = \$kv.Split('=', 2); Set-Item "env:\$(\$p[0])" \$p[1] } }
# into a file and not into this pipe: a server a crashed test left behind keeps a pipe open, and the run waited for it for an hour with the lock of win10 in its hands (2026-12-27)
\$file = Join-Path \$env:TEMP ("kvn-test-" + \$PID + ".log")
cmd /c "dotnet test -nologo -v:q $(printf '%s' "$FILTER" | sed 's/"/""/g') --logger ""console;verbosity=normal"" > ""\$file"" 2>&1"
\$lines = @(Get-Content \$file -Encoding UTF8); Remove-Item \$file -ErrorAction SilentlyContinue
# what a crashed run leaves behind: programs started from the temporary folders of the tests
Get-CimInstance Win32_Process | Where-Object { \$_.ExecutablePath -match '\\\\Temp\\\\kvn-' } | ForEach-Object { "left behind by a test, stopped: \$(\$_.ExecutablePath)"; Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }
\$brief = "$KVN_WIN_BRIEF" -eq '1'
\$lines | Where-Object { \$_.Trim().Length -gt 0 -and \$_ -notmatch 'warning|^\s+at |NativeCommand|Тестовый запуск|Общее количество' -and -not (\$brief -and \$_ -match '^\s+(Пройден|Пропущен) |^\[xUnit') } | Select-Object -First 80 | ForEach-Object { \$_.Substring(0, [Math]::Min(400, \$_.Length)) }
PS
