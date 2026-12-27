#!/usr/bin/env python3
"""Publishes a release of the C# app on either channel (docs/design/update-system-v2.md). Replaces publish_dev_release.py once the first release has gone out through it.

Run on CT 201 (the keys and tokens live there; none is ever printed).
  publish_release.py --channel dev|stable --tag v0.9.0-devN --dir <folder with the files> --notes <notes.md> [--hosts github,forgejo] [--dry-run]

The folder holds what kvn-packtool and win10_pack.ps1 made: update-manifest.json, the pack, the installer, SHA256SUMS.txt.
Order (a client must never see a pointer to files that are not there):
  1. sign the list, check sizes and hashes, build release-notes.md and the signed pointer;
  2. on every host: create a DRAFT release, upload every asset, check it, publish it (a Dev release is a PRE-release: `releases/latest`, which the Python app reads, skips it);
  3. check every asset over its public download address;
  4. only then push the pointer to the branch `update-channels` of every host that holds the files, and check the public pointer address.
--dry-run does steps 1 only, into <folder>/out, and uploads nothing.
"""
from __future__ import annotations

import argparse
import hashlib
import http.client
import json
import os
import shutil
import ssl
import stat
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from channel_pointer import KEY_DIR, PRODUCTS, build as build_pointer  # noqa: E402
from zapret_update.sign import sign_bytes  # noqa: E402

BRANCH = "update-channels"
HOSTS = {
    "github": {"web": "https://github.com", "api": "https://api.github.com", "raw": "https://raw.githubusercontent.com/{repo}/" + BRANCH + "/", "repo": "zapret-discordyoutube/zapret-kvn",
               "token": Path("/root/.config/github-api-token")},
    "forgejo": {"web": "https://git.zapret.moe", "api": "https://git.zapret.moe/api/v1", "raw": "https://git.zapret.moe/{repo}/raw/branch/" + BRANCH + "/", "repo": "zapretkvn/zapret-kvn",
                "token": Path("/root/.config/forgejo/zapret-kvn-release-token")},
}


def die(text: str) -> "None":
    raise SystemExit("refused: " + text)


class Host:
    def __init__(self, name: str) -> None:
        self.name = name
        self.cfg = HOSTS[name]
        self.repo = self.cfg["repo"]
        self.token = self.cfg["token"].read_text().strip()

    def download_base(self, tag: str) -> str:
        return f"{self.cfg['web']}/{self.repo}/releases/download/{tag}/"

    def pointer_base(self) -> str:
        return self.cfg["raw"].format(repo=self.repo)

    def call(self, method: str, path: str, body: dict | None = None) -> dict | list:
        data = json.dumps(body).encode() if body is not None else None
        headers = {"Authorization": f"Bearer {self.token}" if self.name == "github" else f"token {self.token}", "Accept": "application/json", "User-Agent": "kvn-release", "Content-Type": "application/json"}
        with urllib.request.urlopen(urllib.request.Request(self.cfg["api"] + path, data=data, method=method, headers=headers), timeout=120) as reply:
            raw = reply.read()
        return json.loads(raw) if raw else {}

    def upload(self, release: dict, path: Path) -> None:
        """Streams one file: GitHub takes the raw body at uploads.github.com, Forgejo a multipart form field `attachment`."""
        size = path.stat().st_size
        if self.name == "github":
            conn = http.client.HTTPSConnection("uploads.github.com", timeout=900, context=ssl.create_default_context())
            conn.putrequest("POST", f"/repos/{self.repo}/releases/{release['id']}/assets?name={urllib.parse.quote(path.name)}")
            for k, v in (("Authorization", f"Bearer {self.token}"), ("Accept", "application/vnd.github+json"), ("User-Agent", "kvn-release"), ("Content-Type", "application/octet-stream"), ("Content-Length", str(size))):
                conn.putheader(k, v)
            conn.endheaders()
            with path.open("rb") as h:
                while chunk := h.read(1 << 20):
                    conn.send(chunk)
        else:
            boundary = uuid.uuid4().hex
            head = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"attachment\"; filename=\"{path.name}\"\r\nContent-Type: application/octet-stream\r\n\r\n").encode()
            tail = f"\r\n--{boundary}--\r\n".encode()
            parsed = urllib.parse.urlparse(self.cfg["web"])
            conn = http.client.HTTPSConnection(parsed.netloc, timeout=900, context=ssl.create_default_context())
            conn.putrequest("POST", f"/api/v1/repos/{self.repo}/releases/{release['id']}/assets?name={urllib.parse.quote(path.name)}")
            for k, v in (("Authorization", f"token {self.token}"), ("User-Agent", "kvn-release"), ("Content-Type", f"multipart/form-data; boundary={boundary}"), ("Content-Length", str(len(head) + size + len(tail)))):
                conn.putheader(k, v)
            conn.endheaders()
            conn.send(head)
            with path.open("rb") as h:
                while chunk := h.read(1 << 20):
                    conn.send(chunk)
            conn.send(tail)
        reply = conn.getresponse()
        text = reply.read()
        conn.close()
        if reply.status not in (200, 201):
            raise RuntimeError(f"{self.name}: upload of {path.name} failed: HTTP {reply.status}")
        got = json.loads(text)
        if got.get("size") != size:
            raise RuntimeError(f"{self.name}: {path.name}: uploaded size {got.get('size')} differs from {size}")


