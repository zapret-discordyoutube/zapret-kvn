#!/usr/bin/env python3
"""Checks what the GitHub token of this machine may do with a repository; prints only non-secret facts (never the token).
Usage: gh_check.py owner/repo"""
import json
import sys
import urllib.request
from pathlib import Path

repo = sys.argv[1]
token = Path("/root/.config/github-api-token").read_text().strip()
req = urllib.request.Request(f"https://api.github.com/repos/{repo}", headers={"Authorization": f"Bearer {token}", "Accept": "application/vnd.github+json", "User-Agent": "kvn-release"})
try:
    with urllib.request.urlopen(req, timeout=30) as r:
        d = json.load(r)
    print({"full_name": d.get("full_name"), "private": d.get("private"), "push": (d.get("permissions") or {}).get("push"), "default_branch": d.get("default_branch")})
except Exception as e:  # noqa: BLE001
    print("error:", type(e).__name__, getattr(e, "code", ""))
