#!/usr/bin/env python3
"""Resolve upstream once, update both platform pins, then freeze a release pair.

Run before source verification/commit. Repeating the same pair only validates
the freeze offline; a different pair always checks official GitHub upstream.
Android follows the sing-box-extended release selected for Windows: it is
pinned only when the Android core patchset still applies to it, otherwise the
whole preparation fails and both platforms keep their previous pins.
No commits, pushes, tags, publication or credentials are handled here.
"""
from __future__ import annotations
import argparse
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts.check_core_release_freeze import digest, verify
from scripts.resolve_core_versions import atomic_write_lock, resolve_lock, update_amnezia_runtime


def android_pin_changes(android: Path, pin: dict) -> dict[Path, str]:
    properties_path = android / "core.properties"
    properties_text = properties_path.read_text(encoding="utf-8")
    properties = dict(line.split("=", 1) for line in properties_text.splitlines() if "=" in line)
    if properties["GO_VERSION"] != pin["toolchain"]["version"].removeprefix("go"):
        raise ValueError("Update and validate both toolchains before release")
    module, version = pin["module"], pin["version"]
    previous = properties["ANDROID_AMNEZIAWG_GO"].split("@", 1)[1]
    # The patch that adds the module to go.mod: 0005 in the old series, the one go.mod patch (0037-go-mod-for-...) since the port of
    # 2026-12-02. Looked up by content, so the next renumbering does not stop the preparation.
    listed = [android / line.split()[1] for line in (android / "core-patches/series.sha256").read_text(encoding="utf-8").splitlines() if line.strip()]
    owners = [path for path in listed if re.search(rf'(?m)^\+\s*{re.escape(module)} {re.escape(previous)}$', path.read_text(encoding="utf-8"))]
    if len(owners) != 1:
        raise ValueError(f"Expected one Android patch that requires {module} {previous}, found {len(owners)}")
    patch_path = owners[0]
    patch = patch_path.read_text(encoding="utf-8")
    if previous != version:
        # Only retarget existing added module lines. An upstream transitive/API
        # change that needs further edits will fail the normal readonly builds.
        # Keep hunk lengths valid: substitute checksums in place, not remove rows.
        patch = re.sub(rf'(?m)^(\+\s*{re.escape(module)} ){re.escape(previous)}(?=[ /\n])', rf'\g<1>{version}', patch)
        for suffix, checksum in (("", pin["module_sum"]), ("/go.mod", pin["module_go_mod_sum"])):
            pattern = rf'(?m)^(\+{re.escape(module)} {re.escape(version + suffix)} )h1:[^\n]+$'
            patch, count = re.subn(pattern, lambda m: m.group(1) + checksum, patch)
            if count != 1:
                raise ValueError("Amnezia patch format changed; review module pin update")
    manifest_path = android / "core-patches/series.sha256"
    manifest = manifest_path.read_text(encoding="utf-8")
    rewritten = {patch_path: patch}
    if previous != version:
        # Later patches that edit go.mod near the Amnezia require line carry it as an unchanged
        # context line (0014 does). After 0005 moves the module, that context must move too, or the
        # series no longer applies (Amnezia v3.1.20261116, 2026-11-16). Only exact context lines of
        # the go.mod require form are retargeted; anything else still fails the normal validation.
        context = re.compile(rf'(?m)^( \s*{re.escape(module)} ){re.escape(previous)}$')
        for relative in (line.split()[1] for line in manifest.splitlines() if line.strip()):
            other = android / relative
            if other == patch_path:
                continue
            text = other.read_text(encoding="utf-8")
            text, count = context.subn(rf'\g<1>{version}', text)
            if count:
                rewritten[other] = text
    for path, text in rewritten.items():
        relative = path.relative_to(android).as_posix()
        patch_hash = hashlib.sha256(text.encode()).hexdigest()
        manifest, count = re.subn(rf'(?m)^[0-9a-f]{{64}}(\s+{re.escape(relative)})$', patch_hash + r'\1', manifest)
        if count != 1:
            raise ValueError(f"Missing {relative} in Android manifest")
    updates = {
        "ANDROID_WIREGUARD_GO": f"{module}@{version}",
        "ANDROID_AMNEZIAWG_GO": f"{module}@{version}",
        "CORE_PATCH_SHA256": hashlib.sha256(manifest.encode()).hexdigest(),
    }
    for key, value in updates.items():
        properties_text, count = re.subn(rf'(?m)^{key}=.*$', f"{key}={value}", properties_text)
        if count != 1:
            raise ValueError(f"Missing or repeated Android pin {key}")
    return {properties_path: properties_text, **rewritten, manifest_path: manifest}


