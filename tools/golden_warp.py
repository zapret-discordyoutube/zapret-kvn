"""Record what the Python WARP entry hop (`apply_warp_entry`) makes of the plans of corpus nodes (differential oracle for Kvn.Runtime.WarpPlan / WarpEntry / WarpEdges).

Same deterministic environment as golden_corpus_plans.py (ports, credentials). For every node of a set that covers each protocol owner (Xray: VLESS, VMess, Trojan; sing-box: Shadowsocks, SOCKS, HTTP, TUIC, AnyTLS, Hysteria 1;
the official Hysteria client with a port-hopping server; Amnezia; Naive) in TUN and proxy mode, with a pool of sing-box servers, the hop is applied to the plan: the plan after it, or the refusal, is recorded. The extra-edges
file is also exercised: valid() on lists of every kind and apply() on headers (written to a temp folder).
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_warp.py   (after tools/golden_links.py)
"""
import base64, copy, json, os, sys, tempfile
from pathlib import Path
os.environ.setdefault("KVN_PY_ROOT", "/root/zapret-kvn/windows")
sys.path.insert(0, str(Path(__file__).resolve().parent))
import golden_plans as gp                                                      # noqa: E402  (patches the planner's randomness)
from xray_fluent.importer.link_parser import parse_single                      # noqa: E402
from xray_fluent.network import warp_edges                                     # noqa: E402

OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
PER_SCHEME = {"vless": 1, "vmess": 4, "trojan": 3, "ss": 3, "socks": 2, "http": 2, "tuic": 1, "hysteria": 1, "hysteria2": 5, "anytls": 1, "naive": 1, "awg": 1}
PROFILE = "C:\\kvn-test\\warp-entry-profile.json"

def pick():
    golden = json.loads((OUT / "links.golden.json").read_text(encoding="utf-8"))
    taken, chosen, shapes = {}, [], set()
    for rec in golden:
        if not rec["ok"]:
            continue
        scheme = rec["scheme"]
        if scheme not in PER_SCHEME or taken.get(scheme, 0) >= PER_SCHEME[scheme]:
            continue
        ob = rec["outbound"]; stream = ob.get("streamSettings") or {}
        shape = (scheme, stream.get("network"), stream.get("security"), bool(ob.get("server_ports")), "," in str(rec["input"]).split("@")[-1].split("?")[0] if scheme == "hysteria2" else None)
        if shape in shapes: continue
        shapes.add(shape); taken[scheme] = taken.get(scheme, 0) + 1; chosen.append(rec["input"])
    return chosen

