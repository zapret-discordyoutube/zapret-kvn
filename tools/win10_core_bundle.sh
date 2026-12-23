#!/bin/sh
# Rebuild the core bundle on win10 after a change of a core patch or of the lock, and put the changed files into the two folders the
# pack and the tests take the cores from (kvn-next-core-min, kvn-next-core). The previous files stay in kvn-core-backup-<time>.
# The Go tests of the patches run inside the build (build_singbox_front.py). Takes 5-15 minutes; the log is C:\Users\privacy\kvn-core-bundle.log.
set -e
cd "$(dirname "$0")/.."
# KVN_WIN_DIR: another tree folder on win10 (default kvn-next); KVN_CORE_DIRS: other folders to put the cores into (comma-separated; a folder that is absent starts as a copy of kvn-next-core-min)
sh tools/sync_win10.sh
STAMP=$(date +%Y%m%d-%H%M)
scp -q tools/win10_core_bundle.ps1 "win10:C:/Users/privacy/kvn-core-bundle.ps1"
# the exit code of a pipe is that of `tr`: the last line of the script decides
OUT=$(mktemp)
ssh win10 "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\Users\\privacy\\kvn-core-bundle.ps1 -Stamp $STAMP -Tree ${KVN_WIN_DIR:-kvn-next} -Targets ${KVN_CORE_DIRS:-kvn-next-core-min,kvn-next-core}" | tr -d '\r' | tee "$OUT"
if grep -q "^BUNDLE OK" "$OUT"; then rm -f "$OUT"; else rm -f "$OUT"; exit 1; fi