def android_resolver(android: Path):
    """Load the Android repository's own core resolver (single source of rules)."""

    path = android / "scripts/resolve_core_version.py"
    spec = importlib.util.spec_from_file_location("android_resolve_core_version", path)
    if spec is None or spec.loader is None:
        raise ValueError(f"Android core resolver is missing: {path}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def android_core_changes(android: Path, singbox: dict, changes: dict[Path, str]) -> None:
    """Retarget Android to the Windows-selected core after validating the patchset."""

    resolver = android_resolver(android)
    properties_path = android / "core.properties"
    properties = dict(line.split("=", 1) for line in changes[properties_path].splitlines() if "=" in line)
    if properties["CORE_UDP_PATCH_SHA256"] != singbox["udp_manifest_sha256"]:
        raise ValueError("Android and Windows sing UDP patch manifests differ")
    # Validate exactly the patch text that is about to be written (the Amnezia
    # retarget above may have rewritten 0005 in memory).
    patches = [
        (relative, changes[android / relative].encode() if android / relative in changes else (android / relative).read_bytes())
        for _, relative in (line.split() for line in changes[android / properties["CORE_PATCH_FILE"]].splitlines())
    ]
    try:
        resolver.validate_candidate(singbox["version"], singbox["commit"], root=android, patches=patches)
        changes[properties_path] = resolver.pin_changes(changes[properties_path], singbox["version"], singbox["commit"])
    except resolver.ResolverError as error:
        raise ValueError(str(error)) from error


def _android_hysteria_tag(android: Path) -> str | None:
    properties = dict(
        line.split("=", 1) for line in (android / "core.properties").read_text(encoding="utf-8").splitlines() if "=" in line
    )
    return properties.get("HYSTERIA_CORE_TAG")


def _regenerate_android_hysteria(android: Path, version: str) -> None:
    """Run the Android repository's own regeneration of its Hysteria patch series."""

    script = android / "scripts/update_hysteria_core.py"
    if not script.is_file():
        raise ValueError(f"Android Hysteria updater is missing: {script}")
    result = subprocess.run(
        [sys.executable, str(script), "--tag", version, "--root", str(android), "--write"],
        capture_output=True, text=True,
    )
    if result.returncode != 0:
        raise ValueError(
            f"Android Hysteria could not be moved to {version} automatically: "
            f"{(result.stderr or result.stdout).strip()[-800:]}"
        )


def android_hysteria_parity(android: Path, lock: dict, regenerate=_regenerate_android_hysteria) -> str:
    """Both platforms ship the Windows-selected official Hysteria.

    Android embeds it through core-patches/0003, so a new release cannot be
    retargeted by rewriting a pin. When Android lags, its own updater
    regenerates the patch series: it writes only a series that reproduces the
    previous patches byte for byte, keeps go.mod tidy and compiles, and fails
    closed otherwise. A lag that survives regeneration stops the freeze.
    """
    version = next(item["version"] for item in lock["sources"] if item.get("id") == "hysteria")
    if _android_hysteria_tag(android) != version:
        regenerate(android, version)
    current = _android_hysteria_tag(android)
    if current != version:
        raise ValueError(f"Android Hysteria {current} lags Windows {version} after regeneration")
    return version


def _xray_tag_commit(version: str) -> str:
    """Commit of the official Xray release tag (peeled), from GitHub."""

    output = subprocess.run(
        ["git", "ls-remote", "https://github.com/XTLS/Xray-core", f"refs/tags/{version}", f"refs/tags/{version}^{{}}"],
        capture_output=True, text=True, timeout=120, check=True,
    ).stdout.split("\n")
    commits = {line.split()[1]: line.split()[0] for line in output if line.strip()}
    commit = commits.get(f"refs/tags/{version}^{{}}") or commits.get(f"refs/tags/{version}")
    if not commit:
        raise ValueError(f"Xray tag {version} was not found upstream")
    return commit


def android_xray_parity(android: Path, lock: dict, resolve_commit=_xray_tag_commit) -> dict:
    """Both platforms ship the Windows-selected official Xray; a lagging Android pin stops the freeze.

    Android builds Xray from source (core patch 0004/0014 and a Go-module pin), so it cannot be retargeted by
    rewriting one line: the new release may need a newer Go toolchain or API fixes. The pin is therefore moved by
    hand, and this check makes sure it never lags silently again (it did, by eight releases, until 2026-11-09).
    """

    version = next(item["version"] for item in lock["sources"] if item.get("id") == "xray-core")
    properties = dict(
        line.split("=", 1) for line in (android / "core.properties").read_text(encoding="utf-8").splitlines() if "=" in line
    )
    commit = resolve_commit(version)
    if properties.get("XRAY_CORE_COMMIT") != commit:
        raise ValueError(
            f"Android Xray {properties.get('XRAY_CORE_COMMIT')} lags Windows {version} ({commit}): "
            "update core.properties and add a core patch before the freeze"
        )
    return {"version": version, "commit": commit}


def hold_xray(before: dict, lock: dict, hold: dict) -> dict:
    """Keep the Xray release that is pinned now instead of the newest one, with the owner's word written into the freeze.

    Used when the new release needs a port of its own (v26.12.22 removed the settings our configs used), so that the other cores of the
    pair can move. Both platforms stay on the same version: the Android pin is still compared with it.
    """
    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}", hold["owner_decision"]) or not hold["reason"].strip():
        raise ValueError("Holding Xray needs the date of the owner's decision and a reason")
    pinned = next(item for item in before["sources"] if item.get("id") == "xray-core")
    if pinned["version"] != hold["version"]:
        raise ValueError(f"Xray {pinned['version']} is pinned, not {hold['version']}: a hold keeps the pinned release")
    index = next(i for i, item in enumerate(lock["sources"]) if item.get("id") == "xray-core")
    newest = lock["sources"][index]["version"]
    lock["sources"][index] = pinned
    return {"owner_decision": hold["owner_decision"], "reason": hold["reason"].strip(), "newest_upstream": newest}


