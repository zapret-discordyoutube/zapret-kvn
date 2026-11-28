"""Record what the Python `service_check.judge` and `summary_text` make of series of timings (differential oracle for Kvn.Cores.ServiceCheck).

The judge is pure: it takes the time to the first byte of every request, per name, and the region answers. The series are shaped like what the real check meets (fast, slow, one long wait among quick answers, a name that does not
open, an open name with a refusing region, a broken connection in the middle) and every boundary of the thresholds is walked on both sides. Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_services.py"""
import json, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.network import service_check as sc   # noqa: E402

spec_yt, spec_dc, spec_gem = sc.SERVICES[0], sc.SERVICES[1], next(s for s in sc.SERVICES if s.key == "gemini")
def run(host, times=(), failed=False, reason=""): return sc.EndpointRun(host, tuple(times), failed, reason)
cases = {}
def add(name, spec, runs, geo=()): cases[name] = (spec, runs, list(geo))
add("fast", spec_yt, [run("a", [120, 130, 125, 140]), run("b", [110, 115, 118])])
add("single-request", spec_yt, [run("a", [300]), run("b", [310])])
add("slow-median", spec_yt, [run("a", [2600, 2700, 2900, 3000]), run("b", [2800, 2750])])
add("slow-just-under", spec_yt, [run("a", [2499.9, 2499.9, 2499.9])])
add("slow-exactly", spec_yt, [run("a", [2500.0, 2500.0, 2500.0])])
add("pause", spec_yt, [run("a", [100, 110, 105, 6000]), run("b", [100, 104, 108])])
add("pause-two-waits", spec_yt, [run("a", [100, 110, 105, 6000, 5500]), run("b", [100, 104, 108])])
add("pause-ratio-too-small", spec_yt, [run("a", [200, 220, 230, 3000])])
add("pause-median-too-big", spec_yt, [run("a", [1300, 1350, 1400, 30000])])
add("pause-only-two-samples", spec_yt, [run("a", [100, 6000])])
add("pause-threshold-exact", spec_yt, [run("a", [100, 100, 100, 2500])])
add("pause-ratio-exact", spec_yt, [run("a", [125, 125, 125, 2500])])
add("blocked-with-reason", spec_dc, [run("a", failed=True, reason="ConnectError"), run("b", failed=True, reason="ReadTimeout"), run("c", failed=True)])
add("blocked-no-reason", spec_dc, [run("a"), run("b")])
add("partial", spec_dc, [run("a", [100, 110]), run("b", failed=True, reason="X"), run("c", [105])])
add("partial-two-closed", spec_dc, [run("a", [100]), run("b"), run("c")])
add("broken-in-the-middle", spec_yt, [run("a", [100, 110, 120], failed=True, reason="IncompleteRead"), run("b", [130])])
add("empty", spec_yt, [])
add("region-blocked", spec_gem, [run("gemini.google.com", [150, 160, 155])], [sc.GeoRun("generativelanguage.googleapis.com", True, 400)])
add("region-ok-status-no-marker", spec_gem, [run("gemini.google.com", [150, 160, 155])], [sc.GeoRun("generativelanguage.googleapis.com", False, 403)])
add("region-failed", spec_gem, [run("gemini.google.com", [150, 160])], [sc.GeoRun("generativelanguage.googleapis.com", failed=True, reason="timeout")])
add("region-beats-partial", spec_dc, [run("a", [100, 110]), run("b")], [sc.GeoRun("g", True, 451)])
add("region-beats-pause", spec_yt, [run("a", [100, 110, 105, 6000])], [sc.GeoRun("g", True, 400)])
add("even-count-median", spec_yt, [run("a", [100, 200, 300, 400])])
add("one-name-opened-others-not-and-slow", spec_dc, [run("a", [3000, 3100]), run("b")])
records = []
for name, (spec, runs, geo) in cases.items():
    v = sc.judge(spec, runs, geo)
    records.append({"name": name, "spec": spec.key, "runs": [{"host": r.host, "times": list(r.ttfb_ms), "failed": r.failed, "reason": r.reason} for r in runs],
                    "geo": [{"host": g.host, "blocked": g.blocked, "status": g.status, "failed": g.failed, "reason": g.reason} for g in geo], "verdict": v.as_dict(), "median": v.ttfb_median_ms, "max": v.ttfb_max_ms})
summary = {"mixed": sc.summary_text({"youtube": {"code": "ok"}, "discord": {"code": "pause"}, "telegram": {"code": "blocked"}, "gemini": {"code": "region"}, "x": {"code": "partial"}, "twitch": {"code": "unknown"}, "unknown-key": {"code": "weird"}, "chatgpt": {}}),
           "empty": sc.summary_text({}), "objects": sc.summary_text({"youtube": sc.ServiceVerdict("youtube", "ok"), "spotify": sc.ServiceVerdict("spotify", "slow")})}
catalog = [{"key": s.key, "title": s.title, "endpoints": [list(e) for e in s.endpoints], "geo": [{"host": g.host, "path": g.path, "statuses": sorted(g.statuses), "marker": g.marker} for g in s.geo]} for s in sc.SERVICES]
(OUT / "services.golden.json").write_text(json.dumps({"records": records, "summary": summary, "catalog": catalog}, ensure_ascii=False), encoding="utf-8")
print(len(records), "cases;", {r["name"]: r["verdict"]["code"] for r in records})
