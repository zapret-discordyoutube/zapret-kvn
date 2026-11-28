"""Golden for the C# report contract: the real `xray_fluent.client_reports` (contract, checks) answers the same questions (validity, batch text, queue lines, header, replies, ingest names, delivery)."""
import base64, itertools, json, os, random, sys, tempfile, zlib
sys.path.insert(0, os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
from xray_fluent.client_reports import contract as c, checks as k
from xray_fluent.client_reports.checks import Check

APP = c.AppIdentity("zapret-kvn", "0.8.140", "windows")
INSTALL = "0123456789abcdef0123456789abcdef"
NOW = 1_800_000_000_000

def check_json(item):
    return None if item is None else {"r": item.r, "ms": item.ms, "b": item.b, "same": item.same}

def enc(record):
    d = record.details
    return {
        "server_id": record.server_id, "product": record.product, "outcome": record.outcome.value, "failed_step": record.failed_step, "detail": record.detail, "elapsed_ms": record.elapsed_ms,
        "attempted_at_ms": record.attempted_at_ms, "network_token": record.network_token,
        "foreign": None if record.foreign is None else {"host": record.foreign.host, "protocol": record.foreign.protocol, "name": record.foreign.name},
        "details": {"server_ip": d.server_ip, "port": d.port, "transport": d.transport, "security": d.security, "network_type": d.network_type,
                    "settings": None if d.settings is None else {key: getattr(d.settings, key) for key in c.SETTING_KEYS}, "versions": [list(v) for v in d.versions], "warp_retries": d.warp_retries},
        "report_id": record.report_id, "via": record.via, "carrier": record.carrier, "core_code": record.core_code,
        "checks": [[probe, check_json(check)] for probe, check in record.checks], "complete": record.complete,
    }

def rec(**kw):
    base = dict(server_id="srv-1", product="vless", outcome=c.Outcome.CONNECTED, failed_step="", detail="", elapsed_ms=1234, attempted_at_ms=NOW - 5000, network_token="tok.en-1", carrier="tcp")
    base.update(kw)
    return c.AttemptRecord(**base)

D = c.AttemptDetails
S = c.ReportSettings
details_full = D(server_ip="203.0.113.7", port=443, transport="ws", security="reality", network_type="wifi", settings=S(mode="tun", dns="doh", masking="on", quic_blocked=True, ipv6=False), versions=(("xray", "26.11.9"), ("os", "10.0.19045")))
bases = [
    rec(), rec(outcome=c.Outcome.FAILED, core_code="TARGET_NETWORK_TIMEOUT", checks=(("control_front", Check("answered", 40)), ("tcp_target", Check("timeout", 3000)))),
    rec(outcome=c.Outcome.FAILED, core_code="NETWORK_LOST"), rec(outcome=c.Outcome.CANCELLED), rec(report_id="a" * 32, complete=False), rec(report_id="b" * 32, complete=True, checks=(("flow", Check("answered", 900, b=65536)),)),
    rec(via="0123456789", server_id="target-9"), rec(server_id="", product="", foreign=c.ForeignServer("example.com", "vless", "Мой сервер 🇩🇪")), rec(server_id="", product="", foreign=c.ForeignServer("203.0.113.9", "hysteria2")),
    rec(details=details_full), rec(details=D(server_ip="2606:4700::1111", port=65535, versions=(("amnezia", "1.0"),))), rec(carrier="udp", product="hysteria2", server_id="hy-7"),
    # schema 2 (legacy) lines
    rec(carrier="", outcome=c.Outcome.FAILED, failed_step="connect", detail="timeout"), rec(carrier="", outcome=c.Outcome.CONNECTED), rec(carrier="", outcome=c.Outcome.FAILED, failed_step="request"),
    rec(checks=(("dns_system", Check("answered", 12, same=True)), ("dns_doh", Check("nxdomain", 80)), ("health", Check("reset", 700)))),
]
mut = [
    dict(server_id=""), dict(server_id="UPPER"), dict(server_id="a" * 65), dict(server_id="a" * 64), dict(product="other"), dict(product="awg"), dict(elapsed_ms=-1), dict(elapsed_ms=600_001), dict(elapsed_ms=600_000), dict(attempted_at_ms=0), dict(attempted_at_ms=-5),
    dict(detail="Bad"), dict(detail="ok_code"), dict(network_token="bad token"), dict(network_token="x" * 257), dict(network_token="x" * 256), dict(report_id="short"), dict(report_id="A" * 32), dict(via="zz"), dict(via="0123456789ab"), dict(carrier="icmp"),
    dict(failed_step="connect"), dict(carrier="", failed_step="nonsense", outcome=c.Outcome.FAILED), dict(carrier="", core_code="TARGET_X"), dict(core_code="TARGET_x"), dict(core_code="LOCAL_NO_ROUTE"), dict(core_code="CORE_UNCLASSIFIED"), dict(core_code="TRANSITION_X"),
    dict(complete=True), dict(complete=True, report_id="c" * 32), dict(checks=(("control_front", Check("bogus", 1)),)), dict(checks=(("nope", Check("answered", 1)),)), dict(checks=(("control_front", Check("answered", -1)),)), dict(checks=(("control_front", Check("answered", 60001)),)),
    dict(checks=(("control_front", Check("answered", 5, b=1)),)), dict(checks=(("flow", Check("answered", 5, b=-1)),)), dict(checks=(("dns_system", Check("nxdomain", 5, same=True)),)), dict(checks=(("tcp_target", Check("answered", 5, same=True)),)),
    dict(checks=(("flow", Check("answered", 5)), ("flow", Check("timeout", 5)))), dict(checks=(("warp_register", Check("answered", 5)),)),
    dict(details=D(server_ip="10.0.0.1", port=0)), dict(details=D(port=True)), dict(details=D(port=65536)), dict(details=D(server_ip="[::1]")), dict(details=D(server_ip="fe80::1%eth0")), dict(details=D(server_ip=" 1.2.3.4")), dict(details=D(transport="WS")), dict(details=D(transport="a" * 17)),
    dict(details=D(network_type="satellite")), dict(details=D(settings=S())), dict(details=D(settings=S(mode="vpn"))), dict(details=D(settings=S(dns="A B"))), dict(details=D(settings=S(warp_entry=True))), dict(details=D(warp_retries=3)),
    dict(details=D(versions=(("os", "1"), ("bad", "2")))), dict(details=D(versions=(("xray", "b"), ("os", "a")))), dict(details=D(versions=(("os", "a b"),))),
    dict(foreign=c.ForeignServer("Example.COM", "vless", "n")), dict(foreign=c.ForeignServer("example.com", "VLESS", "n")), dict(foreign=c.ForeignServer("example.com", "vless", "x" * 65)), dict(foreign=c.ForeignServer("nodots", "vless")), dict(foreign=c.ForeignServer("1.2.3.4", "vless", "a\x00b")),
    dict(foreign=c.ForeignServer("[::1]", "vless")), dict(foreign=c.ForeignServer("fe80::1%1", "vless")), dict(foreign=c.ForeignServer("123", "vless")), dict(via="0123456789", foreign=c.ForeignServer("example.com", "vless")),
]
records = []
for base in bases:
    records.append(base)
for m in mut:
    for base in (bases[0], bases[1], bases[12], bases[7]):
        try:
            records.append(c.AttemptRecord(**{**{f: getattr(base, f) for f in base.__dataclass_fields__}, **m}))
        except TypeError:
            pass
cases = []
for r in records:
    item = {"rec": enc(r), "valid": c.is_valid(r), "queue": c._queue_line(r), "fresh": [c.is_fresh(r, NOW), c.is_fresh(r, NOW + 7 * 24 * 3600 * 1000)]}
    if item["valid"]:
        item["batch"] = c.batch_json(INSTALL, APP, [r], "direct", 90_000)
        item["batch_tunnel"] = c.batch_json(INSTALL, APP, [r], "tunnel", 0, {r.report_id: 120_000} if r.report_id else None)
        back = c._parse_queue_line(item["queue"])
        item["roundtrip"] = back == r
    cases.append(item)
valid = [r for r in records if c.is_valid(r)]
batches = []
for n in (1, 3, 7, 25):
    group = valid[:n]
    batches.append({"count": n, "text": c.batch_json(INSTALL, APP, group, "direct"), "take": [len(c.take_batch(group, 50, size, lambda part: len(c.batch_json(INSTALL, APP, part, "direct").encode()))) for size in (500, 1500, 3000, 8192, 100000)]})
# weird queue lines
lines = [json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp"}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": "5", "t": NOW - 1, "n": "", "c": "tcp"}),
         json.dumps({"v": 4, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp"}),
         json.dumps({"v": 2, "s": "srv-1", "p": "vless", "o": "failed", "f": "connect", "d": "", "e": 5, "t": NOW - 1, "n": ""}),
         json.dumps({"v": 1, "s": "srv-1", "p": "vless", "o": "failed", "f": "tunnel", "d": "x_y", "e": 5, "t": NOW - 1, "n": ""}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "maybe", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp"}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp", "x": {"port": "443", "server_ip": "1.2.3.4", "settings": {"mode": "tun", "ipv6": "yes"}, "versions": {"xray": "1.0", "os": 5}}}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp", "q": {"control_front": {"r": "answered", "ms": 5}, "flow": {"r": "answered", "ms": "x"}}}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp", "q": {"control_front": {"r": "answered", "ms": 5, "b": 1}}}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp", "r": "a" * 32, "z": False, "g": {"h": "example.com", "p": "vless", "m": "n"}}),
         json.dumps({"v": 3, "s": "", "p": "", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": "", "c": "tcp", "g": {"h": "example.com", "p": "vless", "m": "Имя"}}),
         json.dumps({"v": 3, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5.0, "t": NOW - 1, "n": "", "c": "tcp"}),
         json.dumps({"v": True, "s": "srv-1", "p": "vless", "o": "connected", "f": "", "d": "", "e": 5, "t": NOW - 1, "n": ""}), "not json", "[1]", "{}", ""]
parsed = []
for line in lines:
    r = c._parse_queue_line(line) if line.strip() else None
    parsed.append({"line": line, "ok": r is not None, "queue": c._queue_line(r) if r else None})
# the server-id header
def header(obj, level=9):
    raw = zlib.compress(json.dumps(obj).encode(), level)
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")
good = {"Server A": {"server_id": "srv-a", "product": "vless"}, "Relay": {"relay_of": "srv-a", "product": "vless", "via": "0123456789"}, "Hy": {"server_id": "hy-1", "product": "hysteria2"}, "Bad1": {"server_id": "X", "product": "vless"}, "Bad2": {"server_id": "srv-b", "product": "ftp"},
        "Bad3": {"server_id": "srv-c", "product": "vless", "via": "0123456789"}, "Bad4": {"relay_of": "srv-a", "product": "vless"}, "Bad5": {"relay_of": "srv-a", "product": "vless", "via": "zz"}, "": {"server_id": "srv-d", "product": "vless"}, "  ": {"server_id": "srv-d", "product": "vless"},
        "Bad6": "text", "Bad7": {"product": "vless"}, "Имя": {"server_id": "srv-ru", "product": "awg"}}
big = {f"name {i}": {"server_id": f"s-{i}", "product": "vless"} for i in range(900)}
hv = header(good)
variants = {"good": hv, "padded": hv + "=" * (-len(hv) % 4), "empty": "", "spaces": "  " + hv + "  ", "bad-char": hv[:20] + "!" + hv[20:], "bad-len": hv + "A", "truncated": hv[:-8], "not-zlib": base64.urlsafe_b64encode(b"hello world").decode(),
            "not-json": base64.urlsafe_b64encode(zlib.compress(b"not json")).decode(), "list-root": header([1, 2]), "big": header(big), "huge-header": "A" * (c.MAX_HEADER_CHARS + 1), "bomb": header({"a": "x" * (600 * 1024)}),
            "std-alphabet": base64.b64encode(zlib.compress(json.dumps(good).encode())).decode().rstrip("="), "trailing": base64.urlsafe_b64encode(zlib.compress(json.dumps(good).encode()) + b"garbage").decode().rstrip("="), "level0": header(good, 0), "null": None}
ids = {}
for name, value in variants.items():
    out = c.parse_server_ids(value)
    ids[name] = {"value": value, "out": {key: [ref.server_id, ref.product, ref.via] for key, ref in out.items()}}
# replies
verdict = {"detail": "path_blocked", "level": "warning", "confidence": "high", "text": "  Сервер  недоступен​ из вашей сети  "}
reply_bodies = [json.dumps({"verdicts": [verdict, verdict]}), json.dumps({"verdicts": [verdict]}), json.dumps({"verdicts": [{**verdict, "detail": "Bad"}, {**verdict, "text": "​"}]}), json.dumps({"verdicts": [{**verdict, "level": "x" * 40}, {"detail": "a"}]}), "garbage", json.dumps([]), json.dumps({"verdicts": "x"}), json.dumps({"verdicts": [{**verdict, "text": "я" * 400}, {**verdict, "confidence": 5}]})]
replies = [{"body": b, "count": 2, "out": [None if v is None else [v.detail, v.level, v.confidence, v.text] for v in c.parse_reply(b.encode(), 2)]} for b in reply_bodies] + [{"body": None, "count": 3, "out": [None, None, None]}]
# ingest feeds and order
feeds = ["", "not json", "[]", json.dumps({"domains": ["osjcpjzipyb.click", "x.org"], "services": {"reports": {"hosts": ["a1.osjcpjzipyb.click", "B2.x.org", "a1.osjcpjzipyb.click", "evil.example.com", "bad name.x.org", "c3.x.org", 5, "d4.x.org"] + [f"h{i}.x.org" for i in range(10)]}}}),
         json.dumps({"services": {"reports": {"hosts": ["a1.fuckingspeedtest.com", "a2.osjcpjzipyb.click", "z.other.com"]}}}), json.dumps({"domains": "x", "services": {"reports": {"hosts": ["a.fuckingspeedtest.com"]}}}), json.dumps({"domains": [], "services": []}), json.dumps({"services": {"reports": {"hosts": "x"}}})]
feed_out = [{"text": f, "out": c.parse_ingest_feed(f)} for f in feeds]
class Reverse:
    def shuffle(self, items): items.reverse()
orders = []
for learned, failed in [([], set()), (["a1.osjcpjzipyb.click", "q.fuckingspeedtest.com", "r.fuckingspeedtest.com"], set()), (["a1.osjcpjzipyb.click"], {"a1.osjcpjzipyb.click"}), ([], {c.INGEST_FIXED}), (["x.y.z"], {"oeifnxndqq.fuckingspeedtest.com", c.INGEST_FIXED, "x.y.z"}), (["a.b.net", "c.d.net", "e.b.net", "f.d.net", "g.b.net"], set())]:
    orders.append({"learned": learned, "failed": sorted(failed), "out": c.ingest_order(learned, failed, Reverse())})
# delivery
def run_delivery(n, bad, budget=None):
    initial = None if budget is None else budget[0]
    log = []
    def send(part):
        log.append(["send", list(part)])
        return c.SendAction.DROP if any(i in bad for i in part) else c.SendAction.REMOVE
    done = []
    def resolved(part, action): done.append([list(part), action.value])
    stopped = c.deliver(list(range(n)), send, resolved, budget)
    return {"n": n, "bad": sorted(bad), "budget": initial, "sends": len(log), "done": done, "stopped": None if stopped is None else stopped.value}
deliveries = [run_delivery(n, set(bad)) for n, bad in [(1, []), (1, [0]), (8, []), (8, [3]), (8, [0, 7]), (8, list(range(8))), (50, [13]), (50, [1, 2, 3, 40]), (50, list(range(0, 50, 3)))]] + [run_delivery(50, set(range(0, 50, 3)), [4])]
def keep(n):
    log = []
    def send(part): log.append(1); return c.SendAction.KEEP_AND_STOP
    done = []
    stopped = c.deliver(list(range(n)), send, lambda p, a: done.append(1))
    return {"stopped": stopped.value, "sends": len(log), "done": len(done)}
responses = [[s, c.after_response(s).value] for s in (None, 200, 202, 204, 400, 401, 413, 429, 500, 503)]
dates = [[v, c.date_header_ms(v)] for v in ["Sat, 28 Nov 2026 10:30:00 GMT", "Sat, 28 Nov 2026 10:30:00 +0000", "28 Nov 2026 10:30:00 UTC", "Sat, 28 Nov 2026 10:30:00", "garbage", "", None, "Sat, 28 Nov 2026 13:30:00 +0300", "Mon, 30 Feb 2026 10:00:00 GMT", "Sat, 28 Nov 2026 10:30:00 -0000"]]
misc = {
    "carrier": [[a, b, d, c_.carrier_of(a, b, d) if False else k.carrier_of(a, b, d)] for a, b, d in [("vless", None, ()), ("hysteria2", None, ()), ("HY2", "", ()), ("vless", "quic", ()), ("vless", "kcp", ()), ("vless", "xhttp", ["h3"]), ("vless", "xhttp", ["H3"]), ("vless", "xhttp", ["h3", "h2"]), ("vless", "xhttp", []), ("wg", "tcp", ()), (None, None, ()), ("tuic", None, ())] for c_ in [None]],
    "core": [[v, k.core_code_of(v)] for v in ["TARGET_X", " TARGET_X ", "LOCAL_A_B", "NETWORK_LOST", "CORE_UNCLASSIFIED", "TRANSITION_X", "target_x", "", None, "TARGET_" + "A" * 48, "TARGET_" + "A" * 49, "TARGET_\n"]],
    "short": [[v, c.short_version(v)] for v in ["app/v2.14.0", "module@v3.1.x", "v1.2.3-0.20240101123456-abcdef012345", "1.2.3-0.20240101123456-abcdef012345", "", None, "v" + "1" * 40, "a b", "  v1.0  ", "x@y@z/v9"]],
    "foreign": [[a, b, d, None if c.ForeignServer.of(a, b, d) is None else [c.ForeignServer.of(a, b, d).host, c.ForeignServer.of(a, b, d).protocol, c.ForeignServer.of(a, b, d).name]] for a, b, d in [("Example.com", "VLESS", " Name "), ("[::1]", "vless", ""), ("1.2.3.4", "hy2", "a​b\x00c"), ("", "vless", ""), ("nodots", "vless", ""), ("a" * 300 + ".com", "vless", ""), ("example.com", "bad proto", ""), ("example.com", "vless", "🇩🇪" * 70), ("123.456", "vless", ""), ("fe80::1%eth0", "vless", ""), (None, None, None)]],
    "scheme": [[v, sorted(c.products_for_scheme(v))] for v in ["vless", "Trojan", "ss", "hy2", "awg", "wireguard", "tuic", None, ""]],
    "iso": [[ms, c.iso_utc(ms)] for ms in [0, 999, 1000, NOW, NOW + 1, 1_234_567_890_123]],
    "ip": [[v, c.is_ip_literal(v)] for v in ["1.2.3.4", "::1", "fe80::1%eth0", "", "x", "1.2.3", "[::1]", "2606:4700::1111", "::ffff:1.2.3.4"]],
}
# files: queue, token cache, ingest host cache
tmp = tempfile.mkdtemp()
q = c.ReportQueue(os.path.join(tmp, "queue.jsonl"), capacity=4)
steps = []
for r in valid[:6]:
    q.add(r)
steps.append(open(os.path.join(tmp, "queue.jsonl")).read())
q.add(rec(report_id="a" * 32, complete=True, server_id="srv-2"))
steps.append(open(os.path.join(tmp, "queue.jsonl")).read())
pend = q.pending(NOW); q.remove(pend[:1]); steps.append(open(os.path.join(tmp, "queue.jsonl")).read())
old = rec(attempted_at_ms=NOW - 8 * 24 * 3600 * 1000, server_id="old-one"); q._write(q._read() + [old]); fresh = q.pending(NOW); steps.append(open(os.path.join(tmp, "queue.jsonl")).read())
queue_files = {"adds": [enc(r) for r in valid[:6]], "extra": enc(rec(report_id="a" * 32, complete=True, server_id="srv-2")), "old": enc(old), "steps": steps, "size": q.size(), "pending": len(fresh)}
tc = c.NetworkTokenCache(os.path.join(tmp, "token"))
tok = {"current0": tc.current(NOW), "refresh0": tc.needs_refresh(NOW)}
tc.store(c.NetworkToken("abc.DEF-1", NOW)); tok["file"] = open(os.path.join(tmp, "token")).read()
tok["points"] = [[dt, tc.current(NOW + dt), tc.needs_refresh(NOW + dt)] for dt in (-1, 0, 1000, 3600 * 1000 - 1, 3600 * 1000, 2 * 3600 * 1000 - 1, 2 * 3600 * 1000, 10 ** 10)]
tc.store(c.NetworkToken("bad token", NOW)); tok["after_bad"] = open(os.path.join(tmp, "token")).read()
tc2 = c.NetworkTokenCache(os.path.join(tmp, "token")); tok["reload"] = tc2.current(NOW + 5)
ic = c.IngestHostCache(os.path.join(tmp, "hosts"))
ing = {"empty": ic.hosts(), "due0": [ic.feed_due(NOW, nothing_answered=False), ic.feed_due(NOW, nothing_answered=True)]}
ic.store(["a.b.net", "c.d.net"] + [f"h{i}.x.org" for i in range(10)], NOW); ing["file"] = open(os.path.join(tmp, "hosts")).read(); ing["hosts"] = ic.hosts()
ing["due"] = [[dt, ic.feed_due(NOW + dt, nothing_answered=False), ic.feed_due(NOW + dt, nothing_answered=True)] for dt in (0, 1000, 24 * 3600 * 1000 - 1, 24 * 3600 * 1000)]
ic.note_feed_attempt(NOW + 24 * 3600 * 1000); ing["due_after_attempt"] = [[dt, ic.feed_due(NOW + 24 * 3600 * 1000 + dt, nothing_answered=True)] for dt in (0, 3600 * 1000 - 1, 3600 * 1000)]
ing["reload"] = c.IngestHostCache(os.path.join(tmp, "hosts")).hosts()
clock = c.ReportClock(); ck = [clock.applied()]
clock.learn(NOW + 30_000, NOW); ck.append(clock.applied()); clock.learn(NOW + 90_000, NOW); ck.append(clock.applied()); clock.learn(NOW - 61_000, NOW); ck.append(clock.applied()); clock.learn(None, NOW); ck.append(clock.applied()); clock.learn(0, NOW); ck.append(clock.applied())
out = {"app": [APP.name, APP.version, APP.platform], "install": INSTALL, "now": NOW, "cases": cases, "batches": batches, "queue_lines": parsed, "ids": ids, "replies": replies, "feeds": feed_out, "orders": orders, "deliveries": deliveries, "keep": keep(5), "responses": responses, "dates": dates, "misc": misc,
       "queue_files": queue_files, "token": tok, "ingest": ing, "clock": ck}
json.dump(out, open(os.path.join(os.path.dirname(__file__), "..", "tests", "Kvn.Tests", "corpus", "reports.golden.json"), "w"), indent=1, ensure_ascii=False)
print("cases", len(cases), "valid", sum(1 for x in cases if x["valid"]), "ids", len(ids))
