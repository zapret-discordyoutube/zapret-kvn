#!/bin/sh
# One command for a STABLE release of the new app, from the committed tree to a published release (the pointer `zapret-kvn/stable.json` on both hosts; the release object is a pre-release on purpose, see publish_release.py):
#   sync -> fast tests -> pack on win10 (the FULL pack: the installer, which also makes a portable copy; the bridge embeds the installer) -> copy the files to CT 201 -> publish both hosts -> remove the copy
# Usage: [SKIP_TESTS=1] tools/release_stable.sh 0.9.2      (needs docs/release/stable-0.9.1-notes.md and a clean commit)
# NEVER set MAKE_LATEST by habit: it makes the release the repository's `releases/latest`, which the old Python apps read; while the bridge v0.8.146 is latest that strands them
# (incidents 2026-12-04 with 0.9.17 and 2026-12-19 with 0.9.55). The switch is refused unless the owner has ended the bridge and KVN_BRIDGE_ENDED_BY_OWNER=1 says so.
# It does NOT announce in Telegram: the first stable post belongs to the moment the bridge release goes live (owner decision 2026-12-01), then `tools/announce_release.py stable 0.9.1 <notes> --file <dir>/ZapretKVN-Setup-0.9.1.exe`.
set -e
cd "$(dirname "$0")/.."
VER="$1"; [ -n "$VER" ] || { echo "usage: release_stable.sh 0.9.1"; exit 2; }
case "$VER" in *-*) echo "a stable version has no suffix"; exit 2;; esac
[ -z "$MAKE_LATEST" ] || [ -n "$KVN_BRIDGE_ENDED_BY_OWNER" ] || { echo "MAKE_LATEST refused: old Python apps read releases/latest (the bridge v0.8.146). Only the owner ends the bridge: KVN_BRIDGE_ENDED_BY_OWNER=1"; exit 2; }
ASM="$VER.0"; [ "$(echo "$VER" | tr -cd . | wc -c)" -ge 3 ] && ASM="$VER"; NOTES="docs/release/stable-$VER-notes.md"; LOG="/tmp/release-stable-$VER.log"
[ -f "$NOTES" ] || { echo "missing $NOTES"; exit 2; }
[ -z "$(git status --porcelain)" ] || { echo "the tree is not committed: release what is committed"; git status --short | head; exit 2; }
T0=$(date +%s); step() { echo "[$(( $(date +%s) - T0 )) s] $1"; }
# the core of the package is built apart from the app (tools/win10_core_bundle.sh); 1.0.41-1.1.0 went out with a core two days old and without its new patches
scp -q "win10:C:/Users/privacy/kvn-next-core-min/sing-box.build.json" "$LOG.core.json" && python3 -I tools/cores/scripts/check_packaged_core.py "$LOG.core.json" || exit 3
if [ -z "$SKIP_TESTS" ]; then
step "sync + fast tests"
sh tools/win10_test_fast.sh > "$LOG.tests" 2>&1 || true
grep -E "Всего|Пройдено|Не пройдено" "$LOG.tests" | sort -u
# every form a failure is printed in: the brief output of win10_test.sh hides the [FAIL] lines of xUnit, and 1.0.29 went on to the pack with «Не пройдено: 1» (2026-12-27, stopped by hand before anything was public)
if grep -qE "\[FAIL\]|^ *Не пройден |Не пройдено: *[1-9]|Сбой тестового запуска|Failed: *[1-9]" "$LOG.tests"; then echo "FAILED tests:"; grep -E "\[FAIL\]|^ *Не пройден " "$LOG.tests" | sort -u; exit 3; fi
# many skipped = the data of a whole group is gone (25 tests of the updater were skipped after a pack that was stopped half way, 2026-12-27); a usual run on win10 skips 7
SKIPPED=$(tr -d '\r' < "$LOG.tests" | sed -nE 's/^ *Пропущено: *([0-9]+).*/\1/p' | tail -1); [ "${SKIPPED:-0}" -le 12 ] || { echo "TOO MANY TESTS SKIPPED ($SKIPPED): their data is missing on win10 (dist\\stage of the last pack, kvn-updater-data, kvn-golden, kvn-zapret-src)"; exit 3; }
# no totals line = the tests never ran (a failed sync, a build error): that is not «no failures» (0.9.11 was published once that way, 2026-12-03)
grep -q "Всего тестов" "$LOG.tests" || { echo "TESTS DID NOT RUN:"; head -20 "$LOG.tests"; exit 3; }
else step "sync only (SKIP_TESTS)"; sh tools/sync_win10.sh >/dev/null 2>&1; fi
step "pack on win10 (full)"
ssh win10 "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\Users\\privacy\\kvn-next\\tools\\win10_pack.ps1 -Version $VER" > "$LOG.pack" 2>&1
ssh win10 'type C:\Users\privacy\kvn-next\dist\pack.log' 2>/dev/null | iconv -f cp866 -t utf-8 -c | tr -d "\r" | grep -q "^.* OK$" || { echo "PACK FAILED"; ssh win10 'type C:\Users\privacy\kvn-next\dist\pack.log' | iconv -f cp866 -t utf-8 | grep -i "FAILED\|error CS" | head -5; exit 4; }
step "copy the files"
DIR="/root/kvn-pub/$VER"; rm -rf "$DIR"; mkdir -p "$DIR"
for f in package-$ASM.pack update-manifest.json SHA256SUMS.txt ZapretKVN-Setup-$VER.exe; do scp -q "win10:C:/Users/privacy/kvn-releases/$VER/$f" "$DIR/" & done; wait
# `wait` does not report a failed copy: 0.9.45 (2026-12-17) was copied onto a full disk, every file cut at 200 KB, and only the publisher's size check stopped it
( cd "$DIR" && sha256sum -c --quiet SHA256SUMS.txt ) || { echo "COPY FAILED: the files do not match SHA256SUMS.txt (full disk?)"; df -h "$DIR" | tail -1; exit 6; }
grep -Eq '"product": *"zapret-kvn"' "$DIR/update-manifest.json" && grep -Eq '"channel": *"stable"' "$DIR/update-manifest.json" || { echo "the signed list is not a stable list: refusing"; exit 5; }
step "publish"
# the publisher's own exit status decides: a pipe into tail used to hide a refusal and the script said «published» (0.9.45, 2026-12-17)
if ! python3 tools/publish_release.py --channel stable --tag "v$VER" --dir "$DIR" --notes "$NOTES" ${MAKE_LATEST:+--make-latest} > "$LOG.publish" 2>&1; then tail -8 "$LOG.publish"; echo "PUBLISH REFUSED: nothing new is public"; exit 7; fi
tail -8 "$LOG.publish"
step "published (no Telegram post: it comes with the bridge); the files stay in $DIR for the bridge"
