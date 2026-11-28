"""Record what the Python Zapret engine makes of the shipped presets, strategy catalogs and servers (differential oracle for Kvn.Zapret).

What is recorded: the endpoint of every corpus server, the summary of every preset, every catalog strategy, and the exact winws2 command line (as a hash and a length) for every
preset x a set of server rules (TCP, QUIC and WireGuard servers with the catalog's strategies, with and without pool rules). The resolved IPs are fixed documentation addresses,
so no DNS is involved. Run on CT 201:  /opt/venv-kvn-win/bin/python tools/golden_zapret.py   (needs tools/golden_links.py run first)
"""
import hashlib, json, os, sys
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT))
from xray_fluent.importer.link_parser import parse_single                       # noqa: E402
from xray_fluent.engines.zapret import presets, strategies, blobs               # noqa: E402
from xray_fluent.engines.zapret.command import ServerRule, build_arguments, drop_missing_lists  # noqa: E402
from xray_fluent.engines.zapret.endpoint import ResolvedEndpoint, endpoint_for_node, ServerEndpoint  # noqa: E402

ZAPRET = ROOT / "zapret"

def h(value) -> str:
    """A hash of plain text: a list of strings is joined by newlines, a list of lists by 0x1E with the inner lists joined by 0x1F (so the C# side needs no JSON writer to match)."""
    def flat(v):
        if isinstance(v, (list, tuple)):
            return "\x1e".join("\x1f".join(x) if isinstance(x, (list, tuple)) else str(x) for x in v) if v and isinstance(v[0], (list, tuple)) or (v and not all(isinstance(x, str) for x in v)) else "\n".join(v)
        return str(v)
    return hashlib.sha256(flat(value).encode("utf-8")).hexdigest()[:16]

def main() -> None:
    golden = json.loads((OUT / "links.golden.json").read_text(encoding="utf-8"))
    endpoints = []
    for rec in golden:
        if not rec["ok"]:
            continue
        node = parse_single(rec["input"])
        ep = endpoint_for_node(node)
        endpoints.append({"input": rec["input"], "endpoint": None if ep is None else {"kind": ep.kind, "hosts": list(ep.hosts), "ports": list(ep.ports)}})

    preset_records = {}
    for info in presets.list_preset_infos():
        args = presets.preset_arguments(info.name)
        dropped, notes = drop_missing_lists(args, lambda name: (ZAPRET / name).is_file())
        s = info.summary
        preset_records[info.name] = {"arg_count": info.arg_count, "description": info.description, "args_hash": h(args), "dropped_hash": h(dropped), "notes": notes,
                                     "summary": {"profiles": s.profiles, "tcp": s.tcp_ports, "udp": s.udp_ports, "targets": list(s.targets), "catch_all": s.catch_all, "short": s.short()}}

    catalogs = {}
    for transport in ("tcp", "udp"):
        cat = strategies.load_strategy_catalog(transport)
        catalogs[transport] = {sid: h([s.name, s.description, s.author, s.label, list(s.args), list(s.blob_dependencies)]) for sid, s in cat.items()}

    def rule(kind: str, strategy, ips) -> ServerRule:
        ports = {"tcp": ("443",), "quic": ("443", "5000-6000"), "wireguard": ("51820",)}[kind]
        return ServerRule(ResolvedEndpoint(ServerEndpoint(kind, ("vpn.example.com",), ports), tuple(ips)), strategy)

    tcp_cat, udp_cat = strategies.load_strategy_catalog("tcp"), strategies.load_strategy_catalog("udp")
    tcp_ids = list(tcp_cat)[:10] + ["alt9"]
    udp_ids = list(udp_cat)[:6] + ["general_bf_32"]
    commands = {}
    for name in presets.list_presets():
        base, _ = drop_missing_lists(presets.preset_arguments(name), lambda n: (ZAPRET / n).is_file())
        record = {"none": h(build_arguments(base, None))}
        for sid in tcp_ids:
            if sid not in tcp_cat:
                continue
            r = rule("tcp", tcp_cat[sid], ("203.0.113.7", "2001:db8::7"))
            pool = (rule("tcp", tcp_cat[sid], ("203.0.113.8",)), rule("quic", udp_cat[udp_ids[0]], ("203.0.113.9",)))
            record[f"tcp:{sid}"] = h(build_arguments(base, r)); record[f"tcp+pool:{sid}"] = h(build_arguments(base, r, pool))
        for sid in udp_ids:
            if sid not in udp_cat:
                continue
            for kind in ("quic", "wireguard"):
                record[f"{kind}:{sid}"] = h(build_arguments(base, rule(kind, udp_cat[sid], ("198.51.100.4",))))
        record["pass:udp"] = h(build_arguments(base, rule("quic", strategies.pass_strategy("udp"), ("198.51.100.5",))))
        commands[name] = record

    custom = ["--lua-desync=send:repeats=2\n# c\n--payload=tls_client_hello\n--lua-desync=fake:blob=fake_tls_1", "--lua-desync=fake blob=x", "--lua-desync=", "--filter-tcp=1", "# only a comment", "--out-range=-n3\n--lua-desync=pass"]
    customs = []
    for text in custom:
        try:
            customs.append({"text": text, "args": list(strategies.validate_custom_strategy(text))})
        except ValueError as e:
            customs.append({"text": text, "error": str(e)})

    (OUT / "zapret.golden.json").write_text(json.dumps({"endpoints": endpoints, "presets": preset_records, "catalogs": catalogs, "commands": commands, "custom": customs,
                                                        "blob_files_missing": list(blobs.missing_blob_files())}, ensure_ascii=False), encoding="utf-8")
    print(f"endpoints {len(endpoints)}, presets {len(preset_records)}, strategies tcp {len(catalogs['tcp'])} udp {len(catalogs['udp'])}, command sets {sum(len(v) for v in commands.values())}, missing blob files {len(blobs.missing_blob_files())}")

if __name__ == "__main__":
    main()
