#!/bin/sh
# Copy next/ to win10 (C:\Users\privacy\kvn-next). tar never deletes, so the generated XAML and every source file are removed first, then sent whole.
set -e
cd "$(dirname "$0")/.."
# tar never deletes: stale sources (a moved or removed file) would still be compiled, so every source file is removed first
cat <<'PS' | timeout 90 /root/bin/winps.sh >/dev/null 2>&1 || true
Remove-Item -Recurse -Force C:\Users\privacy\kvn-next\app\winui\Gen -ErrorAction SilentlyContinue
Get-ChildItem C:\Users\privacy\kvn-next\src, C:\Users\privacy\kvn-next\tests, C:\Users\privacy\kvn-next\app -Recurse -Include *.cs, *.json -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | Remove-Item -Force
PS
tar --exclude=bin --exclude=obj --exclude=.git -cf - . | ssh win10 'tar -xf - -C C:/Users/privacy/kvn-next'
