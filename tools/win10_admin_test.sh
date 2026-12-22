#!/bin/sh
# Run xUnit tests ELEVATED on win10 (a scheduled task with highest rights, as the app's manifest needs) and print the summary.
# For tests that need administrator rights (a scheduled task of our own, TUN under the watchdog uses its own script).
# Usage: tools/win10_admin_test.sh "FullyQualifiedName~Autostart"   (set KVN_ADMIN_ENV="A=1;B=2" to pass environment variables)
set -e
cd "$(dirname "$0")/.."
sh tools/sync_win10.sh
FILTER="$1"; W="${KVN_WIN_DIR:-kvn-next}"   # the folder of sync_win10.sh: a worktree tests itself, not the release tree
cat <<PS | /root/bin/winps.sh
\$root = "C:\\Users\\privacy\\$W"; \$log = "\$root\\admin-test.log"; \$marker = "\$root\\admin-test.done"
Remove-Item \$marker, \$log -ErrorAction SilentlyContinue
@'
Set-Location C:\\Users\\privacy\\$W\\tests\\Kvn.Tests
\$log = "C:\\Users\\privacy\\$W\\admin-test.log"
foreach (\$kv in "$KVN_ADMIN_ENV".Split(';')) { if (\$kv -match '=') { \$p = \$kv.Split('=', 2); Set-Item "env:\$(\$p[0])" \$p[1] } }
& dotnet test -nologo -v:q --filter "$FILTER" --logger "console;verbosity=normal" 2>&1 | Out-String | Set-Content \$log -Encoding UTF8
New-Item "C:\\Users\\privacy\\$W\\admin-test.done" -ItemType File -Force | Out-Null
'@ | Set-Content "\$root\\admin_test.ps1" -Encoding UTF8
schtasks /Create /TN KvnAdminTest /TR "powershell -NoProfile -ExecutionPolicy Bypass -File \$root\\admin_test.ps1" /SC ONCE /ST 00:00 /RL HIGHEST /IT /RU privacy /F | Out-Null
schtasks /Run /TN KvnAdminTest | Out-Null
PS
i=0
until ssh win10 'if exist C:\Users\privacy\'"$W"'\admin-test.done (exit 0) else (exit 1)' >/dev/null 2>&1; do i=$((i+1)); [ $i -gt 90 ] && { echo "timed out waiting for the elevated run"; exit 1; }; sleep 5; done
scp -q "win10:C:/Users/privacy/$W/admin-test.log" /tmp/admin-test.log
(iconv -f utf-8 -t cp437 /tmp/admin-test.log 2>/dev/null || cat /tmp/admin-test.log) | iconv -f utf-8 -t utf-8 -c | grep -v '^\s*$' | grep -v 'warning\|^   at \|xUnit.net' | cut -c1-500 | head -80
ssh win10 'schtasks /Delete /TN KvnAdminTest /F' >/dev/null 2>&1 || true
