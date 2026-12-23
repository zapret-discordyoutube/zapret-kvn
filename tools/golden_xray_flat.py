#!/usr/bin/env python3
"""One-time migration of the frozen plan corpora to the flat Xray settings (2026-12-23).

Xray 26.12.22 removed the nested `vnext` / `servers` lists of an outbound; 26.11.9 reads both forms. The planner now writes the flat form,
so the recorded Python plans (`plans.golden.json`, `warp.golden.json`) are rewritten here, by code that is independent of the C# module
(`Kvn.Domain.XraySettings`): the corpus tests compare the two. Only the config of the Xray helper is touched; a second run changes nothing.
"""
import json
from pathlib import Path

CORPUS = Path(__file__).resolve().parents[1] / "tests/Kvn.Tests/corpus"


def flat(outbound: dict) -> bool:
    settings = outbound.get("settings")
    if not isinstance(settings, dict):
        return False
    name = "vnext" if "vnext" in settings else "servers" if "servers" in settings else None
    if name is None:
        return False
    (server,) = settings.pop(name)
    users = server.pop("users", [])
    if len(users) > 1:
        raise ValueError("several users in one outbound")
    settings.update(server)
    for user in users:
        settings.update(user)
    return True


for file, key in (("plans.golden.json", "plan"), ("warp.golden.json", "after")):
    path = CORPUS / file
    data = json.loads(path.read_text(encoding="utf-8"))
    changed = 0
    for record in data["records"]:
        sidecar = (record.get(key) or {}).get("xray_sidecar")
        if sidecar:
            changed += sum(flat(outbound) for outbound in sidecar["config"]["outbounds"])
    if changed:
        path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    print(file, "outbounds rewritten:", changed)
