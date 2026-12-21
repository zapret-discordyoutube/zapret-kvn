#!/bin/sh
# One command for a Dev release, from the committed tree to a published, proven build (the steps were separate commands, each waiting for the previous one and for me):
#   sync -> fast tests (+ an optional extra filter) -> pack on win10 -> copy the 5 files to CT 201 -> publish both hosts -> remove the copy -> self-update proof of PREVIOUS -> THIS in the background (log /tmp/release-VERSION.proof.log)
# Usage: [SKIP_TESTS=1] [LIGHT=1] tools/release_dev.sh 0.9.31-dev1 [extra xunit filter for the area that changed]   (notes: docs/release/0.9.31-dev1-notes.md; the old line 0.9.0-devNN reads devNN-notes.md)
#   LIGHT=1: a light release (the pack and the signed list only, no installer and no portable zip: a quarter of the upload); only when every client in use already reads such a list (Dev 23 and later)   (needs docs/release/devNN-notes.md, a clean commit of what is to be released)
set -e
cd "$(dirname "$0")/.."
VER="$1"; EXTRA="$2"; [ -n "$VER" ] || { echo "usage: release_dev.sh 0.9.0-devNN [extra filter]"; exit 2; }
# Dev builds are numbered after the NEXT stable (owner 2026-12-07: «bring dev up to stable, otherwise dev turns out to be older than stable»): 0.9.31-dev1 is file version 0.9.31.1, newer than
# the stable 0.9.30 (0.9.30.0); the old line 0.9.0-devNN stopped at dev44. The first build of a new base proves the update from the last Dev of the previous base (PREV_DEV, default 0.9.0-dev44).
N="${VER##*-dev}"; BASE="${VER%-dev*}"; ASM="$BASE.$N"
if [ "$N" -gt 1 ]; then PREV="$BASE-dev$((N - 1))"; PREVASM="$BASE.$((N - 1))"; else PREV="${PREV_DEV:-0.9.0-dev44}"; PREVASM="$(echo "$PREV" | sed 's/-dev/./')"; fi
if [ "$BASE" = "0.9.0" ]; then NOTES="docs/release/dev${N}-notes.md"; else NOTES="docs/release/${VER}-notes.md"; fi; LOG="/tmp/release-$VER.log"
[ -f "$NOTES" ] || { echo "missing $NOTES"; exit 2; }
[ -z "$(git status --porcelain)" ] || { echo "the tree is not committed: release what is committed"; git status --short | head; exit 2; }
T0=$(date +%s); step() { echo "[$(( $(date +%s) - T0 )) s] $1"; }
if [ -z "$SKIP_TESTS" ]; then
step "sync + fast tests"
sh tools/win10_test_fast.sh > "$LOG.tests" 2>&1 || true
grep -E "Всего|Пройдено|Не пройдено" "$LOG.tests" | sort -u
if grep -q "\[FAIL\]" "$LOG.tests"; then echo "FAILED tests:"; grep "\[FAIL\]" "$LOG.tests" | sort -u; exit 3; fi
else step "sync only (SKIP_TESTS: the suite of this exact commit was run just now)"; sh tools/sync_win10.sh >/dev/null 2>&1; fi
if [ -n "$EXTRA" ]; then sh tools/win10_test.sh "$EXTRA" > "$LOG.extra" 2>&1 || true; grep -E "Всего|Пройдено|Не пройдено" "$LOG.extra" | sort -u; grep -q "\[FAIL\]" "$LOG.extra" && { echo "FAILED (extra filter)"; grep "\[FAIL\]" "$LOG.extra" | sort -u; exit 3; }; fi
step "pack on win10"
ssh win10 "powershell -NoProfile -ExecutionPolicy Bypass -File C:\\Users\\privacy\\kvn-next\\tools\\win10_pack.ps1 -Version $VER ${LIGHT:+-Light}" > "$LOG.pack" 2>&1
ssh win10 'type C:\Users\privacy\kvn-next\dist\pack.log' 2>/dev/null | iconv -f cp866 -t utf-8 -c | tr -d "\r" | grep -q "^.* OK$" || { echo "PACK FAILED"; ssh win10 'type C:\Users\privacy\kvn-next\dist\pack.log' | iconv -f cp866 -t utf-8 | grep -i "FAILED\|error CS" | head -5; exit 4; }
step "copy the files"
DIR="/root/kvn-pub/$VER"; rm -rf "$DIR"; mkdir -p "$DIR"
FILES="package-$ASM.pack update-manifest.json"; [ -n "$LIGHT" ] || FILES="$FILES SHA256SUMS.txt ZapretKVN-$VER-portable-win-x64.zip ZapretKVN-Setup-$VER.exe"
for f in $FILES; do scp -q "win10:C:/Users/privacy/kvn-releases/$VER/$f" "$DIR/" & done; wait
step "publish"
python3 tools/publish_release.py --channel dev --tag "v$VER" --dir "$DIR" --notes "$NOTES" | tail -6
INSTALLER="$DIR/ZapretKVN-Setup-$VER.exe"; if [ -n "$NO_ANNOUNCE" ]; then echo "(NO_ANNOUNCE: no post in the channel)"; elif [ -f "$INSTALLER" ]; then PORTABLE="$DIR/ZapretKVN-$VER-portable-win-x64.zip"; if [ -f "$PORTABLE" ]; then python3 tools/announce_release.py dev "$VER" "$NOTES" --file "$INSTALLER" --file "$PORTABLE"; else python3 tools/announce_release.py dev "$VER" "$NOTES" --file "$INSTALLER"; fi; else python3 tools/announce_release.py dev "$VER" "$NOTES"; fi || echo "(the announcement in the channel failed: send it by hand with tools/announce_release.py; the release itself is published)"
rm -rf "$DIR"
step "published; the self-update proof $PREV -> $VER runs in the background (/tmp/release-$VER.proof.log)"
sed -i "s/\$Old = '[^']*', \[string\]\$ExpectVersion = '[^']*'/\$Old = '$PREV', [string]\$ExpectVersion = '$ASM'/" tools/win10_auto_update_real.ps1
nohup sh tools/win10_admin_ps1.sh tools/win10_auto_update_real.ps1 'C:\Users\privacy\kvn-auto-update-log.txt' AUTOUPDATEDONE 420 > "/tmp/release-$VER.proof.log" 2>&1 &
step "done"