def prepare(windows: Path, android: Path, windows_version: str, android_tag: str, xray_hold: dict | None = None) -> dict:
    if not re.fullmatch(r"\d+\.\d+\.\d+", windows_version) or not re.fullmatch(r"v\d+\.\d+\.\d+", android_tag):
        raise ValueError("Only exact stable versions can be frozen")
    releases = {"windows": windows_version, "android": android_tag}
    receipt = windows / "core-release-freeze.json"
    if receipt.exists() and json.loads(receipt.read_text())["releases"] == releases:
        freeze = verify(windows, "windows", windows_version)
        if verify(android, "android", android_tag) != freeze:
            raise ValueError("Platform freezes differ")
        return freeze
    # Golden vectors and the dependency fix must remain identical across repos.
    for left, right in (
        ("runtime/amnezia/testdata/wg_awg_golden.json", "wireguard-import/src/test/resources/wg_awg_golden.json"),
        ("core-patches/sing-udp.json", "core-patches/sing-udp.json"),
        ("scripts/prepare_sing_udp_patch.py", "scripts/prepare_sing_udp_patch.py"),
        ("scripts/check_core_release_freeze.py", "scripts/check_core_release_freeze.py"),
    ):
        if (windows / left).read_bytes() != (android / right).read_bytes():
            raise ValueError(f"Shared platform contract differs: {left}")
    lock_path = windows / "scripts/core-lock.windows-x64.json"
    lock = resolve_lock(json.loads(lock_path.read_text(encoding="utf-8")))
    held = hold_xray(json.loads(lock_path.read_text(encoding="utf-8")), lock, xray_hold) if xray_hold else None
    hysteria = {"version": android_hysteria_parity(android, lock)}
    xray = android_xray_parity(android, lock)
    if held:
        xray["held"] = held
    changes = android_pin_changes(android, lock["amnezia"])
    singbox = {key: lock["singbox_build"][key] for key in ("version", "commit")}
    android_core_changes(android, lock["singbox_build"], changes)
    # Restore this script's own pin edits if compatibility validation fails.
    paths = [lock_path, windows / "runtime/amnezia/go.mod", windows / "runtime/amnezia/go.sum", *changes]
    original = {path: path.read_bytes() for path in paths}
    try:
        update_amnezia_runtime(lock["amnezia"], windows)
        for path, text in changes.items():
            path.write_text(text, encoding="utf-8", newline="\n")
        atomic_write_lock(lock_path, lock)
    except Exception:
        for path, data in original.items():
            path.write_bytes(data)
        raise
    inputs = {
        "windows": {name: digest(windows / name) for name in (
            "scripts/core-lock.windows-x64.json", "runtime/amnezia/go.mod", "runtime/amnezia/go.sum")},
        "android": {name: digest(android / name) for name in (
            "core.properties", "core-patches/series.sha256", "core-patches/0005-official-amnezia-wg-unified.patch")},
    }
    freeze = {"schema": 1, "releases": releases, "checked_at_utc": datetime.now(timezone.utc).isoformat(),
              "amnezia": lock["amnezia"], "singbox": singbox, "hysteria": hysteria, "xray": xray, "inputs": inputs}
    for root in (windows, android):
        atomic_write_lock(root / "core-release-freeze.json", freeze)
    verify(windows, "windows", windows_version)
    verify(android, "android", android_tag)
    return freeze


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--windows-version", required=True)
    parser.add_argument("--android-tag", required=True)
    parser.add_argument("--android-root", type=Path, default=ROOT.parent / "android")
    parser.add_argument("--hold-xray", nargs=3, metavar=("VERSION", "OWNER_DECISION_DATE", "REASON"),
                        help="keep the pinned Xray release while the other cores move; needs the owner's word")
    args = parser.parse_args()
    hold = dict(zip(("version", "owner_decision", "reason"), args.hold_xray)) if args.hold_xray else None
    freeze = prepare(ROOT, args.android_root.resolve(), args.windows_version, args.android_tag, hold)
    print(json.dumps({"releases": freeze["releases"], "amnezia": freeze["amnezia"]["version"],
                      "singbox": freeze["singbox"]["version"], "hysteria": freeze["hysteria"]["version"]}))
