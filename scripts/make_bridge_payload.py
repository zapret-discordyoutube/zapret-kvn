"""Собрать папку моста для выпуска: установщик нового приложения и его описание ``bridge.json``.

    python3 scripts/make_bridge_payload.py --setup /root/kvn-pub/0.9.1/ZapretKVN-Setup-0.9.1.exe \\
        --version 0.9.1 --out /root/bridge-payload-0.9.1

Папку принимает ``scripts/release_windows.py --bridge-dir`` и ``build.py`` (``bridge-payload`` в корне
репозитория). Версия сборки (``assembly``) — четыре числа: ею новое приложение подтверждает себя, это
``UpdateSettings.InstalledVersion()`` нового приложения; по умолчанию ``<версия>.0``.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import shutil
import sys
from pathlib import Path

DESCRIPTOR_NAME = "bridge.json"


def make(setup: Path, version: str, assembly: str, out: Path) -> dict:
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise SystemExit(f"версия вида X.Y.Z, получено {version!r}")
    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", assembly):
        raise SystemExit(f"версия сборки вида X.Y.Z.W, получено {assembly!r}")
    if not setup.is_file() or setup.suffix.lower() != ".exe":
        raise SystemExit(f"нет установщика: {setup}")
    if out.exists() and any(out.iterdir()):
        raise SystemExit(f"папка не пуста: {out}")
    out.mkdir(parents=True, exist_ok=True)
    digest = hashlib.sha256()
    with setup.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1 << 20), b""):
            digest.update(chunk)
    shutil.copyfile(setup, out / setup.name)
    descriptor = {
        "schema": 1,
        "version": version,
        "assembly": assembly,
        "setup": setup.name,
        "size": setup.stat().st_size,
        "sha256": digest.hexdigest(),
    }
    (out / DESCRIPTOR_NAME).write_text(json.dumps(descriptor, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    return descriptor


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--setup", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--assembly", default="")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args(argv)
    print(json.dumps(make(args.setup, args.version, args.assembly or f"{args.version}.0", args.out), indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
