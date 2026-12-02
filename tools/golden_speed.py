"""Record what the Python `measure_download_bps` makes of scripted downloads (differential oracle for Kvn.Cores.SpeedMeter).

The function itself needs only its arithmetic (a clock and an opener), so it is executed from the shipped source text with the module's constants and a scripted clock: each read advances the
clock by `dt` seconds and hands back `n` bytes, or raises. The scripts are shaped like real downloads (slow start then steady, steady fast, ramp that never settles, stall then recovery, a hang in the middle,
a file that ends early, a limit) and cover every exit of the function. This proves the PARITY of the arithmetic; a real download through a real server is the other test.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_speed.py
"""
import ast, json, os, sys
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
src = (ROOT / "xray_fluent" / "network" / "speed_test_worker.py").read_text(encoding="utf-8")
tree = ast.parse(src)
wanted = [n for n in tree.body if (isinstance(n, ast.FunctionDef) and n.name in ("_bytes_at", "_span_rate", "measure_download_bps")) or (isinstance(n, ast.Assign) and any(getattr(t, "id", "") in ("_MIN_WINDOW_SEC", "_SAMPLE_SEC", "_SETTLE_STEP_SEC", "_SETTLE_TOLERANCE", "_SETTLED_SPAN_SEC", "SPEED_TEST_USER_AGENT") for t in n.targets))]
state = {"now": 1000.0}
class FakeTime:
    @staticmethod
    def perf_counter(): return state["now"]
class Request:
    def __init__(self, url, headers=None): self.url = url
ns = {"time": FakeTime, "Request": Request, "__builtins__": __builtins__}
exec(compile(ast.Module(body=wanted, type_ignores=[]), "speed_test_worker", "exec"), ns)
measure = ns["measure_download_bps"]

class Response:
    def __init__(self, script, length): self._script = list(script); self.headers = {"Content-Length": str(length)} if length is not None else {}
    def __enter__(self): return self
    def __exit__(self, *a): return False
    def _next(self, n):
        if not self._script: return b""
        step = self._script.pop(0)
        if step == "raise": raise TimeoutError("scripted")
        dt, count = step; state["now"] += dt
        return b"x" * min(count, n)
    read1 = read = _next
class Opener:
    def __init__(self, script, length, open_error=False): self.script, self.length, self.open_error = script, length, open_error
    def open(self, req, timeout=None):
        if self.open_error: raise OSError("scripted open")
        return Response(self.script, self.length)

CH = 64 * 1024
def _step(rate, step):
    """One read gives at most 64 KB: a fast channel is a short pause between full chunks."""
    return min(step, CH / rate) if rate > 0 else step
def steady(seconds, rate, step=0.05):
    out, t = [], 0.0
    dt = _step(rate, step)
    while t < seconds - 1e-9: out.append((dt, int(rate * dt))); t += dt
    return out
def ramp(seconds, start_rate, end_rate, step=0.05):
    out, t = [], 0.0
    while t < seconds - 1e-9:
        r = start_rate + (end_rate - start_rate) * min(1.0, t / seconds); dt = _step(r, step); out.append((dt, int(r * dt))); t += dt
    return out

MB = 1024 * 1024
adaptive = dict(timeout=6, max_bytes=96 * MB, warmup=1.0, window=2.0, settle_max=8.0, partial_on_error=True)
scenarios = {
    "adaptive-slow-start-then-steady": (ramp(1.5, 0.5 * MB, 12 * MB) + steady(10, 12 * MB), 100 * MB, adaptive),
    "adaptive-steady-fast": (steady(12, 30 * MB), 100 * MB, adaptive),
    "adaptive-never-settles": (ramp(14, 1 * MB, 40 * MB), 100 * MB, adaptive),
    "adaptive-file-ends-early": (steady(1.2, 8 * MB), 8 * MB, adaptive),
    "adaptive-limit-reached": (steady(10, 40 * MB), 100 * MB, {**adaptive, "max_bytes": 20 * MB}),
    "adaptive-hang-in-the-middle-partial": (steady(3, 6 * MB) + ["raise"], 100 * MB, adaptive),
    "adaptive-hang-in-the-middle-strict": (steady(3, 6 * MB) + ["raise"], 100 * MB, {**adaptive, "partial_on_error": False}),
    "adaptive-stall-then-recovery": (steady(2, 10 * MB) + [(2.5, 1024)] + steady(8, 10 * MB), 100 * MB, adaptive),
    "adaptive-timeout-guard": (steady(40, 0.2 * MB, 0.5), 100 * MB, {**adaptive, "settle_max": 3.0, "timeout": 2}),
    "adaptive-no-content-length": (steady(10, 15 * MB), None, adaptive),
    "windowed-steady": (steady(8, 10 * MB), 100 * MB, dict(timeout=6, max_bytes=96 * MB, warmup=1.0, window=2.0, partial_on_error=True)),
    "windowed-ends-before-warmup": (steady(0.6, 5 * MB), 3 * MB, dict(timeout=6, warmup=1.0, window=2.0)),
    "windowed-tiny-answer": ([(0.01, 2000), (0.01, 2000)], 4000, dict(timeout=6, warmup=1.0, window=2.0)),
    "plain-steady": (steady(3, 4 * MB), 12 * MB, dict(timeout=6)),
    "plain-timeout": (steady(30, 0.1 * MB, 0.5), 100 * MB, dict(timeout=4)),
    "plain-limit": (steady(5, 20 * MB), 100 * MB, dict(timeout=6, max_bytes=10 * MB)),
    "plain-empty": ([], 0, dict(timeout=6)),
    "plain-open-fails": ([], 0, dict(timeout=6, partial_on_error=True), True),
    "plain-raise-first-chunk-partial": (["raise"], 100, dict(timeout=6, partial_on_error=True)),
}
records = []
for name, spec in scenarios.items():
    script, length, kwargs = spec[:3]; open_error = len(spec) > 3
    state["now"] = 1000.0; fractions = []
    result = measure(Opener(script, length, open_error), "https://example.test/file", on_fraction=fractions.append, **kwargs)
    records.append({"name": name, "script": [list(s) if s != "raise" else "raise" for s in script], "length": length, "open_error": open_error,
                    "options": {"timeout": kwargs["timeout"], "max_bytes": kwargs.get("max_bytes"), "partial_on_error": kwargs.get("partial_on_error", False), "warmup": kwargs.get("warmup", 0.0), "window": kwargs.get("window"), "settle_max": kwargs.get("settle_max")},
                    "result": result, "fractions": len(fractions), "last_fraction": fractions[-1] if fractions else None})
# the two helpers on their own
samples = [(0.0, 0), (0.3, 3000), (0.6, 9000), (1.0, 9000), (1.5, 20000), (2.5, 50000)]
helpers = {"samples": samples, "bytes_at": [[m, ns["_bytes_at"](samples, m)] for m in (-1, 0, 0.1, 0.3, 0.8, 1.0, 1.2, 2.4, 2.5, 9)], "span_rate": [[b, e, ns["_span_rate"](samples, b, e)] for b, e in ((0, 1), (0, 0.4), (0.5, 2.5), (-0.1, 1), (1.0, 2.0), (2, 2.4))]}
(OUT / "speed.golden.json").write_text(json.dumps({"records": records, "helpers": helpers}), encoding="utf-8")
print("scenarios", len(records), "results", {r["name"]: (None if r["result"] is None else round(r["result"])) for r in records})
