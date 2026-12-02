"""Record what the Python "smart check" (application/smart_switch_service.py) does over scripted and random timelines (differential oracle for Kvn.Services.SmartSwitch).

The REAL module is driven: its pure policy and its flow functions (`check_smart_switch`, `on_current_probe_measured`, `on_candidate_result`, `on_candidates_done`, `cancel_smart_check`), with a stand-in controller (the attributes
the module reads, nothing else), stand-in workers (the measurements arrive when the script says so) and the real corpus servers (parsed by the Python importer; `should_skip_speed_test` and `node_is_maintenance` decide who may be a
candidate). After every operation the log lines, the statuses, the selection calls and the state are recorded. The random walks create their operations from the recorded state, so every branch of the flow is visited.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_smart.py"""
import json, os, random, sys, types
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.application import smart_switch_service as sm                    # noqa: E402
from xray_fluent.network import probe_gate                                         # noqa: E402
from xray_fluent.network.speed_test_worker import should_skip_speed_test           # noqa: E402
from xray_fluent.engines.hysteria.runtime_contract import node_is_maintenance      # noqa: E402
from xray_fluent.importer.link_parser import parse_single                          # noqa: E402

links, seen, per = [], set(), {}
for rec in json.loads((OUT / "links.golden.json").read_text(encoding="utf-8")):
    if rec.get("ok") and rec["input"] not in seen and "\n" not in rec["input"] and rec["scheme"] != "naive" and per.get(rec["scheme"], 0) < 4 and len(links) < 24:
        seen.add(rec["input"]); per[rec["scheme"]] = per.get(rec["scheme"], 0) + 1; links.append(rec["input"])
NODES = []
for link in links:
    try: n = parse_single(link)
    except Exception: continue
    n.id = f"n{len(NODES):02d}"; NODES.append(n)
rng0 = random.Random(7)
for n in NODES:
    n.speed_mbps = rng0.choice([None, 0.0, 0.3, 1.5, 6.0, 30.0]); n.ping_ms = rng0.choice([None, 20, 60, 60, 150]); n.is_alive = rng0.choice([None, True, True, False]); n.sort_order = rng0.choice([0, 0, 1])
NODES[1].name = "Maintenance"; NODES[2].group = "техработы"
node_rows = [{"id": n.id, "name": n.name, "server": n.server, "speed": n.speed_mbps, "ping": n.ping_ms, "alive": n.is_alive, "order": n.sort_order, "maintenance": node_is_maintenance(n), "measurable": not should_skip_speed_test(n)[0], "scheme": n.scheme} for n in NODES]

class Sig:
    def __init__(self): self.slots = []
    def connect(self, f): self.slots.append(f)
class Worker:
    def __init__(self, kind, index, arg): self.kind, self.index, self.arg = kind, index, arg; self.measured = Sig(); self.result = Sig(); self.completed = Sig(); self.cancelled = False
    def start(self): pass
    def cancel(self): self.cancelled = True
    def wait(self, ms): pass
    def isRunning(self): return False

class Ctl:
    def __init__(self):
        self.state = types.SimpleNamespace(settings=types.SimpleNamespace(auto_switch_enabled=True, auto_reconnect_enabled=True, auto_switch_low_speed_enabled=True, xray_path=""), nodes=NODES, selected_node_id=NODES[0].id)
        self.connected = True; self._switching = False; self._reconnecting = False; self._connecting = False; self._disconnecting = False
        self._active_session = types.SimpleNamespace(http_port=10809, tun_mode=False)
        self._smart_switch_manual_at = 0.0; self._auto_switch_warmup_until = 0.0; self._speed_worker = None; self.ping = types.SimpleNamespace(busy=False)
        self.logs, self.statuses, self.selected = [], [], []; self.available = None; self.last_switch = None
        self.status = types.SimpleNamespace(emit=lambda level, text: self.statuses.append([level, text]))
    @property
    def selected_node(self): return next((n for n in NODES if n.id == self.state.selected_node_id), None)
    def _log(self, text): self.logs.append(text)
    def set_selected_node(self, node_id, source=None): self.selected.append(node_id); self.state.selected_node_id = node_id
    def _rotation_available_ids(self): return self.available
    def _on_smart_probe_measured(self, *a): pass
    def _on_smart_candidate_result(self, *a): pass
    def _on_smart_candidates_done(self, *a): pass

