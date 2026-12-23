#!/usr/bin/env python3
"""One-time migration of the masking corpus: Xray 26.12.22 multiplexes VLESS and VMess only (2026-12-23).

The recorded Python results put `mux` on a Trojan outbound too. The app leaves it out now and says so in a note, so the recorded cells of the
Trojan servers are rewritten here, independently of the C# rules. A cell whose only change was `mux` becomes «same». A second run changes nothing.
"""
import json
from pathlib import Path

PATH = Path(__file__).resolve().parents[1] / "tests/Kvn.Tests/corpus/masking.golden.json"
NOTE = "Mux не включён: в Xray он есть только для VLESS и VMess."
REPLACED = ("Mux не включён: ", "С XTLS Vision в mux идёт только UDP", "QUIC (UDP 443) в mux отклоняется")

data = json.loads(PATH.read_text(encoding="utf-8"))
trojan = [i for i, node in enumerate(data["nodes"]) if (node.get("outbound") or {}).get("protocol") == "trojan"]
changed = 0
for row in data["apply"]:
    for i in trojan:
        cell = row[i]
        outbound = cell.get("outbound") or {}
        old = [n for n in cell["notes"] if n.startswith(REPLACED)]
        if old == [NOTE] or not old and "mux" not in outbound:
            continue
        if not old:
            raise ValueError("mux without a note: its place among the notes is unknown")
        at = cell["notes"].index(old[0])
        cell["notes"] = cell["notes"][:at] + [NOTE] + [n for n in cell["notes"][at:] if n not in old]
        if outbound.pop("mux", None) is not None and outbound == data["nodes"][i]["outbound"]:
            cell["same"] = True
            cell.pop("outbound")
        changed += 1
if changed:
    PATH.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
print("Trojan cells rewritten:", changed)
