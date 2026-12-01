#!/usr/bin/env python3
"""Announces a release of the new app in the Telegram channel through the bot on CT 202 (its admin socket, route /admin/zkvn_announce; one post per channel and version, a second call says «already-announced»).
Usage: announce_release.py CHANNEL VERSION NOTES_FILE [--dry-run]     (dev: 0.9.0-dev41; stable: 0.9.0)
Owner decision 2026-12-01: Dev builds are announced automatically, with the Russian notes and the links of the release pages."""
import json
import subprocess
import sys
from pathlib import Path

PAGES = {"forgejo": "https://git.zapret.moe/zapretkvn/zapret-kvn/releases/tag/v{version}", "github": "https://github.com/zapret-discordyoutube/zapret-kvn/releases/tag/v{version}"}


def main() -> int:
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if len(args) != 3:
        print(__doc__); return 2
    channel, version, notes = args[0], args[1], Path(args[2]).read_text(encoding="utf-8")
    payload = {"channel": channel, "version": version, "notes": notes, "links": [["Страница выпуска", PAGES["forgejo"].format(version=version)]], "dry_run": "--dry-run" in sys.argv}
    remote = 'curl -s --unix-socket /root/zapretgpt/data/zapretgpt-admin.sock -X POST -H "Content-Type: application/json" --data-binary @- http://localhost/admin/zkvn_announce'
    done = subprocess.run(["ssh", "-o", "ConnectTimeout=10", "ct202", remote], input=json.dumps(payload, ensure_ascii=False).encode("utf-8"), capture_output=True, timeout=120)
    try:
        reply = json.loads(done.stdout.decode("utf-8"))
    except (ValueError, UnicodeDecodeError):
        print("announcement: no usable answer:", done.stdout[:200], done.stderr[:200]); return 1
    if reply.get("error"):
        print("announcement refused:", reply["error"]); return 1
    print(f"announcement: {reply.get('status')} {reply.get('channel')} {reply.get('version')} message {reply.get('message_id', '-')}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
