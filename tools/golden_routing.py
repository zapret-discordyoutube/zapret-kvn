"""Record what the Python routing helpers make of a corpus of inputs (differential oracle for Kvn.Routing): list values, the "simple rule" builder, TUN bypass lists, the three-way
template merge on the shipped template, and the repair of a pasted config. Run on CT 201:  /opt/venv-kvn-win/bin/python tools/golden_routing.py
"""
import copy, json, os, sys
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT))
from xray_fluent.singbox_config import list_values, simple_rule, tun_bypass, route_explain, catalog   # noqa: E402
from xray_fluent.application import template_sync                             # noqa: E402
from xray_fluent.application.singbox_config_recovery import try_repair_singbox_config_text   # noqa: E402

DOMAINS = ["2ip.ru", "https://www.Example.com:443/path?x=1#f", "*.example.org", ".example.net", "Пример.рф", "www.a.b.c", "a..b", "-bad.com", "under_score.test", "x" * 64 + ".com", "ex ample.com", "user@host.example.com:8443", "localhost", "a.b", "http://[::1]:80/", "HTTPS://WWW.YOUTUBE.COM/watch", "ß.de", "xn--e1afmkfd.xn--p1ai", "1.2.3.4", "very.long." + "sub." * 40 + "example.com"]
SITE_TEXTS = ["2ip.ru", "domain:2ip.ru", "*.2ip.ru", "https://2ip.ru/path", "full:www.example.com", "keyword:video", "regexp:^.+\\.example\\.com$", "regex:(", "geosite:ads", "geosite:nope", "youtube", "you-tube", "ключевое", "a.b, c.d; e.f g.h", "# comment\n2ip.io\n\n  spaced.com  ", "full:bad domain", "keyword:", "domain:", "www.vk.com", "www.com", "Яндекс.рф", "regexp:a{2,3}\nyoutube.com"]
IP_TEXTS = ["203.0.113.7", "24.105.0.0/18", "2001:db8::/32", "10.0.0.1/8", "geoip:ru", "geoip:private", "geoip:nope", "1.2.3", "300.1.1.1", "1.2.3.4/33", "::1", "fe80::1%12", "8.8.8.8, 8.8.4.4", "192.168.1.0/24;10.0.0.0/8", "example.com", "1.2.3.4/255.255.255.0", " 5.6.7.8 "]
PROGRAM_TEXTS = ["telegram.exe", "Telegram", "C:\\Games\\WoW\\wow.exe", "C:\\Games\\WoW\\", "C:/Games/Other/*", "\"C:\\Program Files\\App\\a.exe\"", "Яндекс Музыка.exe", "a.exe, b.exe", "my.app.exe", "# c\nfirefox", "a+b(c).exe"]
TARGETS = ["proxy", "direct", simple_rule.BLOCK, "my-out"]
RULE_SETS = [set(), {"geosite-ads", "geoip-ru", "geosite-category-ru"}, {"geosite-ads", "geoip-ru"}]

TUN_TEXTS = ["203.0.113.7", "24.105.0.0/18", "8.8.8.8 8.8.4.4", "1.1.1.1, 1.0.0.1  # dns\n2606:4700::/32", "0.0.0.0/0", "10.1.2.3", "127.0.0.1", "224.0.0.1", "169.254.1.1", "example.com", "1.2.3.4/7", "2001:db8::/15", "2000::/16", "8.8.8.0/24, 8.8.8.128/25, 8.8.8.4", "100.64.0.1", "192.0.2.1", "198.18.0.5", "1.2.3.0/24\n1.2.3.0/24", "5.6.7.8/24", "93.184.216.34", "not an ip", "1.2.3.4:443"]

def rec(fn, *a, **k):
    try:
        return {"ok": fn(*a, **k)}
    except Exception as e:  # noqa: BLE001
        return {"error": type(e).__name__}

