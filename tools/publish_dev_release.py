#!/usr/bin/env python3
"""Signs the file list of a Dev build of the C# app with the owner-held key and publishes it as a GitHub PRE-release.

Run on CT 201 (the keys and the GitHub token live there; neither is ever printed).
  publish_dev_release.py --repo zapret-discordyoutube/zapret-kvn-next --tag v0.9.0-dev2 --dir <folder with the assets> --notes <notes.md> [--key-id kvn-2026a]

The folder holds: update-manifest.json (made by kvn-packtool), the pack file named in it, the installer named in it, the portable zip, SHA256SUMS.txt.
The release is created as a DRAFT, every asset is uploaded and checked (name, size), and only then it is published, so a client never sees a half-uploaded release.
It is always a pre-release and the tag must contain "-dev": a Dev build never goes into a stable channel.
"""
from __future__ import annotations

import argparse
import hashlib
import http.client
import json
import ssl
import sys
import urllib.parse
import urllib.request
from pathlib import Path

sys.path.insert(0, "/root/zapret-kvn/windows")
from zapret_update.sign import sign_bytes  # noqa: E402  (the same signer the Python releases use)

TOKEN_FILE = Path("/root/.config/github-api-token")
KEY_DIR = Path("/root/.config/zapret-signing")


def api(method: str, url: str, token: str, body: dict | None = None) -> dict:
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(url, data=data, method=method, headers={
        "Authorization": f"Bearer {token}", "Accept": "application/vnd.github+json", "User-Agent": "kvn-release", "Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=60) as reply:
        raw = reply.read()
    return json.loads(raw) if raw else {}


def upload(release_id: int, path: Path, token: str, repo: str) -> dict:
    name = urllib.parse.quote(path.name)
    connection = http.client.HTTPSConnection("uploads.github.com", timeout=600, context=ssl.create_default_context())
    size = path.stat().st_size
    connection.putrequest("POST", f"/repos/{repo}/releases/{release_id}/assets?name={name}")
    for key, value in (("Authorization", f"Bearer {token}"), ("Accept", "application/vnd.github+json"), ("User-Agent", "kvn-release"),
                       ("Content-Type", "application/octet-stream"), ("Content-Length", str(size))):
        connection.putheader(key, value)
    connection.endheaders()
    with path.open("rb") as handle:
        while chunk := handle.read(1 << 20):
            connection.send(chunk)
    reply = connection.getresponse()
    raw = reply.read()
    connection.close()
    if reply.status not in (200, 201):
        raise SystemExit(f"upload of {path.name} failed: HTTP {reply.status}")
    return json.loads(raw)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", required=True)
    parser.add_argument("--tag", required=True)
    parser.add_argument("--dir", required=True, type=Path)
    parser.add_argument("--notes", required=True, type=Path)
    parser.add_argument("--key-id", default="kvn-2026a")
    parser.add_argument("--no-publish", action="store_true", help="leave the release as a draft")
    args = parser.parse_args()
    if "-dev" not in args.tag:
        raise SystemExit("refused: only Dev tags (v0.9.0-devN) are published by this tool")
    folder: Path = args.dir
    manifest_path = folder / "update-manifest.json"
    raw = manifest_path.read_bytes()
    manifest = json.loads(raw)
    if manifest.get("product") != "zapret-kvn-next" or manifest.get("channel") != "dev" or manifest.get("key") != args.key_id:
        raise SystemExit("refused: the list is not zapret-kvn-next/dev or names another key")
    key_id, signature = sign_bytes(raw, KEY_DIR / f"{args.key_id}.key")
    if key_id != args.key_id:
        raise SystemExit("refused: the key file is not the key the list names")
    (folder / "update-manifest.json.sig").write_text(signature, encoding="ascii")
    print(f"signed update-manifest.json with {key_id} ({len(raw)} bytes)")

    names = {"update-manifest.json", "update-manifest.json.sig", manifest["pack"]["name"], manifest["installer"]["name"]}
    for entry, expected in ((manifest["pack"]["name"], manifest["pack"]["size"]), (manifest["installer"]["name"], manifest["installer"]["size"])):
        if (folder / entry).stat().st_size != expected:
            raise SystemExit(f"refused: {entry} does not match the size in the list")
    digest = hashlib.sha256((folder / manifest["installer"]["name"]).read_bytes()).hexdigest()
    if digest != manifest["installer"]["sha256"]:
        raise SystemExit("refused: the installer does not match the hash in the list")
    names |= {p.name for p in folder.glob("ZapretKVN-*-portable-win-x64.zip")} | {"SHA256SUMS.txt"} & {p.name for p in folder.iterdir()}

    token = TOKEN_FILE.read_text().strip()
    release = api("POST", f"https://api.github.com/repos/{args.repo}/releases", token, {
        "tag_name": args.tag, "name": args.tag.lstrip("v") + " (Dev)", "body": args.notes.read_text(encoding="utf-8"), "draft": True, "prerelease": True})
    print("draft release", release["id"])
    for name in sorted(names):
        path = folder / name
        asset = upload(release["id"], path, token, args.repo)
        if asset.get("size") != path.stat().st_size:
            raise SystemExit(f"{name}: uploaded size differs")
        print(f"uploaded {name} {path.stat().st_size}")
    if args.no_publish:
        print("left as a draft")
        return 0
    done = api("PATCH", f"https://api.github.com/repos/{args.repo}/releases/{release['id']}", token, {"draft": False, "prerelease": True})
    print("published", done["html_url"], "prerelease=", done["prerelease"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
