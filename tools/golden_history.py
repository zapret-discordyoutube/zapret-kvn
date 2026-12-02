"""Record what the Python per-program traffic collector and the traffic history make of REAL clash API answers (differential oracle for Kvn.Services.ProcessTrafficCollector and TrafficHistory).

Input: tests/Kvn.Tests/corpus/clash.recorded.json, the answers of `GET /connections` of a real sing-box session while a real VLESS server carried requests from two programs (the recorder test of RealCoreTests,
KVN_CAPTURE_CLASH=1). Python's clock is the recorded one, `os.path` is `ntpath` (the shipped app runs on Windows; this oracle runs on Linux). The history is driven through a whole session with scripted dates,
then loaded back from files with impossible counters, to cover the sanitizing and the daily totals.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_history.py
"""
import json, ntpath, os, sys, tempfile, time as time_module, types, urllib.request
from datetime import datetime, timezone, timedelta
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT))
from xray_fluent.platform.windows import process_traffic_collector as ptc   # noqa: E402
from xray_fluent.diagnostics import traffic_history as th                    # noqa: E402

recorded = json.loads((OUT / "clash.recorded.json").read_text(encoding="utf-8"))

# ---- the collector over the recorded sequence ----
ptc.os = types.SimpleNamespace(path=ntpath)
clock = {"now": 0.0}
class Reply:
    def __init__(self, data): self._data = data
    def __enter__(self): return self
    def __exit__(self, *a): return False
    def read(self): return self._data
current = {"payload": None}
urllib.request.urlopen = lambda req, timeout=None: Reply(json.dumps(current["payload"]).encode("utf-8"))
real_monotonic = time_module.monotonic
time_module.monotonic = lambda: clock["now"]
ptc.reset_connection_tracking()
snapshots = []
for item in recorded:
    current["payload"] = item["payload"]; clock["now"] = item["at"] + 1000.0
    stats = ptc.collect_process_stats(19090)
    snapshots.append([{"exe": s.exe, "upload": s.upload, "download": s.download, "connections": s.connections, "total_connections": s.total_connections, "route": s.route,
                       "proxy_bytes": s.proxy_bytes, "direct_bytes": s.direct_bytes, "top_host": s.top_host, "down_speed": s.down_speed, "up_speed": s.up_speed} for s in stats])
time_module.monotonic = real_monotonic

# ---- the history: a whole session with scripted dates ----
state = {"now": datetime(2026, 11, 28, 10, 0, 0, 123456, tzinfo=timezone.utc)}
class FakeDatetime(datetime):
    @classmethod
    def now(cls, tz=None): return state["now"] if tz is not None else state["now"].replace(tzinfo=None)
th.datetime = FakeDatetime
ids = {"n": 0}
def next_id():
    ids["n"] += 1; return f"id-{ids['n'] - 1}"
th.uuid = types.SimpleNamespace(uuid4=next_id)   # ids in order, so the two implementations can be compared as text
class Writer:
    def __init__(self): self.payloads = []
    def submit(self, payload, passphrase): self.payloads.append(payload)

def at(seconds): return datetime(2026, 11, 28, 10, 0, 0, 123456, tzinfo=timezone.utc) + timedelta(seconds=seconds)
log = []
def drive(storage, writer):
    # an old session (400 days ago) and a session from last month go in first, as files from earlier launches
    state["now"] = at(0)
    storage.start_session("Test node", "singbox")
    for index, stats in enumerate(snapshots):
        state["now"] = at(index * 0.4)
        storage.update_session({s["exe"]: (s["upload"], s["download"], s["route"]) for s in stats})
        if index % 7 == 6: storage.save_periodic()
    state["now"] = at(len(snapshots) * 0.4 + 5)
    storage.end_session()
    state["now"] = at(len(snapshots) * 0.4 + 3600)
    storage.start_session("Second node", "xray")
    storage.update_session({"chrome.exe": (1000, 2000, "proxy")}); storage.update_session({"chrome.exe": (1500, 2600, "direct"), "curl.exe": (10, 20, "direct")})
    state["now"] = at(len(snapshots) * 0.4 + 3700); storage.end_session()

