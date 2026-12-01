#!/usr/bin/env python3
"""Deletes ONE old dev release of the new app (the release object with its assets, and its tag) from GitHub and Forgejo.
Owner 2026-12-01: "release a new dev build, deleting the old one".

Guards (a mistake here cannot take the update channel away from anyone):
  - only dev tags `v0.9.0-devNN`: never a stable release, never anything else;
  - `--newer` names a NEWER dev release that must already exist on the same host (the pointer names it after a normal release),
    and the tag to delete must be older than it;
  - `--dry-run` only says what would be deleted.
Usage: delete_release.py --tag v0.9.0-dev37 --newer v0.9.0-dev38 [--hosts github,forgejo] [--dry-run]
"""
import argparse
import re
import sys
import urllib.error
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from publish_release import HOSTS, Host  # noqa: E402

DEV = re.compile(r"^v0\.9\.0-dev(\d+)$")


def number(tag: str) -> int:
    match = DEV.match(tag)
    if not match:
        raise SystemExit(f"refused: {tag!r} is not a dev tag of the new app (v0.9.0-devNN)")
    return int(match.group(1))


def main() -> int:
    parser = argparse.ArgumentParser(); parser.add_argument("--tag", required=True); parser.add_argument("--newer", required=True); parser.add_argument("--hosts", default="github,forgejo"); parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    if number(args.tag) >= number(args.newer):
        raise SystemExit("refused: the release to delete must be older than --newer")
    for name in [h for h in args.hosts.split(",") if h]:
        host = Host(name)
        try:
            host.call("GET", f"/repos/{host.repo}/releases/tags/{args.newer}")
        except urllib.error.HTTPError as error:
            raise SystemExit(f"refused: {name}: the newer release {args.newer} is not there (HTTP {error.code}); nothing is deleted") from None
        try:
            old = host.call("GET", f"/repos/{host.repo}/releases/tags/{args.tag}")
        except urllib.error.HTTPError as error:
            print(f"{name}: {args.tag} is not there (HTTP {error.code}); nothing to delete"); continue
        assets = len(old.get("assets", [])) if isinstance(old, dict) else 0
        if args.dry_run:
            print(f"{name}: would delete release {args.tag} (id {old['id']}, {assets} assets) and its tag; newer {args.newer} exists"); continue
        host.call("DELETE", f"/repos/{host.repo}/releases/{old['id']}")
        tag_path = f"/repos/{host.repo}/git/refs/tags/{args.tag}" if name == "github" else f"/repos/{host.repo}/tags/{args.tag}"
        try:
            host.call("DELETE", tag_path)
        except urllib.error.HTTPError as error:
            print(f"{name}: release deleted, the tag stayed (HTTP {error.code})"); continue
        print(f"{name}: deleted release {args.tag} ({assets} assets) and its tag")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
