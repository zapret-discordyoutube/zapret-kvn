#!/usr/bin/env python3
"""Announces a release of the new app in the Telegram channel through the bot on CT 202 (its admin socket, route /admin/zkvn_announce; one post per channel and version, a second call says «already-announced»).
Usage: announce_release.py CHANNEL VERSION NOTES_FILE [--file INSTALLER.exe] [--file PORTABLE.zip] [--dry-run]     (dev: 0.9.0-dev41; stable: 0.9.1)
Every --file (the installer, the portable zip) is copied to the bot (its own folder, SHA-256 checked) and the post goes as ONE message (one file) or ONE album (several, owner 2026-12-21 «добавь все файлы для пользователей»), the post as the caption of the last file (max 1024 characters, bot limit); a post that went out earlier gets the files it does not carry yet as a reply (status file-attached).
Owner decision 2026-12-01: Dev builds are announced automatically, with the Russian notes and the links of the release pages."""
import hashlib
import json
import subprocess
import sys
from pathlib import Path

FILES_DIR = "/root/zapretgpt/data/zkvn_next_files"


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        while chunk := handle.read(1 << 20):
            digest.update(chunk)
    return digest.hexdigest()


def copy_to_bot(path: Path) -> None:
    """Copies the installer to the bot's folder and checks it arrived whole; the folder keeps only the newest four files (two releases of installer + portable zip)."""
    subprocess.run(["scp", "-q", str(path), f"ct202:{FILES_DIR}/{path.name}"], check=True, timeout=1800)
    out = subprocess.run(["ssh", "ct202", f"sha256sum {FILES_DIR}/{path.name}; ls -t {FILES_DIR} | tail -n +5 | while read f; do rm -f {FILES_DIR}/$f; done"], capture_output=True, check=True, timeout=300).stdout.decode().split()
    if not out or out[0] != sha256(path):
        raise SystemExit("the installer did not arrive whole on the bot: not announcing")

PAGES = {"forgejo": "https://git.zapret.moe/zapretkvn/zapret-kvn/releases/tag/v{version}", "github": "https://github.com/zapret-discordyoutube/zapret-kvn/releases/tag/v{version}"}


def main() -> int:
    argv = sys.argv[1:]; files: list[Path] = []
    while "--file" in argv:
        at = argv.index("--file"); files.append(Path(argv[at + 1])); del argv[at:at + 2]
    args = [a for a in argv if not a.startswith("--")]
    if len(args) != 3:
        print(__doc__); return 2
    channel, version, notes = args[0], args[1], Path(args[2]).read_text(encoding="utf-8")
    payload = {"channel": channel, "version": version, "notes": notes, "links": [["Страница выпуска", PAGES["forgejo"].format(version=version)]], "dry_run": "--dry-run" in sys.argv}
    for f in files:
        if not f.is_file():
            print("announcement: the file is not there:", f); return 1
    for f in files:
        copy_to_bot(f)
    if files:
        payload["files"] = [f.name for f in files]
    remote = 'curl -s --unix-socket /root/zapretgpt/data/zapretgpt-admin.sock -X POST -H "Content-Type: application/json" --data-binary @- http://localhost/admin/zkvn_announce'
    done = subprocess.run(["ssh", "-o", "ConnectTimeout=10", "ct202", remote], input=json.dumps(payload, ensure_ascii=False).encode("utf-8"), capture_output=True, timeout=120)
    try:
        reply = json.loads(done.stdout.decode("utf-8"))
    except (ValueError, UnicodeDecodeError):
        print("announcement: no usable answer:", done.stdout[:200], done.stderr[:200]); return 1
    if reply.get("error"):
        print("announcement refused:", reply["error"]); return 1
    print(f"announcement: {reply.get('status')} {reply.get('channel')} {reply.get('version')} message {reply.get('message_id', '-')} file {reply.get('file_message_id', '-')}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