def snapshot(state):
    return {"phase": state.phase, "low_since": state.low_since, "observed": state.observed_node_id, "cooldown": state.cooldown_until, "hold": state.hold_until, "node": state.node_id, "current_bps": state.current_bps,
            "candidates": list(state.candidate_ids), "results": {k: v for k, v in state.results.items()}, "slow_until": dict(state.slow_until), "switch_times": list(state.switch_times), "false_alarms": dict(state.false_alarms),
            "reason": state.reason, "dead_clusters": list(state.dead_clusters), "window_bytes": state.window_bytes, "generation": state.generation, "dead_notice": state.dead_notice_at, "suspicion": state.suspicion}

def run(ops, adaptive=None):
    """Plays the operations (or creates them adaptively) and returns the recorded timeline."""
    sm_state = None; ctl = Ctl(); workers = []; clock = {"now": 0.0}
    probe_gate.GATE = probe_gate.ProbeGate(clock=lambda: clock["now"]); sm.probe_gate = probe_gate
    def make_probe(port): w = Worker("current", len(workers), port); workers.append(w); return w
    def make_cands(controller, nodes): w = Worker("candidates", len(workers), [n.id for n in nodes]); workers.append(w); return w
    sm.create_probe_worker = make_probe; sm.create_candidate_worker = make_cands; sm._track_worker = lambda state, worker: None
    state = sm.smart_state(ctl); timeline = []; played = []; step = 0; previous = [None]
    def resolve(op):
        op = dict(op)
        if op.get("worker") in ("cur", "cands"):
            ws = [w for w in workers if w.kind == ("current" if op["worker"] == "cur" else "candidates")]; op["worker"] = ws[-1].index if ws else None
        if isinstance(op.get("id"), str) and op["id"].startswith("CAND"):
            i = int(op["id"][4:]); op["id"] = state.candidate_ids[i] if len(state.candidate_ids) > i else "nXX"
        return op
    while True:
        op = adaptive(step, ctl, state, workers) if adaptive else (ops[step] if step < len(ops) else None)
        if op is None: break
        op = resolve(op); step += 1; played.append(op); before = (len(ctl.logs), len(ctl.statuses), len(ctl.selected), len(workers))
        clock["now"] = op.get("now", clock["now"]); kind = op["op"]
        if kind == "check": sm.check_smart_switch(ctl, op["down"], traffic_valid=op.get("valid", True), demand=op.get("demand"), now=op["now"], dead_clusters=op.get("dead"))
        elif kind == "probe": sm.on_current_probe_measured(ctl, workers[op["worker"]] if op["worker"] is not None else None, op["bps"], now=op["now"])
        elif kind == "result": sm.on_candidate_result(ctl, workers[op["worker"]] if op["worker"] is not None else None, op["id"], op["mbps"])
        elif kind == "done": sm.on_candidates_done(ctl, workers[op["worker"]] if op["worker"] is not None else None, now=op["now"])
        elif kind == "cancel": sm.cancel_smart_check(ctl, op["reason"])
        elif kind == "set":
            for key, value in op["attrs"].items():
                if key.startswith("settings."): setattr(ctl.state.settings, key[9:], value)
                elif key == "http_port": ctl._active_session.http_port = value
                elif key == "tun_mode": ctl._active_session.tun_mode = value
                elif key == "busy": ctl.ping.busy = value
                elif key == "speed_running": ctl._speed_worker = types.SimpleNamespace(isRunning=lambda v=value: v)
                elif key == "selected": ctl.state.selected_node_id = value
                elif key == "available": ctl.available = None if value is None else set(value)
                elif key == "nodes_count": ctl.state.nodes = NODES[: value]
                elif key == "transition": ctl._transition_active = value
                else: setattr(ctl, key, value)
        elif kind == "manual": sm.note_manual_selection(ctl, now=op["now"])
        snap = snapshot(state); entry = {"logs": ctl.logs[before[0]:], "statuses": ctl.statuses[before[1]:], "selected": ctl.selected[before[2]:], "workers": [[w.kind, w.index, w.arg] for w in workers[before[3]:]]}
        if snap != previous[0]: entry["state"] = snap; previous[0] = snap
        entry = {k: v for k, v in entry.items() if v or k == "state"}; timeline.append(entry)
    return played, timeline