def askpass_env(host: Host) -> tuple[dict, str]:
    """git asks a script for the user name and the token: the token never appears on a command line or in a log."""
    tmp = tempfile.mkdtemp(prefix="kvn-askpass-")
    script = Path(tmp) / "askpass.sh"
    script.write_text('#!/bin/sh\ncase "$1" in *sername*) echo x-access-token ;; *) echo "$KVN_GIT_TOKEN" ;; esac\n')
    script.chmod(stat.S_IRWXU)
    env = dict(os.environ, GIT_ASKPASS=str(script), GIT_TERMINAL_PROMPT="0", KVN_GIT_TOKEN=host.token, GIT_CONFIG_GLOBAL="/dev/null")
    return env, tmp


def version_key(version: str) -> tuple[int, ...]:
    return tuple(int(part) for part in version.split("."))


def refuse_downgrade(current: str | None, new: str, allow: bool) -> None:
    """A pointer older than the one on the branch is never pushed by accident. On 2026-12-02 a publish script that had hung on a stalled upload outlived its session and, hours later, pushed its stale 0.9.2.0
    pointer on top of 0.9.3.0: every client was told the older version until the next release. A deliberate rollback says so with --allow-downgrade; the same version again (a re-issue with another rollout or
    withdrawn list) is fine."""
    if current is None or allow:
        return
    if version_key(new) < version_key(current):
        raise RuntimeError(f"the branch already points at {current}; refusing to move it back to {new} (a deliberate rollback needs --allow-downgrade)")


def push_pointer(host: Host, channel: str, files: dict[str, bytes], message: str, allow_downgrade: bool = False) -> str:
    """One commit on the orphan branch `update-channels`: the four pointer files of the channels. Returns the commit sha."""
    env, tmp = askpass_env(host)
    work = Path(tempfile.mkdtemp(prefix="kvn-pointer-"))
    url = f"{host.cfg['web']}/{host.repo}.git"
    try:
        def git(*args: str, check: bool = True) -> subprocess.CompletedProcess:
            return subprocess.run(["git", "-C", str(work), *args], env=env, check=check, capture_output=True, text=True, timeout=300)
        git("init", "-q")
        git("config", "user.name", "Zapret KVN release")
        git("config", "user.email", "release@zapret.moe")
        fetched = git("fetch", "-q", "--depth", "1", url, BRANCH, check=False)
        if fetched.returncode == 0:
            git("checkout", "-q", "-B", BRANCH, "FETCH_HEAD")
            current_file = work / f"{channel}.json"
            if current_file.exists():
                refuse_downgrade(json.loads(current_file.read_text(encoding="utf-8")).get("version"), json.loads(files[f"{channel}.json"])["version"], allow_downgrade)
        else:
            git("checkout", "-q", "--orphan", BRANCH)
        for name, data in files.items():
            (work / name).write_bytes(data)
        git("add", "-A")
        git("commit", "-q", "-m", message)
        git("push", "-q", url, f"HEAD:refs/heads/{BRANCH}")
        return git("rev-parse", "HEAD").stdout.strip()
    except subprocess.CalledProcessError as exc:
        raise RuntimeError(f"{host.name}: git failed: {exc.stderr.strip()[:300]}") from None
    finally:
        shutil.rmtree(work, ignore_errors=True)
        shutil.rmtree(tmp, ignore_errors=True)


