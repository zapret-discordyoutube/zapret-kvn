"""Record what the Python dead-video-cluster tracker makes of Clash API connection lists (differential oracle for Kvn.Slots.DeadVideoClusterTracker).

The connection objects are the REAL ones recorded from a real sing-box session (tests/Kvn.Tests/corpus/clash.recorded.json; the server name is already redacted there): their ids, chains, processes and metadata are kept, and the
host and the counters are set per scenario, because the real session never met a dead YouTube cluster. The scenarios walk every branch (dead after three silent flows, recovery, the player pause, UDP, direct chains,
instant resets, eviction) and a seeded random walk of 1500 polls over a handful of clusters; the tracker's events and its active dead clusters are compared after every poll.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_dead_cluster.py"""
import copy, json, os, random, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.diagnostics import dead_video_cluster as dv   # noqa: E402

recorded = json.loads((OUT / "clash.recorded.json").read_text(encoding="utf-8"))
real = [c for item in recorded for c in item["payload"]["connections"] if "proxy" in json.dumps(c.get("chains")).lower() and (c.get("metadata") or {}).get("network") == "tcp"]
assert real, "the recording must hold proxied TCP connections"
template = real[0]

def conn(cid, host, up, down, *, network="tcp", chains=None, sniff=None, base=None):
    c = copy.deepcopy(base or template); c["id"] = cid; c["upload"] = up; c["download"] = down; m = c["metadata"]; m["host"] = host; m["network"] = network
    if sniff is not None: m["sniffHost"] = sniff
    if chains is not None: c["chains"] = chains
    return c

A = "rr2---sn-8ph2xajvh-3a4l.googlevideo.com"; B = "rr4.sn-ojnpo5-abc.googlevideo.com"; C = "rr1---sn-aaaa111.googlevideo.com"
HOSTS = [A, B, C, "RR3---SN-UPPER9-xx.GoogleVideo.com.", "redirector.googlevideo.com", "www.youtube.com", "", None, "sn-x.googlevideo.com", "rr1---sn-.googlevideo.com", "a---sn-1-2.googlevideo.com.evil.com"]
scenarios = []
def scenario(name, polls, **params): scenarios.append({"name": name, "params": params, "polls": polls})

# dead after three silent flows, recovery by a growing healthy flow
scenario("dead-then-recovered", [
    {"now": 0.0, "connections": [conn("a1", A, 120, 0), conn("a2", A, 90, 0), conn("a3", A, 60, 0)]},
    {"now": 4.0, "connections": [conn("a1", A, 120, 0), conn("a2", A, 90, 0), conn("a3", A, 60, 0)]},
    {"now": 6.0, "connections": [conn("a1", A, 120, 0), conn("a2", A, 90, 0), conn("a3", A, 60, 0), conn("a4", A, 50, 0)]},
    {"now": 20.0, "connections": [conn("a4", A, 50, 0), conn("h1", A, 900, 5000)]},
    {"now": 22.0, "connections": [conn("h1", A, 900, 120000)]},
    {"now": 24.0, "connections": [conn("h1", A, 900, 320000)]}])
scenario("excused-pause-after-healthy", [
    {"now": 0.0, "connections": [conn("h1", A, 900, 100)]}, {"now": 2.0, "connections": [conn("h1", A, 900, 900000)]},
    {"now": 10.0, "connections": [conn("q1", A, 60, 0), conn("q2", A, 60, 0)]}, {"now": 14.0, "connections": [conn("q1", A, 60, 0), conn("q2", A, 60, 0), conn("q3", A, 60, 0)]},
    {"now": 20.0, "connections": [conn("q4", A, 60, 0)]}, {"now": 200.0, "connections": [conn("q4", A, 60, 0), conn("q5", A, 60, 0), conn("q6", A, 60, 0)]}, {"now": 205.0, "connections": [conn("q4", A, 60, 0), conn("q5", A, 60, 0), conn("q6", A, 60, 0)]}])
scenario("excused-closed-with-healthy", [
    {"now": 0.0, "connections": [conn("h1", B, 900, 100), conn("q1", B, 60, 0)]}, {"now": 3.5, "connections": [conn("h1", B, 900, 800000), conn("q1", B, 60, 0)]}])
