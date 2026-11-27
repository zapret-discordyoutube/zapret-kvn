"""Record what the Python runtime planner makes of the REAL nodes (M2 golden). Run on win10 with the app's venv after golden_nodes.py.

Randomness (ports, loopback credentials, TUN interface name) is replaced by a deterministic, call-order-based environment so the C# planner
can be given the same one; the recorded allocation calls prove both planners ask for the same things in the same order. Output goes to the
private folder; only structure (counts, key names) is printed, never a value.
"""
import copy, dataclasses, hashlib, json, os, sys, types
from pathlib import Path

ROOT = os.environ.get("KVN_PY_ROOT", r"C:\Users\privacy\ZapretKVN-local-release")
OUT = Path(os.environ.get("KVN_GOLDEN_DIR", r"C:\Users\privacy\kvn-golden"))
sys.dont_write_bytecode = True
sys.path.insert(0, ROOT)
from xray_fluent.importer.subscription_parser import parse_subscription_payload   # noqa: E402
from xray_fluent.importer.link_parser import parse_single                          # noqa: E402
import xray_fluent.engines.singbox.runtime_planner as rp                           # noqa: E402

class Det:
    """Deterministic environment shared by the Python golden run and the C# planner tests."""
    def __init__(self): self.reset()
    def reset(self): self.n = 0; self.tcp = []; self.udp = 0; self.creds = 0; self.tun = 0
    def find_free_port(self, *, preferred, port_range=None, excluded=None, allow_ephemeral_fallback=False):
        excluded = excluded or set()
        cands = ([preferred] if preferred > 0 else []) + [p for p in (port_range or range(preferred, preferred + 100)) if p != preferred]
        for p in cands:
            if p > 0 and p not in excluded:
                self.tcp.append([preferred, p]); return p
        raise RuntimeError("no port")
    def free_udp_port(self): self.udp += 1; return 40000 + self.udp
    def credentials(self, *, prefix="local", password_length=24):
        self.creds += 1; return (f"{prefix}-user-{self.creds}", (f"{prefix}-pass-{self.creds}" + "x" * password_length)[:password_length])
    def tun_name(self): self.tun += 1; return f"xftun{self.tun:06x}"

det = Det()
rp._find_free_port = det.find_free_port
rp._free_udp_port = det.free_udp_port
rp.generate_local_proxy_credentials = det.credentials
rp._generate_tun_interface_name = det.tun_name
rp.cached_addresses = lambda *a, **k: []

class _FakeSock:                       # every local port counts as free (the C# side injects the same assumption)
    def __enter__(self): return self
    def __exit__(self, *a): return False
    def bind(self, addr): return None
rp.socket = types.SimpleNamespace(socket=lambda *a, **k: _FakeSock(), AF_INET=2, SOCK_STREAM=1)

def nodes():
    out = []
    for label in ("vless", "hysteria2"):
        body = (OUT / f"{label}.body").read_bytes(); headers = json.loads((OUT / f"{label}.headers.json").read_text(encoding="utf-8"))
        url = (OUT / f"{label}.url.txt").read_text(encoding="utf-8")
        out += [(label, n) for n in parse_subscription_payload(body, headers=headers, source_url=url).nodes]
    out.append(("awg", parse_single((OUT / "awg.conf").read_text(encoding="utf-8"))))
    for i, (_label, n) in enumerate(out): n.id = f"real-{i}"      # node ids are random UUIDs; the plan only uses them for a log label
    return out

def plain(o):
    if dataclasses.is_dataclass(o) and not isinstance(o, type): return {f.name: plain(getattr(o, f.name)) for f in dataclasses.fields(o)}
    if isinstance(o, dict): return {str(k): plain(v) for k, v in o.items()}
    if isinstance(o, (list, tuple, set, frozenset)): return [plain(v) for v in o]
    if isinstance(o, Path): return str(o)
    return o