def head_of_pointer_branch(host: Host) -> str | None:
    try:
        ref = host.call("GET", f"/repos/{host.repo}/git/ref/heads/{BRANCH}" if host.name == "github" else f"/repos/{host.repo}/git/refs/heads/{BRANCH}")
        item = ref[0] if isinstance(ref, list) else ref
        return item["object"]["sha"]
    except (urllib.error.HTTPError, IndexError, KeyError):
        return None


def public_size(url: str) -> int:
    # A broken connection is asked again, an answer never is: the file host of GitHub cut about every third TLS start from here (2026-12-27), and one cut in six files left a complete copy out of the pointer.
    request = urllib.request.Request(url, method="HEAD", headers={"User-Agent": "kvn-release"})
    for left in range(5, -1, -1):
        try:
            with urllib.request.urlopen(request, timeout=120) as reply:
                return int(reply.headers.get("Content-Length", "-1"))
        except urllib.error.HTTPError:
            raise
        except (urllib.error.URLError, OSError):
            if left == 0:
                raise
            time.sleep(3)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--channel", required=True, choices=sorted(PRODUCTS))
    parser.add_argument("--tag", required=True)
    parser.add_argument("--dir", required=True, type=Path)
    parser.add_argument("--notes", required=True, type=Path)
    parser.add_argument("--hosts", default="github,forgejo")
    parser.add_argument("--rollout", type=int, default=100)
    parser.add_argument("--withdrawn", action="append", default=[])
    parser.add_argument("--key-id", default="kvn-2026a")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--make-latest", action="store_true", help="STABLE only: publish as a normal release that becomes the repository's latest (the bridge is over); without it every release of the new app is a pre-release so that releases/latest stays the Python bridge")
    parser.add_argument("--allow-downgrade", action="store_true", help="a deliberate rollback: let the pointer move to an OLDER version than the branch holds (never needed for a normal release)")
    parser.add_argument("--pointer-only", action="store_true", help="re-issue the pointer of an already published release (rollout, withdrawn versions): the folder needs only update-manifest.json and release-notes.md is taken from --notes")
    args = parser.parse_args()

    dev_tag = "-dev" in args.tag
    if (args.channel == "dev") != dev_tag:
        die("a Dev release has a -dev tag and a stable release has none")
    folder: Path = args.dir
    raw = (folder / "update-manifest.json").read_bytes()
    manifest = json.loads(raw)
    if manifest.get("product") != PRODUCTS[args.channel] or manifest.get("channel") != args.channel or manifest.get("key") != args.key_id:
        die("the list is not the product/channel of this release or names another key")
    version = manifest["version"]
    key_id, signature = sign_bytes(raw, KEY_DIR / f"{args.key_id}.key")
    if key_id != args.key_id:
        die("the key file is not the key the list names")
    (folder / "update-manifest.json.sig").write_text(signature, encoding="ascii")
    if not args.pointer_only:
        installer = manifest.get("installer")   # a LIGHT release (clients from Dev 23 on) has the file pack and the signed list only
        for entry in [manifest["pack"]] + ([installer] if installer else []):
            if (folder / entry["name"]).stat().st_size != entry["size"]:
                die(f"{entry['name']} does not match the size in the list")
        if installer and hashlib.sha256((folder / installer["name"]).read_bytes()).hexdigest() != installer["sha256"]:
            die("the installer does not match the hash in the list")
    notes_copy = folder / "release-notes.md"
    shutil.copyfile(args.notes, notes_copy)
    names = {"update-manifest.json", "update-manifest.json.sig", "release-notes.md", manifest["pack"]["name"]} | ({manifest["installer"]["name"]} if manifest.get("installer") else set())
    names |= {"SHA256SUMS.txt"} & {p.name for p in folder.iterdir()}
    print("light release (no installer): the files of the pack and the signed list only" if not manifest.get("installer") else "full release (with the installer)")
    hosts = [Host(n) for n in args.hosts.split(",")]
    issued = int(time.time())
    pointer_raw = build_pointer(args.channel, version, [h.download_base(args.tag) for h in hosts], args.withdrawn, args.rollout, issued, args.key_id, notes_copy)
    _, pointer_sig = sign_bytes(pointer_raw, KEY_DIR / f"{args.key_id}.key")
    print(f"signed update-manifest.json and the {args.channel} pointer for {version} with {args.key_id}; {len(names)} assets; hosts {[h.name for h in hosts]}")
    if args.dry_run:
        out = folder / "out"
        out.mkdir(exist_ok=True)
        (out / f"{args.channel}.json").write_bytes(pointer_raw)
        (out / f"{args.channel}.json.sig").write_text(pointer_sig, encoding="ascii")
        print("dry run: pointer written to", out, "nothing uploaded")
        return 0

    # EVERY release of the new app is a pre-release object, stable too: `releases/latest` of this repository is what the OLD Python apps read, and it must stay the Python line (the bridge) until the owner says otherwise. The new app never reads `latest`, it reads the signed pointer.
    prerelease = not (args.make_latest and args.channel == "stable")   # the bridge ends only when the owner says so (2026-12-02): then the stable release IS the latest one
    kind = "Dev" if args.channel == "dev" else "stable"
    body = args.notes.read_text(encoding="utf-8")
    def publish_host(host: Host) -> bool:
        if args.pointer_only:   # the files are already there: check them, publish nothing new
            try:
                for name in sorted(names):
                    public_size(host.download_base(args.tag) + urllib.parse.quote(name))
                return True
            except Exception as exc:
                print(f"{host.name}: the release is not reachable ({exc}); left out of the pointer")
                return False
        try:
            target = head_of_pointer_branch(host) or host.call("GET", f"/repos/{host.repo}")["default_branch"]
            release = host.call("POST", f"/repos/{host.repo}/releases", {"tag_name": args.tag, "target_commitish": target, "name": f"{version} ({kind})", "body": body, "draft": True, "prerelease": prerelease})
            for name in sorted(names):
                host.upload(release, folder / name)
                print(f"{host.name}: uploaded {name} {(folder / name).stat().st_size}")
            host.call("PATCH", f"/repos/{host.repo}/releases/{release['id']}", {"draft": False, "prerelease": prerelease, **({"make_latest": "true"} if host.name == "github" and not prerelease else {})})
            for name in sorted(names):
                want = (folder / name).stat().st_size
                got = public_size(host.download_base(args.tag) + urllib.parse.quote(name))
                if got != want:
                    raise RuntimeError(f"{host.name}: public {name} is {got} bytes, expected {want}")
            print(f"{host.name}: published and every asset is reachable at its public address")
            return True
        except Exception as exc:   # a host that cannot take the files is left out of the pointer, never half-listed
            print(f"{host.name}: NOT published ({exc})")
            return False

    # both hosts take the files AT THE SAME TIME (the upload to one host used to wait for the other); the pointer comes only after every host has answered
    from concurrent.futures import ThreadPoolExecutor
    with ThreadPoolExecutor(max_workers=len(hosts)) as pool:
        done = list(pool.map(publish_host, hosts))
    holding: list[Host] = [h for h, ok in zip(hosts, done) if ok]
    if not holding:
        print("FAILED: no host holds the release; no pointer pushed")
        return 3
    if len(holding) != len(hosts):   # the pointer names only the hosts that really hold the files
        pointer_raw = build_pointer(args.channel, version, [h.download_base(args.tag) for h in holding], args.withdrawn, args.rollout, issued, args.key_id, notes_copy)
        _, pointer_sig = sign_bytes(pointer_raw, KEY_DIR / f"{args.key_id}.key")
    files = {f"{args.channel}.json": pointer_raw, f"{args.channel}.json.sig": pointer_sig.encode("ascii")}
    for host in holding:
        sha = push_pointer(host, args.channel, files, f"{args.channel} {version}", args.allow_downgrade)
        print(f"{host.name}: pointer pushed ({sha[:10]})")
    bad = 0
    for host in holding:   # the public address, the way a client reads it (raw files can be cached for a few minutes)
        for _ in range(20):
            try:
                with urllib.request.urlopen(urllib.request.Request(host.pointer_base() + f"{args.channel}.json", headers={"User-Agent": "kvn-release", "Cache-Control": "no-cache"}), timeout=60) as reply:
                    if reply.read() == pointer_raw:
                        print(f"{host.name}: the public pointer names {version}")
                        break
            except urllib.error.URLError:
                pass
            time.sleep(20)
        else:
            print(f"{host.name}: FAILED: the public pointer does not name {version} yet")
            bad += 1
    return 3 if bad == len(holding) else 0


if __name__ == "__main__":
    raise SystemExit(main())
