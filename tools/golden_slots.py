"""Record what the Python service-slot modules make of the REAL template and of real corpus servers (differential oracle for Kvn.Slots): the catalog, the writer (`apply_slots` / `enabled_slots` on the real
sing-box template and on edited forms of it), the assignment of servers (`assign_slots`), the YouTube rescue and the runtime plan (`plan_slots`, helper config, helper direct routes).
Servers are the corpus links of tools/golden_links.py parsed by the Python importer; their state (alive, speed, ping, order) is seeded deterministically and varied on purpose so ties and failed checks occur.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_slots.py"""
import copy, itertools, json, os, random, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.slots import catalog, config_writer as cw, assigner, rescue, runtime_plan as rp   # noqa: E402
from xray_fluent.application.protocol_core import protocol_core, ProtocolCore                      # noqa: E402
from xray_fluent.engines.singbox.config_builder import build_singbox_outbound                      # noqa: E402
from xray_fluent.importer.link_parser import parse_single                                          # noqa: E402

template = json.loads((OUT / "template.json").read_text(encoding="utf-8"))
catalog_out = [{"id": s.id, "title": s.title, "domains": list(s.domain_suffixes), "processes": list(s.process_names), "cidrs": list(s.ip_cidrs)} for s in catalog.BUILT_IN]

# ---- the writer: the real template and edited forms of it ----
def variants():
    base = copy.deepcopy(template); yield "template", base
    v = copy.deepcopy(base); [s.pop("detour") for s in v["dns"]["servers"] if s.get("detour") == "proxy"]; yield "dns-without-node-detour", v
    v = copy.deepcopy(base); v["dns"]["servers"].append({"type": "fallback", "tag": "vpn-node-dns", "servers": ["vpn-node-dns-udp", "vpn-node-dns-tcp"], "strategy": "sequential", "timeout": "4s"}); yield "dns-with-race", v
    v = copy.deepcopy(base); v["dns"].pop("strategy"); yield "dns-without-strategy", v
    v = copy.deepcopy(base); v["dns"]["strategy"] = ""; yield "dns-empty-strategy", v
    v = copy.deepcopy(base); v["route"]["rules"] = [r for r in v["route"]["rules"] if not (r.get("action", "route") == "route" and r.get("outbound") == "proxy")]; yield "no-proxy-rule", v
    v = copy.deepcopy(base); v["route"]["rules"] = [r for r in v["route"]["rules"] if not (r.get("action", "route") == "route" and r.get("outbound") in ("proxy", "direct") and "rule_set" in r)]; v["route"]["rules"] = [r for r in v["route"]["rules"] if r.get("outbound") != "proxy"]; yield "no-proxy-no-ruleset-direct", v
    v = copy.deepcopy(base); v.pop("dns"); yield "no-dns", v
    v = copy.deepcopy(base); v.pop("route"); yield "no-route", v
    v = copy.deepcopy(base); v["outbounds"] = [x for x in v["outbounds"]] + ["junk", 5, None, {"no": "tag"}]; v["route"]["rules"] += ["junk", 5, None]; v["dns"]["servers"] += ["junk", None]; v["dns"]["rules"] = (v["dns"].get("rules") or []) + ["junk", 7]; yield "junk-in-arrays", v
    v = copy.deepcopy(base); v["dns"]["servers"].append({"type": "udp", "server": "9.9.9.9", "detour": "proxy"}); yield "dns-server-without-tag", v
    v = copy.deepcopy(base); v["dns"]["servers"].append({"type": "udp", "tag": "vpn-node-dns-udp2", "server": "1.1.1.1", "detour": "proxy"}); yield "two-udp-node-dns", v
    v = copy.deepcopy(base); v["outbounds"].append({"type": "selector", "tag": "zapret-slot-user-mine", "outbounds": ["proxy"]}); v["route"]["rules"].insert(3, {"domain_suffix": ["x.test"], "action": "route", "outbound": "zapret-slot-user-mine"}); yield "user-block-with-slot-prefix", v
    v = copy.deepcopy(base); v["outbounds"].append({"type": "selector", "tag": "zapret-slot-bogus", "outbounds": ["proxy"]}); yield "unknown-slot-selector", v

