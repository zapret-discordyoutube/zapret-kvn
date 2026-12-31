#!/usr/bin/env python3
"""Is the core that will be packed built from the patches of this tree?  check_packaged_core.py BUILD_JSON

1.0.41 to 1.1.0 went out with the core of 2026-12-30: the patches were in the repository, the bundle on win10 was not built again
(tools/win10_core_bundle.sh), and nothing said so. The build writes the hash of every patch (`patches`); a release compares them.
"""
import hashlib
import json
import sys
from pathlib import Path

PATCHES = Path(__file__).resolve().parents[1] / "core-patches"
# A file of an older tree that lay in the folder on win10 until 2027-01-01; the build applies patches by name and never took it. To be removed with the next build of the core.
LEFT_OVER = {"browser-fetch.patch"}


def differences(build: dict, patches: Path = PATCHES) -> list[str]:
    packed = build.get("patches")
    if not isinstance(packed, dict):
        return ["the core was built before the hashes of the patches were written down"]
    own = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(patches.glob("*.patch"))}
    return [f"{name}: {'not in the core' if name not in packed else 'gone from the tree' if name not in own else 'another content'}"
            for name in sorted((own.keys() | packed.keys()) - LEFT_OVER) if own.get(name) != packed.get(name)]


if __name__ == "__main__":
    wrong = differences(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig")))
    for line in wrong:
        print("  " + line)
    if wrong:
        sys.exit("THE PACKED CORE IS NOT BUILT FROM THIS TREE: run tools/win10_core_bundle.sh")
    print("the packed core is built from the patches of this tree")
