#!/bin/sh
# Sync, build the app on win10, then run one GUI script through the interactive session (WinUI needs session 1).
# Usage: tools/win10_build_and_run.sh tools/win10_window_memory.ps1 'C:\Users\privacy\kvn-winmem-log.txt' WINMEMDONE [timeout]
set -e
cd "$(dirname "$0")/.."
sh tools/sync_win10.sh >/dev/null 2>&1
/root/bin/winps.sh < tools/win10_build_app.ps1 | tail -3
sh tools/win10_admin_ps1.sh "$1" "$2" "$3" "${4:-300}"
