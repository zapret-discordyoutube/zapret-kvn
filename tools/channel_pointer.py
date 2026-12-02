#!/usr/bin/env python3
"""Builds and signs the channel POINTER of the update system v2 (docs/design/update-system-v2.md).

Run on CT 201 (the owner-held key lives there; it is never printed).
  channel_pointer.py --channel dev --version 0.9.0.13 --mirror https://host/o/r/releases/download/v0.9.0-dev13/ [--mirror ...]
                     [--withdrawn 0.9.0.11 ...] [--rollout 100] [--issued UNIX] --out <folder>

writes <folder>/<channel>.json and <folder>/<channel>.json.sig. `issued` (unix seconds) only grows: a client refuses an older pointer than the newest it has seen.
The pointer says WHICH version is newest and WHERE its files are; the signed list (update-manifest.json) still decides what is believed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))   # tools/zapret_update: the signer lives in next/ now (the Python tree is going away)
from zapret_update.sign import sign_bytes  # noqa: E402  (the same signer the Python releases use; to be moved into next/ before the Python code is archived)

KEY_DIR = Path("/root/.config/zapret-signing")
PRODUCTS = {"dev": "zapret-kvn-next", "stable": "zapret-kvn"}
VERSION = re.compile(r"^\d{1,6}(?:\.\d{1,6}){1,3}$")


def build(channel: str, version: str, mirrors: list[str], withdrawn: list[str], rollout: int, issued: int, key_id: str, notes: Path | None = None) -> bytes:
    if channel not in PRODUCTS:
        raise SystemExit("refused: the channel is dev or stable")
    if not VERSION.match(version) or any(not VERSION.match(v) for v in withdrawn):
        raise SystemExit("refused: a version is not four numbers")
    if not mirrors or any(not m.startswith("https://") or not m.endswith("/") for m in mirrors):
        raise SystemExit("refused: a mirror is an https address ending with /")
    if not 0 <= rollout <= 100:
        raise SystemExit("refused: rollout is 0..100")
    body = {"schema": 1, "product": PRODUCTS[channel], "channel": channel, "version": version, "issued": issued, "manifest": "update-manifest.json",
            "mirrors": mirrors, "withdrawn": withdrawn, "rollout": rollout, "key": key_id}
    if notes is not None:   # the notes are published as an asset; the pointer carries their hash, so the text a client shows is signed too
        body["notes"] = "release-notes.md"
        body["notes_sha256"] = hashlib.sha256(notes.read_bytes()).hexdigest()
    return (json.dumps(body, indent=2, ensure_ascii=False) + "\n").encode("utf-8")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--channel", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--mirror", action="append", required=True)
    parser.add_argument("--withdrawn", action="append", default=[])
    parser.add_argument("--rollout", type=int, default=100)
    parser.add_argument("--issued", type=int, default=0)
    parser.add_argument("--notes", type=Path, help="the Russian release notes (published as release-notes.md)")
    parser.add_argument("--key-id", default="kvn-2026a")
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    raw = build(args.channel, args.version, args.mirror, args.withdrawn, args.rollout, args.issued or int(time.time()), args.key_id, args.notes)
    key_id, signature = sign_bytes(raw, KEY_DIR / f"{args.key_id}.key")
    if key_id != args.key_id:
        raise SystemExit("refused: the key file is not the key the pointer names")
    args.out.mkdir(parents=True, exist_ok=True)
    (args.out / f"{args.channel}.json").write_bytes(raw)
    (args.out / f"{args.channel}.json.sig").write_text(signature, encoding="ascii")
    print(f"signed {args.channel}.json with {key_id} ({len(raw)} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