scenario("ignored-kinds", [
    {"now": 0.0, "connections": [conn("u1", A, 100, 0, network="udp"), conn("d1", A, 100, 0, chains=["direct"]), conn("z1", A, 0, 0), conn("big", A, 100, 50000), conn("r1", A, 100, 0), "junk", None, 5, {"id": "", "metadata": {}}, {"id": "x", "metadata": "no"}]},
    {"now": 1.0, "connections": [conn("u1", A, 100, 0, network="udp"), conn("d1", A, 100, 0, chains=["direct"]), conn("z1", A, 0, 0), conn("big", A, 100, 50000), conn("r1", A, 100, 0)]},
    {"now": 5.0, "connections": [conn("z1", A, 0, 0), conn("big", A, 100, 50000), conn("r1", A, 100, 0)]},
    {"now": 9.0, "connections": [conn("z1", A, 0, 0), conn("big", A, 100, 50000), conn("r1", A, 100, 0)]}])
scenario("ages-by-download", [
    {"now": 0.0, "connections": [conn("s0", C, 50, 0), conn("s1", C, 50, 1000), conn("s2", C, 50, 4096), conn("s3", C, 50, 4097)]},
    {"now": 2.9, "connections": [conn("s0", C, 50, 0), conn("s1", C, 50, 1000), conn("s2", C, 50, 4096), conn("s3", C, 50, 4097)]},
    {"now": 3.0, "connections": [conn("s0", C, 50, 0), conn("s1", C, 50, 1000), conn("s2", C, 50, 4096), conn("s3", C, 50, 4097)]},
    {"now": 7.9, "connections": [conn("s0", C, 50, 0), conn("s1", C, 50, 1000), conn("s2", C, 50, 4096)]}, {"now": 8.0, "connections": [conn("s0", C, 50, 0), conn("s1", C, 50, 1000), conn("s2", C, 50, 4096)]}])
scenario("hosts-and-sniff", [
    {"now": 0.0, "connections": [conn(f"h{i}", (h or ""), 80, 0, sniff=A if not h else None) for i, h in enumerate(HOSTS)]}, {"now": 4.0, "connections": [conn(f"h{i}", (h or ""), 80, 0, sniff=A if not h else None) for i, h in enumerate(HOSTS)]}])
scenario("counters-as-strings-and-floats", [
    {"now": 0.0, "connections": [dict(conn("t1", A, 1, 0), upload="77", download="0"), dict(conn("t2", A, 1, 0), upload=77.9, download=0.4), dict(conn("t3", A, 1, 0), upload="x", download=None), dict(conn("t4", A, 1, 0), upload=True, download=False)]},
    {"now": 4.0, "connections": [dict(conn("t1", A, 1, 0), upload="77", download="0"), dict(conn("t2", A, 1, 0), upload=77.9, download=0.4), dict(conn("t3", A, 1, 0), upload="x", download=None), dict(conn("t4", A, 1, 0), upload=True, download=False)]}])
scenario("grace-off", [
    {"now": 0.0, "connections": [conn("h1", A, 900, 100)]}, {"now": 2.0, "connections": [conn("h1", A, 900, 900000), conn("q1", A, 60, 0), conn("q2", A, 60, 0), conn("q3", A, 60, 0)]}, {"now": 6.0, "connections": [conn("q1", A, 60, 0), conn("q2", A, 60, 0), conn("q3", A, 60, 0)]}], healthy_grace_sec=0)
scenario("window-expiry", [
    {"now": 0.0, "connections": [conn("w1", A, 60, 0)]}, {"now": 4.0, "connections": [conn("w1", A, 60, 0), conn("w2", A, 60, 0)]}, {"now": 100.0, "connections": [conn("w2", A, 60, 0), conn("w3", A, 60, 0)]},
    {"now": 104.0, "connections": [conn("w3", A, 60, 0), conn("w4", A, 60, 0)]}, {"now": 108.0, "connections": [conn("w3", A, 60, 0), conn("w4", A, 60, 0), conn("w5", A, 60, 0)]}, {"now": 300.0, "connections": []}], min_dead_flows=3)
many = [conn(f"m{i}", f"rr1---sn-c{i:03d}.googlevideo.com", 60, 0) for i in range(80)]
scenario("cluster-eviction", [{"now": 0.0, "connections": many}, {"now": 4.0, "connections": many}, {"now": 8.0, "connections": many + [conn("late", "rr1---sn-late.googlevideo.com", 60, 0)]}], min_dead_flows=1, max_clusters=10)
scenario("id-flood", [{"now": float(t * 4), "connections": [conn(f"f{t}-{i}", A, 60, 0) for i in range(30)]} for t in range(4)], min_dead_flows=100, max_seen=50)
scenario("small-thresholds", [{"now": float(t), "connections": [conn(f"p{t}", A, 10, 0)]} for t in range(12)], min_dead_flows=2, window_sec=3.0, silent_min_age_sec=0.0, min_age_sec=0.0)

