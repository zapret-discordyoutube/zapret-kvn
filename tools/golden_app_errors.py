"""Golden for the C# app errors: the real `xray_fluent.client_reports.app_errors` (codes, frames, validity, record text, the store file through a scripted day)."""
import json, os, sys, tempfile
ROOT = os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")
sys.path.insert(0, ROOT)
from xray_fluent.client_reports import app_errors as a, contract as c
from xray_fluent.diagnostics import runtime_errors as rte

def enc_details(d):
    return {"server_ip": d.server_ip, "port": d.port, "transport": d.transport, "security": d.security, "network_type": d.network_type,
            "settings": None if d.settings is None else {key: getattr(d.settings, key) for key in c.SETTING_KEYS}, "versions": [list(v) for v in d.versions], "warp_retries": d.warp_retries}
def enc_error(e):
    return {"step": e.step, "code": e.code, "frames": list(e.frames), "sub": None if e.subscription is None else {"ours": e.subscription.ours, "route": e.subscription.route}}
def enc_record(r):
    return {"report_id": r.report_id, "error": enc_error(r.error), "count": r.count, "occurred_at_ms": r.occurred_at_ms, "app_version": r.app_version, "network_token": r.network_token, "details": enc_details(r.details)}

values = ["", "  ", "plain", "has space", "Мой код", "a" * 100, "ok_1.2-3", "🇩🇪x", "tab\tx", "x/y\\z", " lead", "a:b", "ключ" * 30, "😀" * 70]
codes = [[p, v, a.code(p, v)] for p in ("crash", "start", "sub", "Bad", "toolongprefix_toolongprefix", "") for v in values]
frames = [[n, l, a.frame(n, l)] for n in ("Kvn.Services.X.Run", ".leading.dot", "a b", "x" * 100, "Тип.метод", "😀.m", "", "...", "a<b>c$d", "name-with-dash") for l in (None, 0, 5, -3, 1_000_000, 999_999, 123)]
modules = [[f, a.module_of(f)] for f in ["C:\\Users\\bob\\app\\xray_fluent\\application\\controller.py", "/x/zapret_update/fetch.py", "C:\\Python312\\Lib\\socket.py", "", "weird", "a/b/c", "xray_fluent", "x\\xray_fluent\\m.pyc", "///", "C:\\a\\xray_fluent\\b\\c\\d.pyw"]]
good_frames = ["Kvn.Services.ConnectionService.Run:42", "Mod.func:0"]
errors = [a.AppError("crash", "crash:ValueError", ("a.b:1",)), a.AppError("crash", "crash:Bad Value"), a.AppError("start", "start:CORE_X"), a.AppError("nope", "x:y"), a.AppError("update", "update:failed"), a.AppError("storage", "storage:disk_full", tuple(good_frames)),
          a.AppError("subscription", "sub:timeout", (), a.SubscriptionFact(True, "direct")), a.AppError("subscription", "sub:timeout", (), a.SubscriptionFact(False, "tunnel")), a.AppError("subscription", "sub:timeout", (), a.SubscriptionFact(True, "satellite")),
          a.AppError("crash", "crash:X", (), a.SubscriptionFact(True, "direct")), a.AppError("crash", "crash:X", tuple(f"m.f:{i}" for i in range(17))), a.AppError("crash", "crash:X", tuple(f"m.f:{i}" for i in range(16))), a.AppError("crash", "crash:X", ("bad frame",)),
          a.AppError("permission", "perm:denied"), a.AppError("start", "port:bind"), a.AppError("start", "start:"), a.AppError("start", "start:" + "a" * 65), a.AppError("start", "start:" + "a" * 64)]
D = c.AttemptDetails
details = D(server_ip="203.0.113.7", port=443, transport="ws", security="reality", network_type="wifi", settings=c.ReportSettings(mode="tun", masking="on"), versions=(("xray", "1.2.3"), ("os", "10.0.1")))
app_valid = [{"error": enc_error(e), "valid": a.is_valid(e)} for e in errors]
records = [a.AppErrorRecord("a" * 32, e, n, 1_800_000_000_000, "0.9.0.3", tok, d) for e in errors if a.is_valid(e) for n, tok, d in ((1, "", D()), (7, "tok.en", details), (200_000, "bad token", details))]
rj = [{"rec": enc_record(r), "json": json.dumps(a.record_json("0123456789abcdef0123456789abcdef", "zapret-kvn", "windows", r, "direct", 90_000), ensure_ascii=False, separators=(",", ":"))} for r in records]
# the store
clock = [1_800_000_000_000]
tmp = tempfile.mkdtemp(); path = os.path.join(tmp, "app-errors.json")
store = a.AppErrorStore(path, lambda: clock[0])
steps = []
def snap(label, **extra):
    steps.append({"label": label, "file": open(path, encoding="utf-8").read() if os.path.exists(path) else None, "size": store.size(), **extra})