ids["n"] = 0; writer = Writer(); storage = th.TrafficHistoryStorage(load=False); storage.set_writer(writer); drive(storage, writer)
state["now"] = at(len(snapshots) * 0.4 + 7200)
result = {
    "serialized": storage.serialize(), "writes": len(writer.payloads), "last_write": writer.payloads[-1],
    "sessions": [s.to_dict() for s in storage.get_sessions(30)], "daily": storage.get_daily_totals(30), "processes": storage.get_process_totals(30),
    "sessions_one_day": len(storage.get_sessions(1)), "daily_one_day": storage.get_daily_totals(1),
}

# ---- loading: impossible counters, a broken session, an old session, a daily table that disagrees ----
base = json.loads(storage.serialize())
broken = json.loads(json.dumps(base))
first = broken["sessions"][0]
first["total_upload"] = 10**18; first["total_download"] = -5
for entry in first["processes"].values(): entry["download"] = 10**19; break
broken["sessions"].append("not a session"); broken["sessions"].append({"id": "old", "started_at": "2024-01-02T03:04:05+00:00", "ended_at": "2024-01-02T04:00:00+00:00", "node_name": "Old", "mode": "singbox", "total_upload": 5, "total_download": 6, "processes": {"x.exe": {"upload": 5, "download": 6, "route": "proxy"}}})
broken["sessions"].append({"started_at": "2026-11-27T01:02:03Z", "node_name": "No id", "mode": "singbox", "total_upload": "7", "processes": {"a.exe": "oops"}})
broken["daily_totals"] = {"2026-11-28": {"upload": 1, "download": 2}}
loads = []
for name, text in (("sanitised", json.dumps(broken)), ("garbage", "{not json"), ("not-an-object", "[1,2]"), ("sessions-not-a-list", json.dumps({"sessions": 5, "daily_totals": 3})), ("clean", storage.serialize())):
    path = Path(tempfile.mkdtemp()) / "history.json"; path.write_text(text, encoding="utf-8"); th.TRAFFIC_HISTORY_FILE = path
    state["now"] = at(len(snapshots) * 0.4 + 7200); ids["n"] = 0
    loaded = th.TrafficHistoryStorage(load=True)
    loads.append({"name": name, "text": text, "serialized": loaded.serialize(), "file_after": path.read_text(encoding="utf-8") if path.exists() else None, "daily": loaded.get_daily_totals(3650), "sessions_all": len(loaded.get_sessions(3650)),
                  "sessions_30": len(loaded.get_sessions(30))})
# starting a session on a loaded history drops what is older than a year
path = Path(tempfile.mkdtemp()) / "history.json"; path.write_text(json.dumps(broken), encoding="utf-8"); th.TRAFFIC_HISTORY_FILE = path
ids["n"] = 0; loaded = th.TrafficHistoryStorage(load=True); state["now"] = at(86400 * 3); loaded.start_session("After load", "singbox"); loaded.end_session()
cleanup = {"serialized": loaded.serialize(), "sessions_all": len(loaded.get_sessions(3650)), "daily": loaded.get_daily_totals(3650)}
import ast
src = (ROOT / "xray_fluent" / "ui" / "history_page.py").read_text(encoding="utf-8"); ns = {}
exec(compile(ast.Module(body=[n for n in ast.parse(src).body if isinstance(n, ast.FunctionDef) and n.name == "_fmt_bytes"], type_ignores=[]), "history_page", "exec"), ns)
samples = [0, 1, 1023, 1024, 1025, 1280, 1536, 2560, 1310720, 1048576, 1048576 + 52428, 5 * 1024 ** 2 + 524288, 1024 ** 3, 1024 ** 3 + 5368709, 3 * 1024 ** 3 + 10737418, 1024 ** 4 * 1.5, 1024 ** 5, 7 * 1024 ** 6, 2 ** 63 - 1, -5]
formats = [[int(v), ns["_fmt_bytes"](int(v))] for v in samples]
(OUT / "history.golden.json").write_text(json.dumps({"formats": formats, "snapshots": snapshots, "result": result, "loads": loads, "cleanup": cleanup}, ensure_ascii=False), encoding="utf-8")
print("snapshots", len(snapshots), "programs", sorted({s["exe"] for snap in snapshots for s in snap}), "writes", result["writes"])
