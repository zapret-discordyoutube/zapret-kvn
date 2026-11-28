"""Record what the Python helpers of the structured routing pages (ui/singbox/sections.py, lists.py) make of the REAL template and of tricky documents: unique tags, references of a tag, the condition check of a rule, the options of
«add» by kind, and the launch-required tags (differential oracle for Kvn.Routing.StructuredSections). Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_sections.py"""
import copy, json, os, sys
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from PyQt6.QtWidgets import QApplication   # noqa: E402
app = QApplication([])
from qfluentwidgets import setTheme, Theme   # noqa: E402
setTheme(Theme.LIGHT)
from xray_fluent.singbox_config import schema as sc, document   # noqa: E402
from xray_fluent.ui.singbox import sections as S, lists as L    # noqa: E402

schema = sc.SingboxSchema.load(); template = json.loads((OUT / "template.json").read_text(encoding="utf-8"))
uniq = []
for base, items in [("new-set", []), ("new-set", [{"tag": "new-set"}]), ("new-set", [{"tag": "new-set"}, {"tag": "new-set-2"}]), ("a", [{"tag": ["x"]}, {"tag": 5}, "junk", {"tag": "a"}, {}]), ("dns-udp", template["dns"]["servers"]), ("proxy", template["outbounds"]), ("x", [{"tag": "x"}, {"tag": "x-3"}, {"tag": "x-2"}])]:
    uniq.append({"base": base, "items": items, "tag": L.unique_tag(base, items)})
refs = []
tags_in_template = sorted({o.get("tag") for o in template["outbounds"]} | {s.get("tag") for s in template["dns"]["servers"]} | {r.get("tag") for r in template["route"].get("rule_set", [])})
for tag in tags_in_template + ["nope", "direct", "proxy"]:
    for i, own in enumerate([None] + template["outbounds"][:2] + template["dns"]["servers"][:2]):
        refs.append({"tag": tag, "own_index": i, "count": S.count_references(template, tag, own if own is not None else {"__not_in_doc": 1})})
rules = [{"action": "route", "outbound": "proxy"}, {"type": "logical", "mode": "or", "rules": [], "action": "route", "outbound": "proxy"}, {"type": "logical", "mode": "and", "rules": [{"domain": ["a.b"]}], "action": "route", "outbound": "proxy"},
         {"domain_suffix": ["bad domain!"], "action": "route", "outbound": "proxy"}, {"domain_suffix": ["a.b"], "action": "route", "outbound": "proxy"}, {"ip_cidr": "10.0.0.0/33", "action": "route", "outbound": "direct"}, {"port": [80, "x"], "action": "route"},
         {"invert": True, "action": "reject"}, {"domain_keyword": ["a", ""], "action": "route"}, {}] + copy.deepcopy(template["route"]["rules"]) + copy.deepcopy(template["dns"]["rules"])
checks = [{"rule": r, "check": S._rule_condition_check(r)} for r in rules]
opts = {}
for name, node, common in [("dns_server", schema.definition("DNSServer"), ("udp", "tcp", "tls", "https", "quic", "h3", "local", "fallback", "hosts", "fakeip")), ("outbound", schema.array_item("outbounds"), ("direct", "block", "selector", "urltest", "socks", "http", "shadowsocks", "vless", "vmess", "trojan", "hysteria2", "tuic")),
                           ("endpoint", schema.array_item("endpoints"), ("wireguard", "warp")), ("inbound", schema.array_item("inbounds"), ("tun", "mixed", "socks", "http", "direct"))]:
    options = S._type_options(schema, node, common, lambda v: {"type": v}); opts[name] = [[o.label, o.submenu] for o in options]
required = {k: v for k, v in document.LAUNCH_REQUIRED_TAGS.items()}
notes = []
for section, items in (("outbounds", template["outbounds"]), ("dns.servers", template["dns"]["servers"]), ("inbounds", template["inbounds"])):
    for item in items: notes.append({"section": section, "item": item, "note": document.app_owned_note(section, item)})
(OUT / "sections.golden.json").write_text(json.dumps({"unique": uniq, "refs": refs, "checks": checks, "options": opts, "required": required, "notes": notes}, ensure_ascii=False), encoding="utf-8")
print(len(uniq), "unique,", len(refs), "refs,", len(checks), "checks;", {k: len(v) for k, v in opts.items()}, "; file", (OUT / "sections.golden.json").stat().st_size // 1024, "KB")
