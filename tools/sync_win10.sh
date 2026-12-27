#!/bin/sh
# Copy next/ to win10 (C:\Users\privacy\kvn-next; KVN_WIN_DIR names another folder, for a worktree that must not touch the release tree). tar never deletes, so the generated XAML and every source file are removed first, then sent whole.
set -e
cd "$(dirname "$0")/.."
W="${KVN_WIN_DIR:-kvn-next}"
# tar never deletes: stale sources (a moved or removed file) would still be compiled, so every source file is removed first
# The copy waits for the end of the removal: on an overloaded win10 it took longer than the 90 s given to it, went on after them and deleted the files just copied (46 of 51 in app/core, 2026-12-27)
REMOVED=$(cat <<PS | timeout 900 /root/bin/winps.sh 2>/dev/null | tr -d '\r' | grep -c "^SOURCES REMOVED" || true
New-Item -ItemType Directory -Force C:\\Users\\privacy\\$W | Out-Null
Remove-Item -Recurse -Force C:\\Users\\privacy\\$W\\app\winui\Gen -ErrorAction SilentlyContinue
Get-ChildItem C:\\Users\\privacy\\$W\\src, C:\\Users\\privacy\\$W\\tests, C:\\Users\\privacy\\$W\\app -Recurse -Include *.cs, *.json -File -ErrorAction SilentlyContinue | Where-Object { \$_.FullName -notmatch '\\\\(bin|obj)\\\\' } | Remove-Item -Force
"SOURCES REMOVED"
PS
)
[ "$REMOVED" = 1 ] || { echo "win10: the old sources were not removed in time, nothing copied"; exit 1; }
tar --exclude=bin --exclude=obj --exclude=.git -cf - . | ssh win10 "tar -xf - -C C:/Users/privacy/$W"