subsets = [list(c) for r in range(4) for c in itertools.combinations(["ai", "youtube", "telegram"], r)]
chains = [[s] for s in subsets] + [[subsets[7], []], [[], subsets[7]], [subsets[1], subsets[2]], [subsets[3], subsets[6]], [subsets[7], subsets[7]], [subsets[3], subsets[3], subsets[5]], [["bogus"], ["youtube", "bogus"]]]
writer, blobs = [], {}
import hashlib
def blob(doc):
    key = hashlib.sha256(json.dumps(doc, sort_keys=True).encode()).hexdigest()[:16]; blobs.setdefault(key, doc); return key
variant_docs = {}
for name, cfg in variants():
    variant_docs[name] = cfg
    for chain in chains:
        cur = copy.deepcopy(cfg); steps = []
        for enabled in chain:
            before = copy.deepcopy(cur)
            try: cur = cw.apply_slots(cur, enabled); err = None
            except Exception as e: err = type(e).__name__; steps.append({"enabled": enabled, "error": err}); break
            steps.append({"enabled": enabled, "result": blob(cur), "enabled_after": sorted(cw.enabled_slots(cur))})
        writer.append({"variant": name, "steps": steps})
# a user who moved the YouTube rule and edited the selector keeps it (idempotent: nothing is added back)
moved = cw.apply_slots(template, ["youtube", "ai"]); rules = moved["route"]["rules"]; yt = next(r for r in rules if r.get("outbound") == "zapret-slot-youtube"); rules.remove(yt); rules.append(yt)
moved["outbounds"][[o.get("tag") for o in moved["outbounds"]].index("zapret-slot-youtube")]["default"] = "proxy"; moved["outbounds"][[o.get("tag") for o in moved["outbounds"]].index("zapret-slot-ai")]["outbounds"].append("direct")
variant_docs["user-edited"] = moved
writer.append({"variant": "user-edited", "steps": [{"enabled": e, "result": blob(cw.apply_slots(moved, e)), "enabled_after": sorted(cw.enabled_slots(cw.apply_slots(moved, e)))} for e in (["youtube", "ai"], ["youtube", "ai", "telegram"], ["ai"])], "from_blob": True})

# ---- the servers ----
links, seen, per = [], set(), {}
for rec in json.loads((OUT / "links.golden.json").read_text(encoding="utf-8")):
    if rec.get("ok") and rec["input"] not in seen and "\n" not in rec["input"] and rec["scheme"] != "naive" and per.get(rec["scheme"], 0) < 6 and len(links) < 60:
        seen.add(rec["input"]); per[rec["scheme"]] = per.get(rec["scheme"], 0) + 1; links.append(rec["input"])
nodes = []
for i, link in enumerate(links):
    try: node = parse_single(link)
    except Exception: continue
    node.id = f"n{len(nodes):02d}"; nodes.append(node)
def core_name(n): return protocol_core(n).value
cores = {n.id: core_name(n) for n in nodes}
def node_record(n): return {"id": n.id, "name": n.name, "scheme": n.scheme, "server": n.server, "port": n.port, "link": n.link, "outbound": n.outbound, "core": cores[n.id]}

rng = random.Random(20261128)
def scatter():
    for n in nodes:
        n.is_alive = rng.choice([None, True, True, False]); n.speed_mbps = rng.choice([None, 0.0, 3.5, 3.5, 12.25, 40.0]); n.ping_ms = rng.choice([None, -1, 0, 35, 35, 80, 220]); n.sort_order = rng.choice([0, 0, 1, 2])
def state(n): return {"id": n.id, "alive": n.is_alive, "speed": n.speed_mbps, "ping": n.ping_ms, "order": n.sort_order, "server": n.server, "core": cores[n.id]}