# a seeded random walk
rng = random.Random(20261128)
ids = [f"c{i}" for i in range(14)]; counters = {i: [0, 0] for i in ids}; hosts_of = {i: rng.choice([A, B, C, A, A, "x.example.com"]) for i in ids}; now = 0.0; polls = []
for step in range(1500):
    now += rng.choice([0.5, 1.0, 2.0, 2.0, 4.0, 10.0, 40.0])
    live = [i for i in ids if rng.random() < 0.55]; body = []
    for i in live:
        up, down = counters[i]
        if rng.random() < 0.5: up += rng.choice([0, 20, 500])
        r = rng.random()
        if r < 0.08: down += rng.choice([2000, 70000, 200000])
        elif r < 0.12: down += rng.choice([1, 100, 5000])
        counters[i] = [up, down]; net = "tcp" if rng.random() > 0.05 else "udp"; ch = ["proxy"] if rng.random() > 0.05 else ["direct"]
        body.append(conn(i, hosts_of[i], up, down, network=net, chains=ch))
    if rng.random() < 0.05:
        for i in ids: hosts_of[i] = rng.choice([A, B, C, A, "x.example.com"]); counters[i] = [0, 0] if rng.random() < 0.5 else counters[i]
    polls.append({"now": now, "connections": body, "reset": rng.random() < 0.01})
walk_polls = polls
scenario("random-walk", polls)
scenario("random-walk-tight", polls, min_dead_flows=2, window_sec=30.0, healthy_grace_sec=20.0, silent_min_age_sec=1.0, min_age_sec=2.0, max_clusters=2)

def compact(c):
    m = c.get("metadata") or {}
    return {"id": c["id"], "host": m.get("host"), "sniff": m.get("sniffHost"), "net": m.get("network"), "chains": c.get("chains"), "up": c.get("upload"), "down": c.get("download")}
def expand(r):
    meta = {"host": r["host"], "network": r["net"]}
    if r["sniff"] is not None: meta["sniffHost"] = r["sniff"]
    return {"id": r["id"], "metadata": meta, "chains": r["chains"], "upload": r["up"], "download": r["down"]}
out = []
for sc in scenarios:
    walk = sc["name"].startswith("random-walk")
    if walk:   # the walk touches only the fields the tracker reads: stored compact, and the Python run on the rebuilt objects must equal the run on the real ones
        sc = {**sc, "polls": [{**p, "connections": [compact(c) for c in p["connections"]]} for p in sc["polls"]]}
    t = dv.DeadVideoClusterTracker(**sc["params"]); results = []
    for poll in sc["polls"]:
        if poll.get("reset"): t.reset()
        events = t.observe(poll["now"], [expand(c) for c in poll["connections"]] if walk else copy.deepcopy(poll["connections"]))
        results.append({"events": [{"kind": e.kind, "cluster": e.cluster, "flows": e.flows, "span": e.span_sec} for e in events], "active": t.active_dead(poll["now"])})
    out.append({**sc, "results": results, **({"polls": [], "polls_from": "random-walk"} if sc["name"] == "random-walk-tight" else {})})
hosts = [{"host": h, "cluster": dv.cluster_of(h)} for h in HOSTS + ["rr3---sn-q7ydn.googlevideo.com ", " RR3---sn-q7ydn.googlevideo.com", "x.googlevideo.com", "---sn-a.googlevideo.com", ".sn-a.googlevideo.com"]]
reasons = [{"since": s, "text": dv.excuse_reason(s)} for s in (0.0, 0.5, 0.999, 1.0, 1.5, 60.0)]
(OUT / "dead-cluster.golden.json").write_text(json.dumps({"scenarios": out, "hosts": hosts, "reasons": reasons}, ensure_ascii=False), encoding="utf-8")
kinds = {}
for sc in out:
    for r in sc["results"]:
        for e in r["events"]: kinds[e["kind"]] = kinds.get(e["kind"], 0) + 1
print(len(out), "scenarios,", sum(len(s["polls"]) for s in out), "polls; events:", kinds, "; file", (OUT / "dead-cluster.golden.json").stat().st_size // 1024, "KB")