def check(now, down=0.0, demand=None, dead=None, valid=True): return {"op": "check", "now": now, "down": down, "demand": demand, "dead": dead, "valid": valid}
LOWDEMAND = {"active": 3, "growing": 2, "down_bps": 20000.0}
def slow_run(t0):   # the demand, then the ripe suspicion at +20 s
    ops = [check(t0 + i, 5000.0, LOWDEMAND) for i in range(0, 22)]
    return ops
scenarios = []
def scenario(name, ops): scenarios.append({"name": name, "ops": ops})
# 1. slow server confirmed, a better candidate takes over
a = slow_run(100.0); w = lambda i: i
scenario("slow-confirmed-switch", a + [{"op": "probe", "worker": "cur", "bps": 40000.0, "now": 125.0}, {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 2.0}, {"op": "done", "worker": "cands", "now": 130.0}, check(131.0, 5000.0, LOWDEMAND)])
scenario("false-alarm-grows", a + [{"op": "probe", "worker": "cur", "bps": 500000.0, "now": 125.0}] + [check(125.0 + 1 + i * 400, 5000.0, LOWDEMAND) for i in range(0, 2)] + slow_run(1000.0) + [{"op": "probe", "worker": "cur", "bps": 300000.0, "now": 1030.0}] + slow_run(2500.0) + [{"op": "probe", "worker": "cur", "bps": 300000.0, "now": 2530.0}] + slow_run(5000.0) + [{"op": "probe", "worker": "cur", "bps": 300000.0, "now": 5030.0}])
scenario("nothing-came", a + [{"op": "probe", "worker": "cur", "bps": None, "now": 125.0}, check(130.0, 5000.0, LOWDEMAND)])
scenario("no-candidate-better", a + [{"op": "probe", "worker": "cur", "bps": 100000.0, "now": 125.0}, {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 0.15}, {"op": "done", "worker": "cands", "now": 130.0}])
scenario("stale-worker-ignored", a + [{"op": "probe", "worker": None, "bps": 1.0, "now": 125.0}, {"op": "probe", "worker": "cur", "bps": 100000.0, "now": 126.0}, {"op": "result", "worker": 0, "id": "CAND0", "mbps": 9.0}, {"op": "result", "worker": "cands", "id": "nXX", "mbps": 9.0}, {"op": "probe", "worker": 0, "bps": 5.0, "now": 127.0}, {"op": "done", "worker": 0, "now": 128.0}, {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 9.0}, {"op": "done", "worker": "cands", "now": 129.0}])
scenario("dead-cluster-switch", [check(10.0, 0.0, None, ["sn-aaa"]), {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 1.0}, {"op": "done", "worker": "cands", "now": 20.0}, check(25.0, 0.0, None, ["sn-aaa"])])
scenario("dead-cluster-nothing", [check(10.0, 0.0, None, ["sn-aaa", "sn-bbb"]), {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 0.01}, {"op": "done", "worker": "cands", "now": 20.0}, check(30.0, 0.0, None, ["sn-aaa"]), check(400.0, 0.0, None, ["sn-aaa"])])
for name, attrs in [("auto-off", {"settings.auto_switch_enabled": False}), ("reconnect-off", {"settings.auto_reconnect_enabled": False}), ("lowspeed-off", {"settings.auto_switch_low_speed_enabled": False}), ("disconnected", {"connected": False}), ("switching", {"_switching": True}),
                    ("transition", {"transition": True}), ("one-node", {"nodes_count": 1}), ("ping-busy", {"busy": True}), ("speed-running", {"speed_running": True}), ("warmup", {"_auto_switch_warmup_until": 500.0}), ("manual", {"_smart_switch_manual_at": 90.0})]:
    scenario("gate-" + name, [{"op": "set", "attrs": attrs}, check(100.0, 0.0, None, ["sn-aaa"]), check(150.0, 0.0, None, ["sn-aaa"]), check(401.0, 0.0, None, ["sn-aaa"]), check(1000.0, 0.0, None, ["sn-aaa"])] + slow_run(1100.0))