slot_orders = [["ai", "youtube", "telegram"], ["youtube"], ["telegram", "ai"], ["youtube", "ai"], ["ai", "youtube", "telegram", "extra"], []]
assign = []
for scenario in range(160):
    scatter(); ids = [n.id for n in nodes]
    host_map = {}
    if scenario % 3 == 0:   # sibling entries of one machine: shared address keys on top of the host name
        for k in range(0, len(nodes) - 1, 3): key = f"10.9.{k}.1"; host_map[nodes[k].id] = {key}; host_map[nodes[k + 1].id] = {key}
    def keys(n, host_map=host_map): return frozenset(host_map.get(n.id, set())) | assigner.default_host_keys(n)
    slots = rng.choice(slot_orders); main = rng.choice(ids + [None, "ghost"])
    pins = {s: rng.choice(ids + ["ghost", ""]) for s in slots if rng.random() < 0.6}
    failed = {s: set(rng.sample(ids, rng.randint(0, 4))) for s in slots if rng.random() < 0.4}
    pool = nodes[: rng.randint(0, 6)] if scenario % 3 == 0 else nodes
    res = assigner.assign_slots(slots, pool, main_node_id=main, pins=pins, failed=failed, host_keys=keys)
    assign.append({"pool": [state(n) for n in pool], "host_keys": {k: sorted(v) for k, v in host_map.items()}, "slots": slots, "main": main, "pins": pins, "failed": {k: sorted(v) for k, v in failed.items()},
                   "result": [{"slot": a.slot_id, "node": a.node.id if a.node else None, "pinned": a.pinned, "reason": a.reason} for a in res]})

rescues = []
for scenario in range(120):
    scatter(); ids = [n.id for n in nodes]; host_map = {}
    if scenario % 2 == 0:
        for k in range(0, len(nodes) - 1, 3): key = f"10.8.{k}.1"; host_map[nodes[k].id] = {key}; host_map[nodes[k + 1].id] = {key}
    def keys(n, host_map=host_map): return frozenset(host_map.get(n.id, set())) | assigner.default_host_keys(n)
    others = {s: rng.choice(ids) for s in ("ai", "telegram") if rng.random() < 0.6}; failed = {"youtube": set(rng.sample(ids, rng.randint(0, 5)))} if rng.random() < 0.6 else {}
    reachable_ids = set(rng.sample(ids, rng.randint(0, len(ids)))) if scenario % 4 else set(ids)
    current = rng.choice(ids + [None, "ghost"]); main = rng.choice(ids + [None]); now = 1000.0; last = rng.choice([None, 1000.0 - 10, 1000.0 - 89.9, 1000.0 - 90.0, 1000.0 - 400])
    d = rescue.youtube_rescue(current_id=current, nodes=nodes, main_node_id=main, other_slots=others, failed=failed, reachable=lambda n, r=reachable_ids: n.id in r, now=now, last_move_at=last, host_keys=keys)
    rescues.append({"pool": [state(n) for n in nodes], "host_keys": {k: sorted(v) for k, v in host_map.items()}, "current": current, "main": main, "others": others, "failed": {k: sorted(v) for k, v in failed.items()},
                    "reachable": sorted(reachable_ids), "now": now, "last": last, "move": d.move, "node": d.node.id if d.node else None, "reason": d.reason})

# ---- the runtime plan: the real template with the slots written, servers assigned, relays and helpers planned ----
plans_out = []
class Counter:
    def __init__(self): self.n = 11820
    def __call__(self): self.n += 1; return self.n - 1