e1, e2, e3 = errors[0], errors[2], errors[6]
def add(e, ver="0.9.0.3", tok="", d=D(), at=None):
    r = store.add(e, ver, tok, d, at)
    return None if r is None else enc_record(r)
steps.append({"op": "add", "args": [enc_error(e1), "0.9.0.3", "", None, None], "ret": add(e1)}); snap("one")
clock[0] += 1000; steps.append({"op": "add", "args": [enc_error(e1), "0.9.0.3", "tok.en", enc_details(details), clock[0] - 500], "ret": add(e1, "0.9.0.3", "tok.en", details, clock[0] - 500)}); snap("same error again")
steps.append({"op": "add", "args": [enc_error(e1), "0.9.1", "", None, None], "ret": add(e1, "0.9.1")}); snap("other version")
steps.append({"op": "add", "args": [enc_error(e2), "0.9.0.3", "bad token", enc_details(details), None], "ret": add(e2, "0.9.0.3", "bad token", details)}); snap("other error")
steps.append({"op": "add", "args": [enc_error(e3), "0.9.0.3", "", None, None], "ret": add(e3)}); snap("subscription")
steps.append({"op": "add", "args": [enc_error(errors[3]), "0.9.0.3", "", None, None], "ret": add(errors[3])}); snap("invalid")
due = store.due(2); steps.append({"op": "due", "limit": 2, "ret": [enc_record(x) for x in due]}); snap("after due")
clock[0] += 5000; store.sent(due[:1]); steps.append({"op": "sent", "ids": [x.report_id for x in due[:1]]}); snap("after sent")
due2 = store.due(10); steps.append({"op": "due", "limit": 10, "ret": [enc_record(x) for x in due2]})
# a repeat counted while one was on its way
mid = store.add(e2, "0.9.0.3", "", D()); clock[0] += 10; store.add(e2, "0.9.0.3", "", D()); store.sent([mid]); snap("repeat while on its way")
clock[0] += a.SEND_EVERY_MS + 1; due3 = store.due(10); steps.append({"op": "due", "limit": 10, "ret": [enc_record(x) for x in due3]}); snap("a day later")
clock[0] += 8 * 24 * 3600 * 1000; due4 = store.due(10); steps.append({"op": "due", "limit": 10, "ret": [enc_record(x) for x in due4]}); snap("a week later: all old")
# eviction at MAX_PENDING
for i in range(40):
    store.add(a.AppError("crash", f"crash:Kind{i}", ()), "0.9.0.3", "", D())
snap("forty kinds")
# robust reading
bad_files = ["", "not json", "[1]", json.dumps({"pending": "x"}), json.dumps({"v": 1, "pending": [{"id": "a" * 32, "step": "crash", "code": "crash:X", "frames": [], "count": "3", "t": 5, "ver": "1"}, {"id": "short", "step": "crash", "code": "crash:X", "frames": [], "count": 1, "t": 5, "ver": "1"}, {"id": "b" * 32, "step": "crash", "code": "crash:X", "frames": [], "count": 0, "t": 5, "ver": "1", "ours": True, "route": "direct"},
         {"id": "c" * 32, "step": "subscription", "code": "sub:x", "frames": [], "count": 5, "t": 5, "ver": "1", "ours": True, "route": "direct", "n": "tok", "x": {"network_type": "wifi", "port": 5}}, 5, {"id": "d" * 32, "step": "crash", "code": "crash:X", "count": 1, "t": 5}], "sent": {"x": 5, "y": "z"}, "seen": 3})]
reads = []
for text in bad_files:
    p2 = os.path.join(tmp, "r.json"); open(p2, "w", encoding="utf-8").write(text)
    s2 = a.AppErrorStore(p2, lambda: 5); recs = s2._read()
    reads.append({"text": text, "pending": [enc_record(x) for x in recs[0]], "sent": recs[1], "seen": recs[2]})
sub_status = [[s, a.subscription_error_of(s, None, True, "direct").code, a.subscription_error_of(s, None, False, "weird").subscription.route] for s in (None, 200, 302, 399, 400, 404, 499, 500, 503, 599, 600)]
start_msgs = ["", "something odd", "bind: Only one usage of each socket address", "listen tcp 127.0.0.1:1080: bind: address already in use", "connection upload closed", "remote error: tls: bad certificate", "authentication failed", "dial tcp 1.2.3.4:443: i/o timeout"]
starts = [[m, a.start_error_of(Exception(m)).code] for m in start_msgs] + [[None, a.start_error_of(None).code]]
out = {"codes": codes, "frames": frames, "modules": modules, "valid": app_valid, "record_json": rj, "store": steps, "reads": reads, "sub_status": sub_status, "starts": starts}
json.dump(out, open(os.path.join(os.path.dirname(__file__), "..", "tests", "Kvn.Tests", "corpus", "app_errors.golden.json"), "w"), indent=1, ensure_ascii=False)
print(len(codes), len(frames), len(rj), len(steps), [x["code"] if False else x[1] for x in starts])
