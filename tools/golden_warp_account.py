"""Record what the Python WARP hop health and account delivery make of REAL core lines and of delivery headers (differential oracle for Kvn.Runtime.WarpHopHealth / WarpDelivery).

The core lines are the real captures kept in windows/tests/test_warp_hop_health.py (a real sing-box log of the hop on win10), plus the forms built from them for other names and ports. The delivery headers are walked through the
cases of the contract (no header, junk, missing account, first write, kept, replace once per payload). Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_warp_account.py"""
import base64, importlib, json, os, sys, tempfile
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.network import warp_hop_health as hh, warp_delivery as wd   # noqa: E402
t = importlib.import_module("tests.test_warp_hop_health")
prefix = t.PREFIX
real = {k: v for k, v in vars(t).items() if isinstance(v, str) and k.isupper() and k != "PREFIX"}
lines = list(real.values())
for name in ("masque-http2", "masque-quic", "masque-http2 sni=yandex.ru", "masque-quic sni=www.cloudflare.com"):
    lines.append(prefix + "-0400 2026-11-27 11:11:22 WARN endpoint/warp[kvn-warp-entry]: WARP candidate " + name + " did not answer")
    lines.append(prefix + "-0400 2026-11-27 06:50:30 WARN endpoint/warp[kvn-warp-entry]: WARP handshake did not answer at " + name + ", trying the next address")
lines += [prefix + "-0400 2026-11-25 18:05:00 INFO endpoint/warp[kvn-warp-entry]: WARP tunnel answered at 162.159.192.10:2408 (attempt 2)",
          prefix + "-0400 2026-11-25 18:05:01 INFO endpoint/warp[kvn-warp-entry]: WARP tunnel answered at [2606:4700::1]:500 (attempt 1)",
          prefix + "-0400 2026-11-25 18:05:02 INFO router: something unrelated about kvn-warp-api", "plain line without the hop", prefix + " endpoint/warp[kvn-warp-entry]: WARP handshake did not answer at 1.2.3.4:abc, trying"]
sequences = {"each": [[l] for l in lines], "retries-then-down": [[real["RETRY_2408"]] * 4], "not-ready-five": [[real["NOT_READY"]] * 5], "not-ready-four": [[real["NOT_READY"]] * 4], "lookup-three": [[real["LOOKUP"]] * 3],
             "mixed": [[real["RETRY_2408"], real["RETRY_500"], real["NOT_READY"], real["LOOKUP"], real["REGISTRATION"], real["START_FORM_SILENT"], real["RETRY_500"], real["RETRY_2408"], real["NOT_READY"], real["LOOKUP"], real["LOOKUP"]]],
             "registration": [[real["REGISTRATION"]] * 2], "candidates": [[lines[len(real) - 1 + i] for i in range(1, 9)]]}
health = []
for name, groups in sequences.items():
    h = hh.HopHealth(); outputs = []
    for group in groups:
        for line in group: outputs.append(h.observe(line))
    health.append({"name": name, "lines": [l for g in groups for l in g], "outputs": outputs, "counts": [h.handshake_retries, h.ports_tried, h.not_initialized, h.lookup_timeouts, h.registration_errors, h.candidates_failed],
                   "summary": h.summary(37), "tunnel": hh.tunnel_result(h)})
timeline = [{"line": l, "seconds": s, "text": hh.HopHealth().timeline(l, s)} for l in lines for s in (0.4, 7.5, 12.5, 100)]
registration = [{"ok": ok, "detail": d, "word": hh.registration_result(ok, d)} for ok, d in ((True, ""), (False, "wsarecv: An existing connection was forcibly closed"), (False, "EOF"), (False, "connection refused"), (False, "i/o TIMEOUT"), (False, "timed out"), (False, "weird"), (False, ""))]

good_wg = {"private_key": "k", "peers": [{"public_key": "p"}], "interface": {"addresses": {"v4": "172.16.0.2/32"}}}
good_mq = {"private_key": "k", "endpoint_pub_key": "e", "ipv4": "172.16.0.3"}
def hdr(doc): return base64.b64encode(json.dumps(doc).encode()).decode()
payload = {"v": 1, "wireguard": good_wg, "masque": good_mq}
cases = [("none", {}), ("too-large", {wd.HEADER: "A" * (wd.MAX_HEADER_BYTES + 1)}), ("not-base64", {wd.HEADER: "!!!"}), ("not-json", {wd.HEADER: base64.b64encode(b"x").decode()}), ("schema2", {wd.HEADER: hdr({**payload, "v": 2})}),
         ("array", {wd.HEADER: hdr([1])}), ("no-wireguard", {wd.HEADER: hdr({"v": 1, "masque": good_mq})}), ("wireguard-without-v4", {wd.HEADER: hdr({"v": 1, "wireguard": {**good_wg, "interface": {"addresses": {}}}, "masque": good_mq})}),
         ("masque-missing-key", {wd.HEADER: hdr({"v": 1, "wireguard": good_wg, "masque": {"private_key": "k", "ipv4": "1"}})}), ("first-write", {"Zapret-Warp-Account": hdr(payload)}), ("kept", {wd.HEADER: hdr(payload)}),
         ("replace-first", {wd.HEADER: hdr({**payload, "replace": True})}), ("replace-same-payload-again", {wd.HEADER: hdr({**payload, "replace": True})}),
         ("replace-new-payload", {wd.HEADER: hdr({**payload, "replace": True, "wireguard": {**good_wg, "private_key": "k2"}})})]
directory = tempfile.mkdtemp(); delivery = []
(Path(directory) / "warp-entry-profile.json.edge").write_text("edge", encoding="ascii")
for name, headers in cases:
    outcome = wd.apply(headers, directory)
    files = {f.name: f.read_text(encoding="utf-8") for f in sorted(Path(directory).iterdir())}
    delivery.append({"name": name, "headers": headers, "status": outcome.status, "detail": outcome.detail, "wg": outcome.wrote_wireguard, "mq": outcome.wrote_masque, "files": files})
(OUT / "warp-account.golden.json").write_text(json.dumps({"health": health, "timeline": timeline, "registration": registration, "delivery": delivery}, ensure_ascii=False), encoding="utf-8")
print(len(health), "sequences,", len(timeline), "timeline cases,", [d["status"] for d in delivery])