scenario("no-port", [{"op": "set", "attrs": {"http_port": 0}}] + a + [check(200.0, 5000.0, LOWDEMAND)])
scenario("tun-probe", [{"op": "set", "attrs": {"tun_mode": True, "http_port": 0}}] + a)
scenario("deadline", a + [check(130.0, 5000.0, LOWDEMAND), check(260.0, 5000.0, LOWDEMAND), check(270.0, 5000.0, LOWDEMAND)])
scenario("selected-changed", a + [{"op": "set", "attrs": {"selected": "n03"}}, {"op": "probe", "worker": "cur", "bps": 1000.0, "now": 125.0}])
scenario("cancel-mid", a + [{"op": "cancel", "reason": "test"}, {"op": "cancel", "reason": "again"}])
scenario("pool-restricts", [{"op": "set", "attrs": {"available": ["n07", "n08"]}}] + a + [{"op": "probe", "worker": "cur", "bps": 1000.0, "now": 125.0}, {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 4.0}, {"op": "done", "worker": "cands", "now": 130.0}])
scenario("pool-without-candidates", [{"op": "set", "attrs": {"available": ["nzz"]}}] + a + [{"op": "probe", "worker": "cur", "bps": 1000.0, "now": 125.0}])
scenario("hourly-limit", sum([slow_run(1000.0 * k + 100) + [{"op": "probe", "worker": "cur", "bps": 1000.0, "now": 1000.0 * k + 125}, {"op": "result", "worker": "cands", "id": "CAND0", "mbps": 5.0}, {"op": "done", "worker": "cands", "now": 1000.0 * k + 130}, {"op": "set", "attrs": {"selected": "n00"}}] for k in range(0, 6)], []))
scenario("invalid-traffic", [check(100.0 + i, 5000.0, LOWDEMAND, None, False) for i in range(0, 30)])
scenario("fast-total-lifts", [check(100.0 + i, 200000.0, LOWDEMAND) for i in range(0, 30)])
scenario("demand-stale", [check(100.0, 5000.0, LOWDEMAND)] + [check(100.0 + i, 5000.0, None) for i in range(1, 30)])
scenario("window-too-small", [check(100.0 + i, 5000.0, {"active": 2, "growing": 1, "down_bps": 100.0}) for i in range(0, 60)])

