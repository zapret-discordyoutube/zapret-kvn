#!/bin/sh
# Copy next/ to win10 (C:\Users\privacy\kvn-next; KVN_WIN_DIR names another folder, for a worktree that must not touch the release tree). tar never deletes, so the generated XAML and every source file are removed first, then sent whole.
set -e
cd "$(dirname "$0")/.."
W="${KVN_WIN_DIR:-kvn-next}"
# tar never deletes: stale sources (a moved or removed file) would still be compiled, so every source file is removed first
cat <<PS | timeout 90 /root/bin/winps.sh >/dev/null 2>&1 || true
New-Item -ItemType Directory -Force C:\\Users\\privacy\\$W | Out-Null
Remove-Item -Recurse -Force C:\\Users\\privacy\\$W\\app\winui\Gen -ErrorAction SilentlyContinue
Get-ChildItem C:\\Users\\privacy\\$W\\src, C:\\Users\\privacy\\$W\\tests, C:\\Users\\privacy\\$W\\app -Recurse -Include *.cs, *.json -File -ErrorAction SilentlyContinue | Where-Object { \$_.FullName -notmatch '\\\\(bin|obj)\\\\' } | Remove-Item -Force
PS
tar --exclude=bin --exclude=obj --exclude=.git -cf - . | ssh win10 "tar -xf - -C C:/Users/privacy/$W"
