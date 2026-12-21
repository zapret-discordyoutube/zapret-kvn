#!/usr/bin/env python3
"""Generate src/Kvn.Routing/known-geosites.json: the well-known v2ray site lists a person names in a simple rule (geosite:google).

Source: https://github.com/v2fly/domain-list-community (MIT), the lists behind every "geosite:NAME" of v2rayN, Happ and the rest.
Usage: tools/gen_known_geosites.py [COMMIT]   (default: the head of master; the commit is written into the file)
Includes are resolved. Entries marked @cn are dropped (names served inside China only).
"""
import io, json, os, re, sys, tarfile, urllib.request

NAMES = ["google", "google-deepmind", "google-play", "youtube", "openai", "anthropic", "category-ai-!cn", "telegram", "discord", "whatsapp", "instagram", "facebook", "meta", "twitter", "x", "tiktok",
         "netflix", "spotify", "twitch", "reddit", "linkedin", "github", "gitlab", "docker", "microsoft", "apple", "amazon", "cloudflare", "steam", "epicgames", "blizzard", "roblox", "ea", "playstation", "xbox",
         "notion", "signal", "viber", "pinterest", "soundcloud", "paypal", "adobe", "figma", "canva", "jetbrains", "wikimedia"]
TAR = "https://codeload.github.com/v2fly/domain-list-community/tar.gz/%s"
KEYS = {"full": "domain", "domain": "domain_suffix", "keyword": "domain_keyword", "regexp": "domain_regex"}
cache = {}


def fetch(url):
    for left in (2, 1, 0):
        try:
            with urllib.request.urlopen(url, timeout=120) as r:
                return r.read()
        except OSError:
            if not left:
                raise


def load(commit, name):
    if not cache:   # one archive, read in memory (nothing of it is written to disk)
        with tarfile.open(fileobj=io.BytesIO(fetch(TAR % commit)), mode="r:gz") as tar:
            for m in tar:
                parts = m.name.split("/")
                if m.isfile() and len(parts) == 3 and parts[1] == "data":
                    cache[parts[2]] = tar.extractfile(m).read().decode("utf-8")
    return cache.get(name)


def collect(commit, name, out, seen):
    if name in seen:
        return True
    seen.add(name)
    text = load(commit, name)
    if text is None:
        return False
    for line in text.splitlines():
        line = line.split("#", 1)[0].strip()
        if not line:
            continue
        value, *marks = line.split()
        kind, _, rest = value.partition(":") if re.match(r"^(include|full|domain|keyword|regexp):", value) else ("domain", "", value)
        if kind == "include":
            if any(m.startswith("@") for m in marks):
                raise SystemExit(f"{name}: include with an attribute filter is not supported: {line}")
            if not collect(commit, rest, out, seen):
                raise SystemExit(f"{name}: missing include {rest}")
        elif "@cn" not in marks:
            out[KEYS[kind]].add(rest if kind == "regexp" else rest.lower())
    return True


def main():
    commit = sys.argv[1] if len(sys.argv) > 1 else json.loads(fetch("https://api.github.com/repos/v2fly/domain-list-community/commits/master"))["sha"]
    sets, missing = {}, []
    for name in NAMES:
        out = {v: set() for v in ("domain", "domain_suffix", "domain_keyword", "domain_regex")}
        if not collect(commit, name, out, set()):
            missing.append(name)
            continue
        suffixes = out["domain_suffix"]
        covered = lambda d, own: any(d[i + 1:] in suffixes for i, c in enumerate(d) if c == ".") or (not own and d in suffixes)
        out["domain"] = {d for d in out["domain"] if not covered(d, False)}
        out["domain_suffix"] = {d for d in suffixes if not covered(d, True)}
        sets[name] = {k: sorted(v) for k, v in out.items() if v}
    target = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Kvn.Routing", "known-geosites.json")
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        json.dump({"source": "https://github.com/v2fly/domain-list-community", "commit": commit, "sets": sets}, f, ensure_ascii=False, separators=(",", ":"))
        f.write("\n")
    print(commit, "sets:", len(sets), "names:", sum(len(v) for s in sets.values() for v in s.values()), "bytes:", os.path.getsize(target), "missing upstream:", missing)


if __name__ == "__main__":
    main()
