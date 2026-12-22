#!/bin/sh
# Run a PowerShell script ELEVATED on win10 (scheduled task, highest rights) and show its log when a marker line appears in it.
# Usage: tools/win10_admin_ps1.sh tools/win10_app_lifecycle.ps1 'C:\Users\privacy\kvn-run-log.txt' LIFECYCLEDONE [timeout_seconds]
# KVN_PS_ARGS="-App C:\path\ZapretKVN.exe" goes to the script (a scheduled task sees no environment variables); KVN_WIN_DIR is the folder of sync_win10.sh.
set -e
cd "$(dirname "$0")/.."
SCRIPT="$1"; LOG="$2"; MARK="$3"; LIMIT="${4:-300}"; W="${KVN_WIN_DIR:-kvn-next}"
sh tools/sync_win10.sh
scp -q "$SCRIPT" "win10:C:/Users/privacy/$W/admin_run.ps1"
cat <<PS | /root/bin/winps.sh
Remove-Item "$LOG" -ErrorAction SilentlyContinue
schtasks /Create /TN KvnAdminRun /TR "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\Users\\privacy\\$W\\admin_run.ps1 $KVN_PS_ARGS" /SC ONCE /ST 00:00 /RL HIGHEST /IT /RU privacy /F | Out-Null
schtasks /Run /TN KvnAdminRun | Out-Null
PS
i=0; step=5
until ssh win10 "findstr /C:\"$MARK\" \"$LOG\"" >/dev/null 2>&1; do i=$((i+step)); [ $i -gt "$LIMIT" ] && { echo "timed out after $LIMIT s"; break; }; sleep $step; done
scp -q "win10:$(echo "$LOG" | sed 's#\\#/#g')" /tmp/admin-ps1.log 2>/dev/null && (iconv -f utf-8 -t utf-8 -c /tmp/admin-ps1.log | cut -c1-400 | head -${5:-80})
ssh win10 'schtasks /Delete /TN KvnAdminRun /F' >/dev/null 2>&1 || true
