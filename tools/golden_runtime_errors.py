"""Golden for the C# core error classifier, the bounded journal and the repeated-notice filter: the real `xray_fluent.diagnostics.runtime_errors` over 137 REAL core lines taken from the repository (tests and sources)."""
import ast, glob, json, os, re, sys
ROOT = os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")
sys.path.insert(0, ROOT)
from xray_fluent.diagnostics import runtime_errors as r

cands = set()
for f in sorted(glob.glob(ROOT + "/tests/**/*.py", recursive=True) + glob.glob(ROOT + "/xray_fluent/**/*.py", recursive=True)):
    try:
        tree = ast.parse(open(f, encoding="utf-8").read())
    except Exception:
        continue
    for n in ast.walk(tree):
        if isinstance(n, ast.Constant) and isinstance(n.value, str) and 25 < len(n.value) < 600 and "\n" not in n.value.strip() and re.search(r"(?i)\b(error|warn|fatal|panic|rejected|closed|canceled|refused|reset|timeout|deadline|unreachable|handshake|authentication|auth)\b", n.value):
            cands.add(n.value)
messages = sorted(cands) + ["", "plain text", "2026/11/28 10:00:00.123456 [Warning] core: The feature WebSocket transport (with ALPN http/1.1, etc.) is deprecated and will be removed", "[Warning] app/x: The feature gRPC is deprecated in 2027", "[Info] The feature X is deprecated", "ERROR something", "rejected by peer", "this warning is fine", "Warnings: 3", "panic: runtime error"]
rows = [{"m": m, "c": list(r.classify_core_error(m)), "err": r.is_core_error_line(m), "dep": r.is_deprecation_notice(m)} for m in messages]
# the journal, with a controlled clock
clock = [1000.0]
r.time.time = lambda: clock[0]
j = r.RuntimeErrorJournal(max_records=5)
script = []
def rec(component, stage, message, **kw):
    clock[0] += 1.5
    f = r.core_failure(component, stage, message, **kw)
    j.record(f)
    script.append({"component": component, "stage": stage, "message": message, "kw": kw, "len": len(j), "snap": [[x.failure.component, x.failure.stage, x.failure.message, x.failure.code, x.failure.action, x.failure.session_generation, x.failure.target_generation, x.failure.target_id, x.first_seen, x.last_seen, x.occurrences] for x in j.snapshot()]})
rec("xray", "run", "ERROR evidence a 100")
rec("xray", "run", "ERROR evidence a 101")
rec("xray", "run", "ERROR evidence b 7", session_generation=1)
rec("singbox", "start", "connection upload closed")
rec("singbox", "start", "FATAL: authentication failed 55", target_id="x")
rec("xray", "run", "ERROR evidence a 102")
rec("xray", "run", "ERROR evidence c")
rec("xray", "run", "ERROR evidence d")
rec("xray", "run", "ERROR evidence a 1")
rec("hy", "run", "ERROR evidence e", target_generation=3)
rec("hy", "run", "ERROR evidence e", target_generation=3)
# the filter
flt = r.RepeatedNoticeFilter()
fseq = []
lines = [("xray", "2026/11/28 10:00:00.1 [Warning] core: The feature WebSocket is deprecated 1"), ("xray", "2026/11/28 10:00:01.2 [Warning] core: The feature WebSocket is deprecated 2"), ("xray", "other 5"), ("xray", "other 6"), ("xray", "other 7"), ("singbox", "other 5"), ("xray", "x" * 300 + " 1"), ("xray", "x" * 300 + " 2")]
for engine, line in lines:
    fseq.append(flt.first_time(engine, line))
drain = {"xray": flt.drain_summary("xray"), "singbox": flt.drain_summary("singbox"), "again": flt.drain_summary("xray"), "after": [flt.first_time("xray", "other 9")]}
out = {"rows": rows, "journal": script, "filter": {"seq": fseq, "lines": lines, "drain": drain}, "unknown": r._CATALOG["unknown_code"]}
json.dump(out, open(os.path.join(os.path.dirname(__file__), "..", "tests", "Kvn.Tests", "corpus", "runtime_errors.golden.json"), "w"), indent=1, ensure_ascii=False)
from collections import Counter
print(len(rows), Counter(x["c"][0] for x in rows).most_common(4))
