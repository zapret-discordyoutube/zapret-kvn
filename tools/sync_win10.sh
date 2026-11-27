#!/bin/sh
# Copy next/ to win10 (C:\Users\privacy\kvn-next). tar never deletes, so the generated XAML folder is removed first, then sent whole.
set -e
cd "$(dirname "$0")/.."
echo 'Remove-Item -Recurse -Force C:\Users\privacy\kvn-next\app\winui\Gen -ErrorAction SilentlyContinue' | timeout 60 /root/bin/winps.sh >/dev/null 2>&1 || true
tar --exclude=bin --exclude=obj -cf - . | ssh win10 'tar -xf - -C C:/Users/privacy/kvn-next'