def contract_record(doc, mode):
    """The template contract layer alone (shared by every plan): inbounds, proxy ports, metrics port, TUN name, speed-test route."""
    det.reset(); payload = copy.deepcopy(doc.payload); rp.strip_singbox_proxy_inbounds(payload)
    if mode == "tun":
        sel = rp._ensure_singbox_proxy_runtime_contract(payload, allowed_proxy_ports=None, listen=rp._LOOPBACK_PROXY_LISTEN)
        clash = rp._ensure_singbox_metrics_contract(payload); rp._ensure_singbox_tun_runtime_contract(payload)
    else:
        rp._strip_singbox_tun_inbounds(payload)
        sel = rp._ensure_singbox_proxy_runtime_contract(payload, allowed_proxy_ports=None); clash = rp._ensure_singbox_metrics_contract(payload)
    return {"mode": mode, "payload": payload, "selection": dataclasses.asdict(sel), "clash_api_port": clash,
            "alloc": {"tcp": det.tcp, "udp": det.udp, "creds": det.creds, "tun": det.tun}}

def main():
    tpl = Path(ROOT) / "data" / "templates" / "sing-box" / "default.json"
    text = tpl.read_text(encoding="utf-8"); (OUT / "template.json").write_text(text, encoding="utf-8")
    doc = rp.parse_singbox_document(tpl, text)
    paths = {k: str(v.resolve()) for k, v in vars(rp).items() if isinstance(v, Path) and k.isupper()}
    env = {"template_path": str(tpl), "text_hash": doc.text_hash, "paths": paths, "speed_test_xray": str(rp.SPEED_TEST_XRAY_PATH.resolve()), "speed_test_hysteria": str(rp.SPEED_TEST_HYSTERIA_PATH.resolve()), "speed_test_singbox": str(rp.SPEED_TEST_SINGBOX_PATH.resolve())}
    contracts = [contract_record(doc, m) for m in ("tun", "proxy")]
    (OUT / "contracts.json").write_text(json.dumps({"env": env, "records": contracts}, ensure_ascii=False), encoding="utf-8")
    for c in contracts: print(f"contract {c['mode']:5s}: inbounds={len(c['payload'].get('inbounds', []))} route_rules={len(c['payload'].get('route', {}).get('rules', []))} socks={c['selection']['socks_port']} http={c['selection']['http_port']} clash={c['clash_api_port']} tun_names={c['alloc']['tun']}")
    records = []
    for index, (source, node) in enumerate(nodes()):
        for mode, fn in (("tun", rp.plan_singbox_runtime), ("proxy", rp.plan_singbox_proxy_runtime)):
            det.reset(); rec = {"i": index, "source": source, "mode": mode}
            try:
                plan = fn(doc, node); rec["plan"] = plain(plan); rec["error"] = None
            except Exception as exc:                      # noqa: BLE001 - recorded by type only
                rec["plan"] = None; rec["error"] = type(exc).__name__
            rec["alloc"] = {"tcp": det.tcp, "udp": det.udp, "creds": det.creds, "tun": det.tun}
            records.append(rec)
    (OUT / "plans.json").write_text(json.dumps({"records": records}, ensure_ascii=False, default=str), encoding="utf-8")
    print("records:", len(records), "| errors:", sum(1 for r in records if r["error"]))
    for source in ("vless", "hysteria2", "awg"):
        for mode in ("tun", "proxy"):
            r = next(x for x in records if x["source"] == source and x["mode"] == mode)
            if r["error"]: print(f"  {source:9s} {mode:5s} ERROR {r['error']}"); continue
            p = r["plan"]; side = [k for k in ("xray_sidecar", "hysteria_sidecar", "amnezia_sidecar", "naive_sidecar") if p.get(k)]
            print(f"  {source:9s} {mode:5s} outcome={p['outcome']:20s} sidecar={','.join(side) or '-':16s} top-level keys={len(p['singbox_config'])} inbounds={len(p['singbox_config'].get('inbounds', []))} outbounds={len(p['singbox_config'].get('outbounds', []))} alloc_tcp={len(r['alloc']['tcp'])} creds={r['alloc']['creds']} json_bytes={len(json.dumps(p))}")

if __name__ == "__main__":
    main()