def main() -> None:
    out = {"domains": [], "lists": [], "rules": [], "patterns": [], "tun": [], "tun_doc": [], "merge": [], "repair": []}
    for d in DOMAINS:
        out["domains"].append({"in": d, "plain": list_values.normalize_domain(d), "dot": list_values.normalize_domain(d, keep_leading_dot=True), "simple": simple_rule.normalize_domain(d)})
    for field in ("domain", "domain_suffix", "domain_keyword", "ip_cidr", "port", "port_range", "process_path_regex"):
        for text in SITE_TEXTS[:12] + IP_TEXTS[:8] + ["1000:2000", "80, 443", ":", "1:2:3", "abc:def"]:
            values, problems = list_values.parse_list(field, text)
            out["lists"].append({"field": field, "in": text, "values": values, "problems": problems, "split": list_values.split_values(field, text)})
    out["value_problems"] = [{"field": "domain_suffix", "values": ["2ip.ru, 2ip.io", "ok.com", "bad value!", 5]}, {"field": "ip_cidr", "values": ["1.2.3.4", "x"]}]
    for rec_ in out["value_problems"]:
        rec_["result"] = list_values.value_problems(rec_["field"], rec_["values"])
    for target in TARGETS:
        for i, (s, ip, pr) in enumerate([(a, b, c) for a in SITE_TEXTS[:14] + [""] for b in ("", IP_TEXTS[0], IP_TEXTS[4]) for c in ("", PROGRAM_TEXTS[0])][::3]):
            for rs in RULE_SETS:
                for exc in (False, True):
                    r = simple_rule.build_rule(target, s, ip, pr, rs, except_russian=exc)
                    out["rules"].append({"target": target, "sites": s, "ips": ip, "programs": pr, "rule_sets": sorted(rs), "except_russian": exc, "rule": r.rule, "errors": r.errors, "summary": r.summary})
    for p in PROGRAM_TEXTS + ["", "  ", "x", "C:\\a\\"]:
        pat = simple_rule.process_pattern(p) if p.strip() else None
        out["patterns"].append({"in": p, "pattern": pat, "display": simple_rule.process_display(pat) if pat else None, "folder": simple_rule.is_folder_entry(p)})
    out["insert"] = [{"rules": rules, "index": simple_rule.insert_index(rules)} for rules in ([], [{"action": "sniff"}, {"action": "hijack-dns"}, {"outbound": "proxy"}], [{"action": "reject"}, {"outbound": "block"}, {"action": "sniff"}, {"x": 1}], [{"x": 1}, {"action": "sniff"}], ["junk", {"action": "sniff"}])]
    for t in TUN_TEXTS:
        parsed = tun_bypass.parse_addresses(t)
        out["tun"].append({"in": t, "cidrs": parsed.cidrs, "errors": parsed.errors, "widened": tun_bypass.widen_to_subnet(parsed.cidrs), "summary": tun_bypass.summary(parsed.cidrs)})
    out["collapse"] = [{"in": l, "out": tun_bypass.collapse(l)} for l in (["1.2.3.0/25", "1.2.3.128/25"], ["1.2.3.4/32", "1.2.3.0/24", "5.5.5.5/32"], ["2001:db8::/33", "2001:db8:8000::/33", "1.1.1.1/32"], ["bad", "9.9.9.9/32", "9.9.9.9/32"], [])]
    base = {"inbounds": [{"type": "mixed", "tag": "mixed-in"}, {"type": "tun", "tag": "tun-in", "interface_name": "x"}], "route": {"rules": []}}
    for add in (["203.0.113.0/24"], ["203.0.113.0/24", "198.51.100.0/24"], []):
        doc = copy.deepcopy(base); doc["inbounds"][1]["route_exclude_address"] = ["198.51.100.0/24"]
        added = tun_bypass.add_to_document(doc, add); removed = tun_bypass.remove_from_document(doc, ["198.51.100.0/24"]) if add else tun_bypass.remove_from_document(doc)
        out["tun_doc"].append({"add": add, "added": added, "doc": doc, "removed": removed, "current": tun_bypass.current(doc)})
    nodoc = {"inbounds": [{"type": "mixed"}]}
    out["tun_nodoc"] = rec(tun_bypass.add_to_document, nodoc, ["1.1.1.0/24"])
    conns = [tun_bypass.Connection("C:\\Games\\WoW\\wow.exe", "24.105.1.1"), tun_bypass.Connection("C:\\x\\telegram.exe", "149.154.167.51"), tun_bypass.Connection("C:\\Games\\WoW\\launcher.exe", "10.0.0.5"), tun_bypass.Connection("C:\\other.exe", "8.8.8.8"), tun_bypass.Connection("C:\\Games\\WoW\\wow.exe", "24.105.1.200")]
    out["remote"] = {"connections": [[c.path, c.remote] for c in conns], "entries": ["wow.exe", "telegram", "C:\\Games\\WoW\\"], "result": tun_bypass.remote_addresses_of_programs(conns, ["wow.exe", "telegram", "C:\\Games\\WoW\\"])}
    template = json.loads((OUT / "template.json").read_text(encoding="utf-8"))
    rules_user = copy.deepcopy(template); rules_user["route"]["rules"].insert(2, {"domain_suffix": ["example.org"], "action": "route", "outbound": "direct"})
    prev = copy.deepcopy(template); prev["route"]["final"] = "direct"; prev.pop("experimental", None)
    cur = copy.deepcopy(template); cur["dns"]["rules"] = (cur["dns"].get("rules") or []) + [{"rule_set": ["geosite-nope"], "server": "bootstrap-dns"}]
    cases = {"all stock": (copy.deepcopy(prev), prev, template), "user route": (rules_user, template, template), "user route, new dns": (rules_user, prev, cur), "user added key": ({**copy.deepcopy(template), "x_user": 1}, template, cur), "section removed in new": (copy.deepcopy(template), template, {k: v for k, v in template.items() if k != "experimental"})}
    for name, (active, previous, current) in cases.items():
        merged = template_sync.merge_stock_sections(active, previous, current)
        out["merge"].append({"name": name, "active": active, "previous": previous, "current": current, "merged": merged, "dangling_active": template_sync.has_dangling_dns_rule_sets(active), "dangling_current": template_sync.has_dangling_dns_rule_sets(current), "dropped": template_sync.drop_dangling_dns_rules(current)})
    for text in (json.dumps(json.dumps({"a": 1})), json.dumps([{"a": 1}]), json.dumps([{"a": 1}, {"b": 2}]), json.dumps({"a": 1}), "not json", json.dumps(json.dumps([1])), json.dumps([[{"a": 1}]])):
        r = try_repair_singbox_config_text(text)
        out["repair"].append({"in": text, "text": None if r is None else r.repaired_text, "description": None if r is None else r.description})
    # the route checker and the summaries, on the SHIPPED template (rule sets are matched by a fixed rule in both implementations; resolution by a fixed table)
    def match_set(definition, value):
        tag = str(definition.get("tag", ""))
        if "ru" in tag and not tag.startswith("geoip"):
            return value.endswith(".ru") or value.endswith(".su") or value.endswith(".xn--p1ai")
        if tag.startswith("geoip"):
            return value.startswith("77.") if tag.endswith("ru") else (None if definition.get("type") == "remote" else False)
        if definition.get("type") == "remote":
            return None
        return value.endswith(".com") and tag.startswith("geosite")
    table = {"example.com": ["93.184.216.34"], "yandex.ru": ["77.88.55.88", "2a02:6b8::2:242"], "vk.com": ["87.240.137.164"], "intranet.local": ["10.1.2.3"], "youtube.com": ["142.250.74.46"]}
    resolver = lambda name: table.get(name, [])        # noqa: E731
    hosts = ["example.com", "yandex.ru", "vk.com", "youtube.com", "intranet.local", "77.88.55.88", "10.0.0.5", "8.8.8.8", "https://WWW.Example.COM/x", "пример.рф", "nothing.invalid", "api.2ip.io", "[2001:db8::1]"]
    out["explain"] = []
    docs = {"template": template, "with simple rule": None}
    ruled = copy.deepcopy(template); ruled["route"]["rules"].insert(simple_rule.insert_index(ruled["route"]["rules"]), simple_rule.build_rule("proxy", "youtube.com\n2ip.io", "8.8.8.0/24", "telegram.exe", {t["tag"] for t in template["route"].get("rule_set", [])}, except_russian=True).rule)
    docs["with simple rule"] = ruled
    for name, doc in docs.items():
        for tun in (True, False):
            for host in hosts:
                v = route_explain.explain_route(doc, host, tun=tun, match_set=match_set, resolve=resolver)
                out["explain"].append({"doc": name, "tun": tun, "host": host, "target": v.target, "rule_index": v.rule_index, "maybe": [[m.index, m.reason] for m in v.maybe], "ips": v.ips, "notes": v.notes, "resolved_host": v.host})
    out["table"] = table
    out["explain_docs"] = docs
    out["summaries"] = [{"rule": r, "match": catalog.match_summary(r), "action": catalog.action_summary(r), "dns_action": catalog.action_summary(r, dns=True)} for r in (template["route"]["rules"] + template["dns"].get("rules", []) + ruled["route"]["rules"][:3])]
    out["labels"] = [{"field": f, "label": catalog.field_label(f)} for f in ("domain", "nonexistent", "process_path_regex")] + [{"enum": ["action", "route"], "label": catalog.enum_label("action", "route")}, {"enum": ["type", "logical"], "label": catalog.enum_label("type", "logical")}, {"outbound": "proxy", "label": catalog.outbound_label("proxy")}, {"outbound": "x", "label": catalog.outbound_label("x")}]
    (OUT / "routing.golden.json").write_text(json.dumps(out, ensure_ascii=False), encoding="utf-8")
    print({k: (len(v) if isinstance(v, list) else 1) for k, v in out.items()})

if __name__ == "__main__":
    main()
