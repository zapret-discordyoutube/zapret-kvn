"""Record what the Python diagnostics redaction makes of text, addresses and documents (differential oracle for Kvn.Services.Diagnostics).

Server addresses come from the corpus of real link shapes (links.golden.json); log lines are the real core lines kept in the Python tests (a real sing-box log of the WARP hop and real Xray notices) plus the forms a core prints
around a server (dial errors, outbound tags, sub-domains, neighbours that must NOT match). Python 3.13 `ipaddress` rules decide which addresses may stay in a log.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_diag.py"""
import importlib, json, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.diagnostics import export as ex, runtime_logging as rl   # noqa: E402

links = json.loads((OUT / "links.golden.json").read_text(encoding="utf-8"))
servers, seen = [], set()
for item in links:
    if item.get("ok") and item.get("server") and item["server"] not in seen:
        seen.add(item["server"]); servers.append({"id": f"node-{len(servers)}", "server": item["server"]})
extra = ["185-109-21-120.sslip.io", "185.109.21.121.nip.io", "2606:4700:4700::1111", "2A00:1450:4001:081B:0000:0000:0000:200E", "Example.COM.", "[2a00:1450::1]", "abc.de", "1.2.3.4", "93.184.216.34", "my-vpn.example.net", "10.20.30.40",
         "300-1-1-1.sslip.io", "a.b", "localhost", "::ffff:8.8.4.4", "2001:4860:4860::8888"]
for address in extra:
    if address not in seen: seen.add(address); servers.append({"id": f"node-{len(servers)}", "server": address})

probe_addresses = [s["server"] for s in servers] + ["127.0.0.1", "10.0.0.1", "172.16.5.4", "172.32.0.1", "192.168.1.1", "169.254.1.1", "224.0.0.1", "240.0.0.1", "255.255.255.255", "0.0.0.0", "100.64.0.1", "198.18.0.1", "198.20.0.1",
    "192.0.0.9", "192.0.0.8", "192.0.2.5", "::1", "::", "fe80::1", "fe80::1%eth0", "fc00::1", "fd12:3456::1", "ff02::1", "2001:db8::1", "2001:db8:0:0:0:0:0:1", "2001:1::1", "2001:1::3", "2001:10::1", "2002::1", "3fff::1", "64:ff9b::1",
    "64:ff9b:1::1", "100::1", "200::1", "2000::1", "::ffff:10.0.0.1", "::ffff:1.2.3.4", "::ffff:127.0.0.1", "01.2.3.4", "1.2.3", "1.2.3.4.5", "256.1.1.1", "0x1.2.3.4", "1.2.3.4 ", " 1.2.3.4", "1::2::3", "[::1]", "abc", "", "...."]
variants = [{"address": a, "variants": sorted(rl._address_variants(a))} for a in probe_addresses]

nodes = [type("N", (), {"id": s["id"], "server": s["server"]})() for s in servers]
rl.register_server_nodes(nodes)
refs = {s["server"]: rl.node_ref(s["id"]) for s in servers}

t = importlib.import_module("tests.test_warp_hop_health")
lines = [v for k, v in vars(t).items() if isinstance(v, str) and k.isupper() and k != "PREFIX"]
lines += ["2026/11/27 19:32:46.850825 [Warning] common/errors: The feature gRPC transport is deprecated", "[Warning] app/dns: failed to lookup domain", "-0400 2026-11-27 19:32:47 ERROR inbound/http[http-in]: bad request",
          "\x1b[31mERROR\x1b[0m outbound/vless[proxy]: failed\x07\x00 bell", "tab\there \x0b vt \x7f del", "  padded line \n", "", "plain line"]
templates = ["dial tcp {h}:443: i/o timeout", "outbound/vless[proxy]: connection to {h} failed", "lookup {h}. on 1.1.1.1:53: no such host", "x{h}", "{h}x", "sub.{h}", "{h}.evil.com", "{h}-1", "see [{h}]:8443", "{h}, {h};",
             "UPPER {H}", "https://{h}/sub?token=abc", "ping {h}:80 ok"]
for s in servers:
    for tpl in templates: lines.append(tpl.replace("{h}", s["server"]).replace("{H}", s["server"].upper()))
for item in links[:80]:
    inp = item["input"]
    if isinstance(inp, str) and "://" in inp and "\n" not in inp: lines += [inp, "error while parsing " + inp, "link=" + inp + " end"]
lines += ['password=hunter2 next', '"auth": "abc def" tail', "token: 'quoted value' x", "obfs-password=zzz", "obfs_password:qqq,", "PINSHA256=ab:cd", "private-key = x", "privatekey=aaa}", "shortid:'1a2b'", "ech=ZZZ;", "tokenx=1", "Authorization: Bearer abc",
          "uuid=1b4e28ba-2fa1-11d2-883f-0016d3cca427", "id 1B4E28BA-2FA1-11D2-883F-0016D3CCA427 end", "1b4e28ba-2fa1-11d2-883f-0016d3cca4277", "a1b4e28ba-2fa1-11d2-883f-0016d3cca427",
          "see http://example.org/a?b=c, and https://Sub.Example.com:8443/path\"quoted' <x>", "HTTP://UPPER.example", "ftp://not-http.example", "hy2://pw@host:1/#n and vless://u@h:1?x=y", "SS://abc", "ssh://not-share", "trojan://x\ttab"]
text = [{"input": l, "output": ex._redact_log_line(l), "runtime": rl.redact_runtime_log(l)} for l in lines]
secret_cases = [{"input": l, "secrets": s, "output": rl.redact_runtime_log(l, secrets=s)} for l, s in
                [("the key abcd1234 and abcd12345", ["abcd1234"]), ("short abc stays", ["abc", "", None]), ("two a1b2c3 d4e5f6", ["a1b2c3", "d4e5f6"]), ("overlap abcdefgh", ["abcd", "abcdefgh"])]]

