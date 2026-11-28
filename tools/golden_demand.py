"""Record what the Python "demand on the tunnel" function makes of REAL recorded Clash API connection lists (differential oracle for Kvn.Services.ProxyDemand).
Input: tests/Kvn.Tests/corpus/clash.recorded.json (real answers of a real sing-box session while a real VLESS server carried requests). The recorded lists are replayed in order with the previous-bytes state carried
between polls, then again with the counters scaled and some connections renamed/removed, so growth, a new connection with traffic, a closed one and the excluded programs all occur.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_demand.py"""
import copy, json, os, random, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.diagnostics import proxy_demand as pd   # noqa: E402
recorded = json.loads((OUT / "clash.recorded.json").read_text(encoding="utf-8"))
EXCLUDED = ["zapretkvn.exe", "python.exe", "xray.exe", "sing-box.exe", "tun2socks.exe", "hysteria.exe"]
rng = random.Random(11)
def mutate(conns, step):
    out = []
    for c in copy.deepcopy(conns):
        if rng.random() < 0.15: continue
        if rng.random() < 0.5: c["download"] = int(c.get("download") or 0) + rng.choice([0, 0, 500, 40000]) * (step + 1)
        if rng.random() < 0.3: c["upload"] = int(c.get("upload") or 0) + rng.choice([0, 100, 9000])
        if rng.random() < 0.05: c["id"] = ""
        if rng.random() < 0.05: c["chains"] = ["direct"] if rng.random() < 0.5 else "junk"
        if rng.random() < 0.05: c["download"] = "x"
        if rng.random() < 0.08: c["metadata"] = dict(c.get("metadata") or {}, processPath=rng.choice(["C:\\Windows\\System32\\python.exe", "C:\\core\\xray.exe", "D:\\Games\\game.exe", "/usr/bin/curl", ""]))
        out.append(c)
    if rng.random() < 0.3: out.append({"id": f"new-{step}", "chains": ["proxy"], "upload": 50, "download": 90000, "metadata": {"processPath": "C:\\x\\browser.exe"}})
    return out + ([ "junk", None, 5 ] if step % 7 == 0 else [])
seqs = []
base = [item["payload"]["connections"] for item in recorded]
seqs.append({"name": "recorded", "polls": base})
for k in range(4): seqs.append({"name": f"mutated-{k}", "polls": [mutate(c, i) for i, c in enumerate(base * 2)]})
result = []
for s in seqs:
    prev, outputs, states = {}, [], []
    for i, conns in enumerate(s["polls"]):
        elapsed = [2.0, 0.0, 0.0005, 3.5][i % 4]
        outputs.append(pd.clash_proxy_demand(conns, prev, elapsed, frozenset(EXCLUDED))); states.append({k: list(v) for k, v in prev.items()})
    result.append({**s, "outputs": outputs, "states": states})
(OUT / "demand.golden.json").write_text(json.dumps({"excluded": EXCLUDED, "runs": result}, ensure_ascii=False), encoding="utf-8")
print(len(result), "runs;", sum(len(r["polls"]) for r in result), "polls; growing>0 in", sum(1 for r in result for o in r["outputs"] if o["growing"]), "; file", (OUT / "demand.golden.json").stat().st_size // 1024, "KB")