def adaptive_factory(seed, length):
    r = random.Random(seed); clock = {"t": 50.0}
    def pick(step, ctl, state, workers):
        if step >= length: return None
        clock["t"] += r.choice([0.5, 1, 1, 2, 5, 30, 150, 700])
        roll = r.random(); now = clock["t"]
        if roll < 0.12:
            attrs = r.choice([{"settings.auto_switch_enabled": r.random() < 0.9}, {"connected": r.random() < 0.95}, {"busy": r.random() < 0.1}, {"speed_running": r.random() < 0.1}, {"selected": r.choice([n.id for n in NODES])},
                              {"_auto_switch_warmup_until": now + r.choice([0, 20, 200])}, {"http_port": r.choice([0, 10809])}, {"tun_mode": r.random() < 0.3}, {"available": r.choice([None, ["n03", "n04", "n05"], []])}, {"nodes_count": r.choice([1, 5, len(NODES)])}, {"settings.auto_switch_low_speed_enabled": r.random() < 0.9}])
            return {"op": "set", "attrs": attrs, "now": now}
        if roll < 0.2: return {"op": "manual", "now": now}
        if state.phase == sm.PHASE_PROBE_CURRENT and roll < 0.7:
            live = [w for w in workers if w.kind == "current"]
            return {"op": "probe", "worker": (live[-1].index if live and r.random() < 0.9 else (live[0].index if live else None)), "bps": r.choice([None, 0.0, 5000.0, 90000.0, 140000.0, 900000.0]), "now": now}
        if state.phase == sm.PHASE_PROBE_CANDIDATES and roll < 0.7:
            live = [w for w in workers if w.kind == "candidates"]
            if not live: return check(now, 3000.0, LOWDEMAND)
            w = live[-1]
            if r.random() < 0.6: return {"op": "result", "worker": w.index, "id": r.choice(w.arg + ["nXX"]), "mbps": r.choice([None, 0.0, 0.05, 0.4, 3.0, 20.0]), "now": now}
            return {"op": "done", "worker": w.index, "now": now}
        if roll < 0.23: return {"op": "cancel", "reason": "fuzz"}
        if r.random() < 0.15: return check(now, r.choice([0.0, 3000.0, 200000.0]), None, r.choice([None, ["sn-aaa"], ["sn-aaa", "sn-bbb"]]), r.random() < 0.95)
        return check(now, r.choice([0.0, 3000.0, 3000.0, 200000.0]), r.choice([LOWDEMAND, LOWDEMAND, {"active": 3, "growing": 0, "down_bps": 100.0}, {"active": 0, "growing": 0, "down_bps": 0.0}, None]), None, r.random() < 0.95)
    return pick

out = []
for sc in scenarios:
    played, timeline = run(sc["ops"]); out.append({"name": sc["name"], "ops": played, "timeline": timeline})
for seed in range(12):
    played, timeline = run(None, adaptive_factory(seed, 700)); out.append({"name": f"fuzz-{seed}", "ops": played, "timeline": timeline})
decisions = [{"current": c, "results": res, "decision": sm.decide(c, res)} for c in (0.0, 1000.0, 60000.0, 131072.0) for res in ({}, {"a": None}, {"a": 0.0}, {"a": 100000.0}, {"a": 131072.0}, {"a": 262144.0}, {"a": 300000.0, "b": 500000.0}, {"a": 500000.0, "b": 500000.0})]
policy = []
for demand in (None, {"active": 0, "growing": 0, "down_bps": 0}, {"active": 3, "growing": 1, "down_bps": 50000.0}, {"active": 3, "growing": 1, "down_bps": 200000.0}):
    st = sm.SmartSwitchState(); res = [sm.observe(st, t * 2.0, 1000.0, True, demand) for t in range(0, 40)]; policy.append({"demand": demand, "ripe": res, "low_since": st.low_since, "window": st.window_bytes})
counts = {"logs": sum(len(t.get("logs", [])) for o in out for t in o["timeline"]), "switches": sum(len(t.get("selected", [])) for o in out for t in o["timeline"]), "ops": sum(len(o["ops"]) for o in out)}
(OUT / "smart.golden.json").write_text(json.dumps({"nodes": node_rows, "runs": out, "decisions": decisions, "policy": policy}, ensure_ascii=False), encoding="utf-8")
print(len(out), "runs;", counts, "; file", (OUT / "smart.golden.json").stat().st_size // 1024, "KB")
print("distinct log shapes:", len({l.split(':')[0][:40] for o in out for t in o["timeline"] for l in t.get("logs", [])}), "; nodes measurable:", sum(1 for n in node_rows if n["measurable"]), "of", len(node_rows))
