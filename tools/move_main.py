#!/usr/bin/env python3
"""Make the new app the `main` branch of zapretkvn/zapret-kvn and keep the Python app as `python-legacy` (owner decision 2026-12-01: "put the new app into Forgejo instead of the old
Python app ... and archive the old Python code"; timing: AFTER the Python bridge release is live, same repository, no history lost).

What it does, in a scratch clone (never in the working trees):
  1. clones the Forgejo repository and takes its current `main` (the Python tip) and the local `next` main (this repository);
  2. builds ONE commit on top of the Python tip whose tree is EXACTLY the tree of next's main and whose second parent is next's tip: so both histories stay,
     and pushing it to `main` is a plain fast-forward (no force);
  3. verifies it (tree identical to next's main, both parents, fast-forward of the remote main);
  4. with `--push`: pushes `python-legacy` (the Python tip) and the tag `python-final` first, then `main`; tries to protect `python-legacy` against pushes. GitHub is a push
     mirror of Forgejo, so it follows by itself; the script waits for it and prints where each ref points.
Without `--push` nothing leaves this machine. The token goes to git through an askpass script, never on a command line or in a log.

Usage: python3 tools/move_main.py            # dry run: build and verify
       python3 tools/move_main.py --push     # do it (only when the bridge release is live)
"""
from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from publish_release import Host, askpass_env  # noqa: E402

NEXT = Path(__file__).resolve().parents[1]
SCRATCH = Path("/root/kvn-move/repo")
LEGACY_BRANCH, LEGACY_TAG = "python-legacy", "python-final"


def run(env: dict, *args: str, cwd: Path = SCRATCH, check: bool = True) -> str:
    done = subprocess.run(["git", *args], cwd=cwd, env=env, capture_output=True, text=True, timeout=1800)
    if check and done.returncode != 0:
        raise SystemExit(f"git {' '.join(args[:3])} failed: {done.stderr.strip()[:400]}")
    return done.stdout.strip()


def main() -> int:
    parser = argparse.ArgumentParser(); parser.add_argument("--push", action="store_true"); args = parser.parse_args()
    host = Host("forgejo"); env, tmp = askpass_env(host); url = f"{host.cfg['web']}/{host.repo}.git"
    try:
        if run(env, "status", "--porcelain", cwd=NEXT):
            raise SystemExit("the new app tree is not committed: commit first")
        if SCRATCH.exists():
            shutil.rmtree(SCRATCH)
        SCRATCH.parent.mkdir(parents=True, exist_ok=True); SCRATCH.mkdir()
        run(env, "init", "-q", cwd=SCRATCH); run(env, "config", "user.name", "loop-uh"); run(env, "config", "user.email", "loop-uh@users.noreply.git.zapret.moe")
        run(env, "fetch", "-q", url, "main:python-main"); python_tip = run(env, "rev-parse", "python-main")
        run(env, "fetch", "-q", str(NEXT), "main:next-main"); next_tip = run(env, "rev-parse", "next-main")
        if run(env, "merge-base", "python-main", "next-main", check=False):
            raise SystemExit("the two histories already share a commit: this is not the first move, stop")
        run(env, "checkout", "-q", "-B", "new-main", "python-main")
        run(env, "merge", "-q", "-s", "ours", "--no-commit", "--allow-unrelated-histories", "next-main", check=False)
        run(env, "rm", "-rq", "--ignore-unmatch", "."); run(env, "checkout", "next-main", "--", ".")
        run(env, "add", "-A")
        message = (f"The new app (C#, WinUI 3) becomes main; the Python app stays as {LEGACY_BRANCH}\n\n"
                   f"Tree: exactly that of the new app's main ({next_tip[:10]}, its history is the second parent).\n"
                   f"Python tip kept in branch {LEGACY_BRANCH} and tag {LEGACY_TAG}: {python_tip[:10]}.\n")
        run(env, "commit", "-q", "-m", message); new_tip = run(env, "rev-parse", "HEAD")
        # ---- verify ----
        assert run(env, "rev-parse", "new-main^{tree}") == run(env, "rev-parse", "next-main^{tree}"), "tree differs from the new app's main"
        assert run(env, "rev-parse", "new-main^1") == python_tip and run(env, "rev-parse", "new-main^2") == next_tip, "parents are wrong"
        assert run(env, "merge-base", "python-main", "new-main") == python_tip, "not a fast-forward of the remote main"
        changed = run(env, "diff", "--shortstat", "python-main", "new-main")
        count = run(env, "rev-list", "--count", "new-main")
        print(f"built {new_tip[:10]}: tree == new app main {next_tip[:10]}; parents python {python_tip[:10]} + app {next_tip[:10]}; {count} commits reachable; vs the Python tip: {changed}")
        print("verified: identical tree, both histories kept, fast-forward of the remote main (no force)")
        if not args.push:
            print("dry run: nothing pushed. Run with --push once the bridge release is live."); return 0
        remote_main = run(env, "ls-remote", url, "refs/heads/main").split()[0]
        if remote_main != python_tip:
            raise SystemExit(f"the remote main moved ({remote_main[:10]}, built on {python_tip[:10]}): run again to rebuild on the new tip")
        run(env, "push", "-q", url, f"{python_tip}:refs/heads/{LEGACY_BRANCH}")
        run(env, "tag", "-f", LEGACY_TAG, python_tip); run(env, "push", "-q", url, f"refs/tags/{LEGACY_TAG}")
        run(env, "push", "-q", url, "new-main:refs/heads/main")
        print(f"pushed: {LEGACY_BRANCH} + tag {LEGACY_TAG} = {python_tip[:10]}, main = {new_tip[:10]}")
        try:   # nobody pushes to the archived branch by accident (needs the admin right of the token; not fatal)
            body = json.dumps({"branch_name": LEGACY_BRANCH, "rule_name": LEGACY_BRANCH, "enable_push": False, "enable_push_whitelist": False, "block_on_rejected_reviews": False}).encode()
            req = urllib.request.Request(f"{host.cfg['api']}/repos/{host.repo}/branch_protections", data=body, method="POST",
                                         headers={"Authorization": f"token {host.token}", "Content-Type": "application/json", "User-Agent": "kvn-release"})
            urllib.request.urlopen(req, timeout=60).read(); print(f"{LEGACY_BRANCH} is protected against pushes")
        except Exception as exc:
            print(f"could not protect {LEGACY_BRANCH} ({exc}); protect it by hand in the repository settings")
        for _ in range(12):   # GitHub is a push mirror of Forgejo
            time.sleep(10)
            seen = subprocess.run(["git", "ls-remote", "https://github.com/zapret-discordyoutube/zapret-kvn.git", "refs/heads/main", f"refs/heads/{LEGACY_BRANCH}"], capture_output=True, text=True).stdout
            if new_tip in seen and python_tip in seen:
                print("GitHub mirror follows: main and python-legacy are there"); break
        else:
            print("GitHub did not show both branches within 2 minutes: check the push mirror of the Forgejo repository")
        return 0
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
