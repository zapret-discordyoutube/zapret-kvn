"""Record what the Python importer makes of the REAL test subscription (owner decision 2026-11-27: real-data differential tests).

Run on win10 with the app's venv. It saves the raw subscription answers and a hashed "shape" of every node into a private
folder (default C:\\Users\\privacy\\kvn-golden) and prints COUNTS ONLY: no server, port, name, uuid or URL ever reaches the
output or the session log. The C# importer must reproduce these shapes from the same raw answers.
"""
import hashlib, json, os, sys, urllib.request
from pathlib import Path

ROOT = os.environ.get("KVN_PY_ROOT", r"C:\Users\privacy\ZapretKVN-local-release")
OUT = Path(os.environ.get("KVN_GOLDEN_DIR", r"C:\Users\privacy\kvn-golden"))
# KVN_GOLDEN_KEEP=hysteria2: reuse the saved answer of these sources instead of fetching it again (2026-12-10: the test person's VLESS keys were rotated, so VLESS
# had to be fetched anew, while the fresh Hysteria2 answer lost the Salamander and Xray-expressible keys that the saved, still working one has)
KEEP = {x for x in os.environ.get("KVN_GOLDEN_KEEP", "").split(",") if x}
sys.dont_write_bytecode = True
sys.path.insert(0, ROOT)
from tests import real_subscription as rs                                   # noqa: E402
from xray_fluent.importer.subscription_parser import parse_subscription_payload  # noqa: E402
from xray_fluent.importer.link_parser import parse_single                   # noqa: E402
from xray_fluent.application.protocol_core import protocol_core             # noqa: E402

def h(*parts) -> str:
    return hashlib.sha256("|".join(str(p) for p in parts).encode("utf-8")).hexdigest()

def shape(source: str, n) -> dict:
    return {"source": source, "scheme": n.scheme, "core": protocol_core(n).value, "id": h(n.scheme, n.server, n.port),
            "name": h(n.name), "has_link": bool(n.link), "has_outbound": bool(n.outbound)}

def classify(body: bytes) -> str:
    t = body.lstrip()[:1]
    return "json" if t in (b"{", b"[") else "plain-uri-lines" if b"://" in body[:4000] else "base64-or-other"

def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    doc = rs._document()
    golden, info, outbounds, info_kept = [], {}, [], []
    for label, key in (("vless", "vless_subscription_url"), ("hysteria2", "hysteria2_subscription_url")):
        url = doc[key]
        if label in KEEP:   # the saved answer stays (its keys still work and it has kinds the fresh answer lost); only the shapes are recomputed
            body, headers = (OUT / f"{label}.body").read_bytes(), json.loads((OUT / f"{label}.headers.json").read_text(encoding="utf-8")); url = (OUT / f"{label}.url.txt").read_text(encoding="utf-8")
            info_kept.append(label)
        else:
            req = urllib.request.Request(url, headers={"User-Agent": "ZapretKVN"})
            with urllib.request.urlopen(req, timeout=30) as reply:                # noqa: S310 - the test person's own https URL
                body, headers = reply.read(), dict(reply.headers)
        (OUT / f"{label}.body").write_bytes(body)
        (OUT / f"{label}.headers.json").write_text(json.dumps(headers), encoding="utf-8")
        (OUT / f"{label}.url.txt").write_text(url, encoding="utf-8")
        nodes = parse_subscription_payload(body, headers=headers, source_url=url).nodes
        golden += [shape(label, n) for n in nodes]; outbounds += [n.outbound for n in nodes]
        info[label] = {"bytes": len(body), "kind": classify(body), "nodes": len(nodes)}
    awg = doc["awg_conf"]
    (OUT / "awg.conf").write_text(awg, encoding="utf-8")
    awg_node = parse_single(awg); golden.append(shape("awg", awg_node)); outbounds.append(awg_node.outbound)
    info["awg"] = {"bytes": len(awg), "kind": "wireguard-conf", "nodes": 1}
    (OUT / "nodes.json").write_text(json.dumps(golden), encoding="utf-8")
    (OUT / "outbounds.json").write_text(json.dumps(outbounds, ensure_ascii=False), encoding="utf-8")
    by = {}
    for g in golden:
        by.setdefault((g["source"], g["scheme"], g["core"]), 0)
        by[(g["source"], g["scheme"], g["core"])] += 1
    print("total nodes:", len(golden), "| kept saved answers:", ",".join(info_kept) or "none")
    for k, v in sorted(info.items()): print(f"source {k}: kind={v['kind']} bytes={v['bytes']} nodes={v['nodes']}")
    for (src, sch, core), c in sorted(by.items()): print(f"  {src:10s} scheme={sch:10s} core={core:9s} count={c}")
    print("unique node ids:", len({g['id'] for g in golden}), "| nodes without link:", sum(not g['has_link'] for g in golden))

if __name__ == "__main__":
    main()