docs_in = [
    {"id": "n1", "name": "Node", "Server": servers[0]["server"], "port": 443, "Private-Key": "k", "pre-shared-key": "p", "outbound": {"type": "vless", "uuid": "u", "tls": {"public_key": "pk", "short_id": "s", "server_name": servers[1]["server"]}}},
    {"nodes": [{"id": "a", "server": servers[2]["server"], "log": "dial " + servers[3]["server"] + ":443 failed", "list": [1, 2.5, True, None, "https://x.example/y", {"Token": "t", "note": "n"}]}], "settings": {"SUBSCRIPTION_DEVICE_ID": "d", "hwid": "h", "empty": {}, "arr": []}},
    ["x", {"key": "k"}, ["y", {"Auth_Str": "a"}], 7, None, False], "https://top.level/url", 5, None, True,
    {"big": 12345678901234567890, "neg": -3, "float": 1.5, "unicode": "Привет мир", "s": "  spaced  ", "Set-Cookie": "c", "Proxy-Authorization": "p", "Certificate-SHA256": "c", "pin_sha256": "p"},
]
docs = [{"input": d, "output": ex._redact(d)} for d in docs_in]

# the archive itself (parsed; the file formatting is not part of the contract)
import tempfile, zipfile
from xray_fluent.diagnostics.runtime_errors import RecordedRuntimeFailure
class State:
    def __init__(self): self.nodes = nodes
    def to_dict(self): return docs_in[1]
many_logs = [f"line {i} dial {servers[i % len(servers)]['server']}:443 https://u{i}.example/x" for i in range(5100)]
with tempfile.TemporaryDirectory() as d:
    zp = Path(d) / "sub" / "diag.zip"
    ex.export_diagnostics(zp, State(), many_logs, runtime_errors=[], runtime=None)
    with zipfile.ZipFile(zp) as z:
        archive_none = {n: z.read(n).decode("utf-8") for n in z.namelist()}
    ex.export_diagnostics(zp, State(), ["short"], runtime_errors=[], runtime=docs_in[0])
    with zipfile.ZipFile(zp) as z:
        archive_rt = {n: z.read(n).decode("utf-8") for n in z.namelist()}
archive = {"names": list(archive_none), "state": json.loads(archive_none["state_redacted.json"]), "logs_last": archive_none["recent_logs.txt"].split("\n"), "runtime_none": json.loads(archive_none["runtime_redacted.json"]),
           "runtime_errors": json.loads(archive_none["runtime_errors.json"]), "runtime_with": json.loads(archive_rt["runtime_redacted.json"]), "short_logs": archive_rt["recent_logs.txt"], "state_doc": docs_in[1], "runtime_doc": docs_in[0], "logs_count": len(many_logs), "meta_keys": sorted(json.loads(archive_none["meta.json"]))}

# ---- support bundle ----
from xray_fluent.support import bundle as sb
support_lines = [r"C:\Users\Ivan Petrov\AppData\Local\Zapret\app.log opened", r"d:/users/Anna/x/y.txt", "/home/alice/.config/z and /Users/bob/Library", r"C:\\Users\\\\Carol\\file", "token = abc123 key: k1 PASSWORD=pw uuid:u secret=s passwd = p", "monkey=1 keyboard: x tokenizer=2",
                 "api key=\"quoted\" 'x' end", "ключ key=значение", "https://sub.example.org/a?token=zz in log"] + lines[:60:3]
support_text = [{"input": l, "output": sb.redact_support_text(l)} for l in support_lines]
app_log = "\n".join(f"{i:04d} " + support_lines[i % len(support_lines)] for i in range(220)) + "\n"
update_log = "first\r\nsecond \x0c third\rfourth\x1c fifth\x85 sixth\u2028seventh\u2029eighth\n\ntail no newline"
files = {"app.log": app_log, "update.log": update_log, "startup.log": "", "update_stall.log": "no newline at all, cut " * 3}
sb.MAX_TAIL_BYTES = 3000
from datetime import datetime, timezone
stamp = datetime(2026, 11, 28, 12, 0, 0, tzinfo=timezone.utc)
with tempfile.TemporaryDirectory() as d:
    logdir = Path(d) / "logs"; logdir.mkdir()
    for n, t in files.items(): (logdir / n).write_bytes(t.encode("utf-8"))
    zp = Path(d) / "x.zip"
    with zipfile.ZipFile(zp, "w") as z: z.writestr("recent_logs.txt", "already here"); z.writestr("logs/update.log", "old copy kept")
    res = sb.append_support_files(zp, logdir, mirror_tag="m-1", now=stamp)
    with zipfile.ZipFile(zp) as z: entries = {n: z.read(n).decode("utf-8") for n in z.namelist()}
support = {"texts": support_text, "files": files, "max_tail": 3000, "included": res.included, "missing": res.missing, "names": list(entries), "logs": {n: v for n, v in entries.items() if n.startswith("logs/")}, "info": json.loads(entries["support.json"])}
(OUT / "diagnostics.golden.json").write_text(json.dumps({"servers": servers, "refs": refs, "variants": variants, "text": text, "secrets": secret_cases, "docs": docs, "archive": archive, "support": support, "many_logs": many_logs[-5:] and "see archive.logs_last"}, ensure_ascii=False), encoding="utf-8")
print(len(servers), "servers,", len(variants), "address cases,", len(text), "lines,", len(docs), "docs;", sum(1 for t in text if t["output"] != t["input"]), "lines changed;", "archive entries:", archive["names"])