def main() -> None:
    rp = gp.rp
    tpl = Path(gp.ROOT) / "data" / "templates" / "sing-box" / "default.json"
    doc = rp.parse_singbox_document(tpl, tpl.read_text(encoding="utf-8"))
    paths = {k: str(v.resolve()) for k, v in vars(rp).items() if isinstance(v, Path) and k.isupper()}
    links = pick()
    pool_links = [l for l in links if l.startswith(("ss://", "socks"))][:3]
    records = []
    for index, link in enumerate(links):
        for tun in (True, False):
            gp.det.reset()
            node = parse_single(link); node.id = f"warp-{index}"
            pool = []
            for k, pl in enumerate(pool_links):
                p = parse_single(pl); p.id = f"warp-pool-{k}"; pool.append(p)
            rec = {"i": index, "link": link, "scheme": node.scheme, "tun": tun}
            try:
                plan = (rp.plan_singbox_runtime(doc, node, pool_nodes=[node] + pool) if tun else rp.plan_singbox_proxy_runtime(doc, node, pool_nodes=[node] + pool))
                rec["before_outcome"] = plan.outcome
                rp.apply_warp_entry(plan, PROFILE, tun=tun)
                after = gp.plain(plan)
                rec["after"] = {k: after.get(k) for k in ("singbox_config", "provider_payload", "xray_sidecar", "hysteria_sidecar", "amnezia_sidecar", "naive_sidecar", "warp_entry", "warp_udp_relays")}
                rec["error"] = None
            except Exception as exc:                                  # noqa: BLE001 - the type and message are the oracle for refusals
                rec["after"] = None; rec["error"] = type(exc).__name__; rec["message"] = str(exc)
            rec["alloc"] = {"udp": gp.det.udp}
            records.append(rec)
    # the edges list
    def vedges(value): return warp_edges.valid(value)
    good = {"transport": "masque-http2", "address": "162.159.198.2", "port": 443, "sni": "www.cloudflare.com"}
    lists = [[good], [good, dict(good)], [{"transport": "wireguard", "address": "188.114.97.1", "port": 2408}], [{"transport": "wireguard", "address": "188.114.97.1", "sni": "x.example"}],
             [{"transport": "masque-quic", "address": "2606:4700::1"}, {"transport": "masque-quic", "address": "not-an-ip"}], [{"transport": "ftp", "address": "1.1.1.1"}],
             [{"transport": "masque-http2", "address": "1.1.1.1", "port": 70000}], [{"transport": "masque-http2", "address": "1.1.1.1", "port": "443"}], [{"transport": "masque-http2", "address": "1.1.1.1", "port": True}],
             [{"transport": "masque-http2", "address": "1.1.1.1", "sni": "bad name"}], [{"transport": "masque-http2", "address": "1.1.1.1", "sni": 5}], [{"transport": "masque-http2", "address": "1.1.1.1", "sni": 0}],
             [{"transport": "masque-http2", "address": "1.1.1.1", "sni": ""}], [{"transport": "masque-http2", "address": 5}], ["x", 5, None, {}], "not a list", None,
             [{"transport": "masque-quic", "address": f"10.0.0.{i}"} for i in range(1, 25)], [{"transport": "masque-http2", "address": "1.2.3.4", "port": 0}], [{"transport": "masque-http2", "address": "1.2.3.4", "port": 443.0}],
             [{"transport": "masque-http2", "address": "::ffff:1.2.3.4", "port": 1}], [{"transport": "masque-http2", "address": "1", "port": 1}], [{"transport": "masque-http2", "address": " 1.2.3.4"}]]
    valid_records = [{"input": l, "output": vedges(l)} for l in lists]
    def hdr(doc): return base64.b64encode(json.dumps(doc).encode()).decode()
    headers = [("none", {}), ("blank", {"zapret-warp-edges": "   "}), ("upper-case-name", {"Zapret-Warp-Edges": hdr({"v": 1, "edges": [good]})}), ("bad-base64", {"zapret-warp-edges": "!!!!"}), ("bad-padding", {"zapret-warp-edges": "YQ"}),
               ("not-json", {"zapret-warp-edges": base64.b64encode(b"nope").decode()}), ("v2", {"zapret-warp-edges": hdr({"v": 2, "edges": [good]})}), ("edges-not-list", {"zapret-warp-edges": hdr({"v": 1, "edges": 5})}),
               ("array-root", {"zapret-warp-edges": hdr([1, 2])}), ("too-long", {"zapret-warp-edges": "A" * (warp_edges.MAX_HEADER_BYTES + 1)}), ("ok", {"zapret-warp-edges": hdr({"v": 1, "edges": [good, {"transport": "wireguard", "address": "188.114.96.1", "port": 2408}]})}),
               ("ok-again-same", {"zapret-warp-edges": hdr({"v": 1, "edges": [good, {"transport": "wireguard", "address": "188.114.96.1", "port": 2408}]})}), ("empty-list-removes", {"zapret-warp-edges": hdr({"v": 1, "edges": []})}),
               ("empty-list-again", {"zapret-warp-edges": hdr({"v": 1, "edges": []})}), ("only-bad-removes", {"zapret-warp-edges": hdr({"v": 1, "edges": [{"transport": "x"}]})}), ("ok-after", {"zapret-warp-edges": hdr({"v": 1, "edges": [good]})})]
    directory = tempfile.mkdtemp(); apply_records = []
    for name, h in headers:
        result = warp_edges.apply(h, directory); path = warp_edges.edges_path(Path(directory) / "warp-entry-profile.json")
        apply_records.append({"name": name, "headers": h, "result": result, "file": path.read_text(encoding="utf-8") if path.exists() else None, "loaded": warp_edges.load(Path(directory) / "warp-entry-profile.json")})
    (OUT / "warp.golden.json").write_text(json.dumps({"env_paths": paths, "profile": PROFILE, "records": records, "valid": valid_records, "apply": apply_records}, ensure_ascii=False, default=str), encoding="utf-8")
    by = {}
    for r in records:
        key = f"{r['scheme']}:{'tun' if r['tun'] else 'proxy'}:{r['error'] or ('hop' if (r['after'] or {}).get('warp_entry', {}).get('chained') or (r['after'] or {}).get('warp_entry', {}).get('rerouted') else 'no-hop')}"
        by[key] = by.get(key, 0) + 1
    print(len(records), "records", by)

main()
