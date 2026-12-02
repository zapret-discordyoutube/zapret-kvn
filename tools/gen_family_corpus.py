#!/usr/bin/env python3
"""Golden file for ServerFamily: REAL DNS answers (A + AAAA of real dual-stack public names, asked over DoH now) run through the REAL Python `server_family`
(`order_addresses` with every memory state, `has_other_family`) and the pin selection of `engines/naive/manager.py::_pin_trusted_address_steps`.
The C# tests must give the same lists. Run on CT 201; writes tests/Kvn.Tests/corpus/server-family.real.json."""
from __future__ import annotations
import json, sys, urllib.request
sys.path.insert(0, "/root/zapret-kvn/windows")
from xray_fluent.network import server_family as sf

NAMES = ["www.google.com", "cloudflare.com", "github.com", "www.wikipedia.org", "one.one.one.one"]

def doh(name: str, kind: str) -> list[str]:
    req = urllib.request.Request(f"https://1.1.1.1/dns-query?name={name}&type={kind}", headers={"accept": "application/dns-json"})
    data = json.load(urllib.request.urlopen(req, timeout=10))
    return [a["data"] for a in data.get("Answer", []) if a.get("type") in (1, 28)]

def memory(state: str, name: str, v4: str, v6: str) -> sf.FamilyMemory:
    m = sf.FamilyMemory()
    if state == "worked4": m.succeeded(name, v4)
    elif state == "worked6": m.succeeded(name, v6)
    elif state == "failed4": m.failed(name, v4)
    elif state == "failed6": m.failed(name, v6)
    elif state == "failed6_then_worked4": m.failed(name, v6); m.succeeded(name, v4)
    return m

cases = []
for name in NAMES:
    addrs = doh(name, "A") + doh(name, "AAAA")
    v4 = next((a for a in addrs if ":" not in a), None); v6 = next((a for a in addrs if ":" in a), None)
    if not v4 or not v6:
        continue
    # also the real mixed order the resolver gave (v6 may come first) and a reversed one
    for order_name, order in (("given", addrs), ("reversed", list(reversed(addrs)))):
        for state in ("none", "worked4", "worked6", "failed4", "failed6", "failed6_then_worked4"):
            for first in (False, True):
                for proven in (False, True):
                    m = memory(state, name, v4, v6)
                    out = sf.order_addresses(name, order, ipv6_first=first, memory=m, proven_only=proven)
                    cases.append({"name": name, "order": order_name, "addresses": order, "memory": state, "v4": v4, "v6": v6, "ipv6_first": first, "proven_only": proven,
                                  "ordered": out, "other_of_first": sf.has_other_family(out, out[0]) if out else None})
                # pin selection (naive manager): address = retry if in ordered else ordered[0]; v6 not pinned when ipv6 first is off
                for retry in (None, v4):
                    m = memory(state, name, v4, v6)
                    ordered = sf.order_addresses(name, order, ipv6_first=first, memory=m)
                    address = retry if retry in ordered else (ordered[0] if ordered else "")
                    pin = None if (not address or (":" in address and not first)) else address
                    cases.append({"pin": True, "name": name, "order": order_name, "addresses": order, "memory": state, "v4": v4, "v6": v6, "ipv6_first": first, "retry": retry, "address": pin,
                                  "fallback": sf.has_other_family(ordered, pin) if pin and ":" in pin else None})
out = "tests/Kvn.Tests/corpus/server-family.real.json"
json.dump({"names": NAMES, "cases": cases}, open(out, "w"), indent=0)
print(len(cases), "cases from", len({c['name'] for c in cases}), "names")