for scenario in range(60):
    scatter(); ids = [n.id for n in nodes]
    enabled = rng.choice(subsets[1:]); cfg = cw.apply_slots(template, enabled); slots = rp.slot_selector_ids(cfg)
    main = rng.choice(ids + [None]); res = assigner.assign_slots(slots, nodes, main_node_id=main, pins={}, failed={}, host_keys=assigner.default_host_keys)
    if scenario % 2 == 0: res = [assigner.SlotAssignment(a.slot_id, nodes[rng.randrange(len(nodes))] if rng.random() < 0.8 else None) for a in res]   # any server, also a sing-box-core one in or outside the provider
    by_id = {n.id: n for n in nodes}
    provider = {n.id: f"__app_nodes/node_{n.id}" for n in nodes if cores[n.id] == "sing-box"} if scenario % 3 else {}
    helpers_allowed = scenario % 7 != 0
    runtime = copy.deepcopy(cfg); counter = Counter()
    # a user's own direct process rule, so the helper route does not duplicate what is already there
    if scenario % 5 == 0: runtime.setdefault("route", {}).setdefault("rules", []).insert(0, {"process_path": ["C:\\\\x\\\\xray-slot-ai.exe"], "action": "route", "outbound": "direct"})
    runtime_before = copy.deepcopy(runtime)
    def native(node, tag): return build_singbox_outbound(node, tag=tag)
    plans = rp.plan_slots(runtime, {a.slot_id: a.node for a in res}, main_node_id=main, provider_tags=provider, provider_tag="__app_nodes", allocate_port=counter, credentials=lambda p: (f"u-{p}", f"p-{p}"),
                          build_native_outbound=native, helpers_allowed=helpers_allowed)
    rp.ensure_helper_direct_routes(runtime, plans, lambda core, slot: f"C:\\\\runtime\\\\slots\\\\{core.value}-slot-{slot}.exe")
    plans_out.append({"config": runtime_before, "assignments": {a.slot_id: (node_record(a.node) if a.node else None) for a in res}, "main": main, "provider": provider, "helpers_allowed": helpers_allowed, "runtime": runtime,
                      "plans": [{"slot": p.slot_id, "member": p.member_tag, "helper": ({"core": p.helper.core.value, "node": p.helper.node.id, "port": p.helper.relay_port, "user": p.helper.username, "password": p.helper.password} if p.helper else None),
                                 "note": p.note, "server": p.server_id, "relay": ({"tag": p.relay.tag, "port": p.relay.port, "user": p.relay.username, "password": p.relay.password} if p.relay else None)} for p in plans]})
helper_cfgs = []
for n in nodes:
    if cores[n.id] == "xray":
        h = rp.SlotHelper(ProtocolCore.XRAY, n, 11833, "hu", "hp"); helper_cfgs.append({"node": node_record(n), "config": rp.xray_helper_config(h, {"protocol": "vless", "tag": "x", "settings": {}})})
        break
(OUT / "slots.golden.json").write_text(json.dumps({"catalog": catalog_out, "variants": variant_docs, "blobs": blobs, "writer": writer, "nodes": [node_record(n) for n in nodes], "assign": assign, "rescue": rescues, "plans": plans_out, "xray_helper": helper_cfgs}, ensure_ascii=False), encoding="utf-8")
sizes = (OUT / "slots.golden.json").stat().st_size
print(len(writer), "writer chains,", len(nodes), "nodes,", len(assign), "assign,", len(rescues), "rescue,", len(plans_out), "plans;", sizes // 1024, "KB; cores:", sorted(set(cores.values())))
print("assign scenarios with a slot following main:", sum(1 for a in assign if any(r["node"] is None for r in a["result"])), "; pinned:", sum(1 for a in assign if any(r["pinned"] for r in a["result"])), "; reasons:", sorted({r["reason"] for a in assign for r in a["result"] if r["reason"]}))
print("rescue moves:", sum(1 for r in rescues if r["move"]), "of", len(rescues), "; reasons:", sorted({r["reason"] for r in rescues if r["reason"]}))
print("plan members:", sorted({p["member"].split("/")[0][:24] for pl in plans_out for p in pl["plans"]}), "; notes:", sorted({p["note"][:30] for pl in plans_out for p in pl["plans"] if p["note"]}))
