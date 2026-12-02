"""Record what the Python runtime planner makes of the link CORPUS nodes (VMess/Trojan on Xray, Shadowsocks/SOCKS/HTTP/TUIC/Hysteria/anytls
on sing-box, NaiveProxy on the stock naive client), in TUN and proxy mode, with the deterministic environment of golden_plans.py.

The real test subscription has no such servers, so this proves parity of the planned configuration with the Python planner, not that a live
server accepts it. Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_corpus_plans.py
(after tools/golden_links.py). Writes tests/Kvn.Tests/corpus/{template.json,plans.golden.json}.
"""
import json, os, sys
from pathlib import Path

os.environ.setdefault("KVN_PY_ROOT", "/root/zapret-kvn/windows")
sys.path.insert(0, str(Path(__file__).resolve().parent))
import golden_plans as gp                                                      # noqa: E402  (patches the planner's randomness)
from xray_fluent.importer.link_parser import parse_single                      # noqa: E402

OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
PER_SCHEME = {"vmess": 8, "trojan": 6, "ss": 4, "socks": 4, "http": 3, "tuic": 2, "hysteria": 2, "anytls": 1, "naive": 2}

def pick() -> list[str]:
    golden = json.loads((OUT / "links.golden.json").read_text(encoding="utf-8"))
    taken, chosen, shapes = {}, [], set()
    for rec in golden:
        if not rec["ok"] or rec["scheme"] not in PER_SCHEME:
            continue
        ob = rec["outbound"]; stream = ob.get("streamSettings") or {}
        shape = (rec["scheme"], stream.get("network"), stream.get("security"), bool(ob.get("server_ports")))   # diversity of branches
        if shape in shapes or taken.get(rec["scheme"], 0) >= PER_SCHEME[rec["scheme"]]:
            continue
        shapes.add(shape); taken[rec["scheme"]] = taken.get(rec["scheme"], 0) + 1; chosen.append(rec["input"])
    return chosen

def main() -> None:
    rp = gp.rp
    tpl = Path(gp.ROOT) / "data" / "templates" / "sing-box" / "default.json"
    text = tpl.read_text(encoding="utf-8"); (OUT / "template.json").write_text(text, encoding="utf-8")
    doc = rp.parse_singbox_document(tpl, text)
    paths = {k: str(v.resolve()) for k, v in vars(rp).items() if isinstance(v, Path) and k.isupper()}
    env = {"template_path": str(tpl), "text_hash": doc.text_hash, "paths": paths, "speed_test_xray": str(rp.SPEED_TEST_XRAY_PATH.resolve()), "speed_test_hysteria": str(rp.SPEED_TEST_HYSTERIA_PATH.resolve()), "speed_test_singbox": str(rp.SPEED_TEST_SINGBOX_PATH.resolve())}
    records = []
    for index, link in enumerate(pick()):
        node = parse_single(link); node.id = f"corpus-{index}"
        modes = (("tun", lambda d, n: rp.plan_singbox_runtime(d, n)), ("proxy", lambda d, n: rp.plan_singbox_proxy_runtime(d, n)),
                 # IPv6 first and the proxy ports open to the home network: the options of the settings page
                 ("tun-lan-v6", lambda d, n: rp.plan_singbox_runtime(d, n, share_lan=True, server_ipv6_first=True)),
                 ("proxy-v6", lambda d, n: rp.plan_singbox_proxy_runtime(d, n, server_ipv6_first=True)))
        for mode, fn in modes:
            gp.det.reset(); rec = {"i": index, "link": link, "scheme": node.scheme, "mode": mode}
            try:
                rec["plan"] = gp.plain(fn(doc, node)); rec["error"] = None
            except Exception as exc:                                  # noqa: BLE001 - the type and message are the oracle for refusals
                rec["plan"] = None; rec["error"] = type(exc).__name__; rec["message"] = str(exc)
            rec["alloc"] = {"tcp": gp.det.tcp, "udp": gp.det.udp, "creds": gp.det.creds, "tun": gp.det.tun}
            records.append(rec)
    (OUT / "plans.golden.json").write_text(json.dumps({"env": env, "records": records}, ensure_ascii=False, default=str), encoding="utf-8")
    by = {}
    for r in records:
        key = f"{r['scheme']}:{(r['plan'] or {}).get('outcome', 'ERR ' + str(r['error']))}"
        by[key] = by.get(key, 0) + 1
    print("plans:", len(records), by)

if __name__ == "__main__":
    main()
