"""Record what the Python masking package makes of the shipped presets, a set of settings documents and a set of server outbounds (differential oracle for Kvn.Masking).

Nodes: one outbound per distinct server SHAPE from the link corpus (links.golden.json, made by the Python importer), plus VLESS links with documentation hosts for the Xray shapes the corpus lacks
(Reality + Vision, XHTTP, gRPC, WebSocket, mKCP: real VLESS keys are secrets and never enter a fixture) and a few raw outbounds for the shape branches no importer produces.
Documents: every preset alone, all sections at once, master switch off, per-server overrides, documents with validation errors and malformed documents.
What is recorded: shapes, the masked copy and notes per (document, node), codec round trips, validation messages, the choices of the page, the tester's verdicts on hand-made transfer samples.
This proves PARITY with the Python implementation, not that a live server accepts the result: the owner-facing proof is the core's own acceptance of the masked config (real core test).
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_masking.py   (after tools/golden_links.py)
"""
import json, os, sys
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT))
from xray_fluent.importer.link_parser import parse_single                                     # noqa: E402
from xray_fluent.masking import codec, choices, presets, tester, wireguard, xray as xray_rules, singbox as singbox_rules  # noqa: E402
from xray_fluent.masking.apply import apply_server, shape_of, log_line                        # noqa: E402
from xray_fluent.masking.merge import effective                                               # noqa: E402
from xray_fluent.masking.model import OFF, INHERIT, Masking, MaskingOverride, MaskingSettings, OverrideKind, Core  # noqa: E402

UUID = "2DD61D93-75D8-4DA4-AC0E-6AECE7EAC365"
PBK = "Q0ZTU0dNb2NrUHVibGljS2V5Rm9yVGVzdHNPbmx5MDAwMDA"
def vless_links() -> list[str]:
    q = lambda **kw: "&".join(f"{k}={v}" for k, v in kw.items())
    base = f"vless://{UUID}@vl.example.com:443?"
    return [
        base + q(type="tcp", security="reality", flow="xtls-rprx-vision", sni="www.example.com", fp="chrome", pbk=PBK, sid="ab12") + "#reality-vision",
        base + q(type="tcp", security="tls", sni="vl.example.com") + "#tcp-tls",
        base + q(type="tcp", security="none") + "#tcp-plain",
        base + q(type="xhttp", security="reality", sni="www.example.com", fp="chrome", pbk=PBK, sid="ab12", path="%2Fx", mode="auto") + "#xhttp-reality",
        base + q(type="xhttp", security="tls", sni="vl.example.com", path="%2Fx", extra="%7B%22xPaddingBytes%22%3A%22100-1000%22%7D") + "#xhttp-extra",
        base + q(type="splithttp", security="tls", sni="vl.example.com", path="%2Fs") + "#splithttp",
        base + q(type="grpc", security="tls", sni="vl.example.com", serviceName="svc") + "#grpc",
        base + q(type="ws", security="tls", sni="vl.example.com", path="%2Fw", host="vl.example.com") + "#ws",
        base + q(type="kcp", security="none", headerType="none", seed="abc") + "#kcp",
        base + q(type="httpupgrade", security="tls", sni="vl.example.com", path="%2Fh") + "#httpupgrade",
    ]

RAW = {
    "raw-vless-uri": {"protocol": "vless", "uri": f"vless://{UUID}@h.example.com:443?type=xhttp&security=reality&flow=xtls-rprx-vision-udp443"},
    "raw-vless-singbox": {"type": "vless", "server": "s.example.com", "server_port": 443, "flow": "xtls-rprx-vision", "transport": {"type": "grpc"}, "tls": {"enabled": True, "reality": {"enabled": True}}},
    "raw-vless-singbox-plain": {"type": "vless", "server": "s.example.com", "server_port": 443},
    "raw-anytls-tls": {"type": "anytls", "server": "a.example.com", "server_port": 443, "password": "p", "tls": {"enabled": True, "server_name": "a.example.com", "fragment": False, "fragment_fallback_delay": "9ms"}},
    "raw-anytls-reality": {"type": "anytls", "server": "a.example.com", "server_port": 443, "tls": {"enabled": True, "reality": {"enabled": True}}},
    "raw-anytls-notls": {"type": "anytls", "server": "a.example.com", "server_port": 443, "tls": {"enabled": False}},
    "raw-shadowtls": {"type": "shadowtls", "server": "a.example.com", "server_port": 443, "tls": {"enabled": True, "server_name": "a.example.com"}},
    "raw-http-tls": {"type": "http", "server": "a.example.com", "server_port": 443, "tls": {"enabled": True}},
    "raw-ss": {"type": "shadowsocks", "server": "a.example.com", "server_port": 8388, "method": "aes-128-gcm", "password": "p"},
    "raw-wg-plain": {"type": "wireguard", "tag": "wg", "address": ["10.0.0.2/32"], "peers": [{"address": "w.example.com", "port": 51820}]},
    "raw-wg-amnezia": {"type": "wireguard", "tag": "wg", "address": ["10.0.0.2/32"], "peers": [{"address": "w.example.com", "port": 51820}], "amnezia": {"jc": 5, "jmin": 1, "jmax": 2, "s1": 10, "h1": 123}},
    "raw-awg": {"type": "awg", "tag": "awg", "amnezia": {"s1": 10}},
    "raw-selector": {"type": "selector", "tag": "sel", "outbounds": []},
    "raw-empty": {},
    "raw-vmess-singbox": {"type": "vmess", "server": "v.example.com", "server_port": 443, "tls": {"enabled": True}},
}

def nodes() -> list[tuple[str, dict]]:
    golden = json.loads((OUT / "links.golden.json").read_text(encoding="utf-8"))
    chosen, seen = [], set()
    def take(label, outbound):
        shape = shape_of(outbound)
        key = None if shape is None else (shape.core.value, shape.protocol, shape.network, shape.security, shape.flow, bool(outbound.get("amnezia")), bool((outbound.get("tls") or {}).get("enabled")) if isinstance(outbound.get("tls"), dict) else None)
        if key in seen and not label.startswith("raw-"):
            return
        seen.add(key); chosen.append((label, outbound))
    for index, rec in enumerate(golden):
        if rec["ok"]:
            take(f"{rec['scheme']}-{index}", rec["outbound"])
    for link in vless_links():
        node = parse_single(link); take("vless-" + node.name, node.outbound)
    for label, outbound in RAW.items():
        take(label, outbound)
    return chosen

def doc(enabled=True, global_masking=None, overrides=None, **extra) -> dict:
    return {"schema": 1, "enabled": enabled, "global": global_masking or {}, "overrides": overrides or {}, **extra}

def documents(count: int) -> list[tuple[str, str]]:
    all_presets = presets.all_presets()
    docs: list[tuple[str, str]] = [("empty", ""), ("garbage", "{not json"), ("list", "[1,2]"), ("off", json.dumps(doc(False, codec.encode_masking(all_presets[0].masking))))]
    for p in all_presets:
        docs.append((f"preset-{p.id}", json.dumps(doc(True, codec.encode_masking(p.masking)))))
    everything = Masking(
        wireguard=presets.wireguard_dns().masking.wireguard, xray=presets.XRAY_MUX.masking.xray.__class__(
            mux=presets.XRAY_MUX.masking.xray.mux, xmux=presets.XMUX_ROTATE.masking.xray.xmux, fragment=presets.XRAY_FRAGMENT.masking.xray.fragment, desync=presets.DESYNC_FAKE.masking.xray.desync),
        singbox=presets.SINGBOX_FRAGMENT.masking.singbox)
    docs.append(("everything", json.dumps(doc(True, codec.encode_masking(everything)))))
    docs.append(("everything-future-key", json.dumps(doc(True, codec.encode_masking(everything), futureKey={"a": [1, 2]}))))
    ov = {f"n{i}": ("off" if i % 3 == 0 else {"custom": codec.encode_masking(all_presets[i % len(all_presets)].masking)}) for i in range(count)}
    docs.append(("overrides-mixed-global-on", json.dumps(doc(True, codec.encode_masking(everything), ov))))
    docs.append(("overrides-mixed-global-off-switch-on", json.dumps(doc(True, {}, ov))))
    docs.append(("overrides-inherit-and-bad", json.dumps(doc(True, codec.encode_masking(everything), {"n0": "inherit", "n1": 5, "n2": {"custom": 7}, "n3": "weird"}))))
    # sections with validation errors: each must be dropped with a note
    bad = {
        "wg-junk-partial": {"wireguard": {"enabled": True, "jc": 3}},
        "wg-jc-big": {"wireguard": {"jc": 500, "jmin": 1, "jmax": 2}},
        "wg-jmin-gt-jmax": {"wireguard": {"jc": 1, "jmin": 50, "jmax": 10}},
        "wg-jmax-zero": {"wireguard": {"jc": 2, "jmin": 0, "jmax": 0}},
        "wg-bad-chains": {"wireguard": {"i1": "<c>", "i2": "<b 0xZZ>", "i3": "junk", "i4": "<r 5000>", "i5": "<t 1>"}},
        "wg-ok-chains": {"wireguard": {"i1": "<b 0x0100><r 16><t><rc 4><rd 4>", "i2": "  <r 10>  "}},
        "mux-zero": {"xray": {"mux": {"concurrency": 0}}},
        "mux-low-warn": {"xray": {"mux": {"concurrency": 4}}},
        "mux-bad-udp443": {"xray": {"mux": {"xudpProxyUDP443": "weird"}}},
        "mux-xudp-range": {"xray": {"mux": {"xudpConcurrency": -5}}},
        "xmux-both": {"xray": {"xmux": {"maxConnections": "2", "maxConcurrency": "16-32"}}},
        "xmux-keepalive-negative": {"xray": {"xmux": {"hKeepAlivePeriod": -1}}},
        "xmux-ints-and-text": {"xray": {"xmux": {"maxConcurrency": 8, "cMaxReuseTimes": "4-2", "hMaxRequestTimes": "x", "hKeepAlivePeriod": 30}}},
        "fragment-packets-zero": {"xray": {"fragment": {"packets": "0"}}},
        "fragment-packets-range": {"xray": {"fragment": {"packets": "1-3", "length": "50-60", "delay": "5", "maxSplit": "2-4"}}},
        "fragment-length-zero": {"xray": {"fragment": {"length": "0-10"}}},
        "desync-bad-sni": {"xray": {"desync": {"method": "fake", "fakeSni": "not a host"}}},
        "desync-oob": {"xray": {"desync": {"method": "oob"}}},
        "desync-split-number": {"xray": {"desync": {"method": "split", "splitAt": "120"}}},
        "desync-split-bad": {"xray": {"desync": {"method": "split", "splitAt": "5000"}}},
        "desync-ttl": {"xray": {"desync": {"method": "fake", "fakeTtl": 99}}},
        "desync-unknown": {"xray": {"desync": {"method": "teleport"}}},
        "xray-disabled": {"xray": {"enabled": False, "mux": {}}},
        "singbox-delay-zero": {"singbox": {"fallbackDelayMs": 0}},
        "singbox-delay": {"singbox": {"recordFragment": True, "fallbackDelayMs": 250}},
        "singbox-nothing": {"singbox": {"fragment": False}},
        "float-and-bool-ints": {"wireguard": {"jc": 3.0, "jmin": True, "jmax": 30}, "xray": {"mux": {"concurrency": 200.5}}},
        "huge-int": {"wireguard": {"jc": 99999999999, "jmin": 1, "jmax": 2}},
    }
    for name, masking in bad.items():
        docs.append((name, json.dumps(doc(True, masking))))
    return docs

def problems(items) -> list:
    return [[p.field, p.message, p.error] for p in items]

def span_str(value):
    return None if value is None else str(value)

def main() -> None:
    node_list = nodes()
    docs = documents(len(node_list))
    rec = {"nodes": [], "docs": [{"label": l, "text": t} for l, t in docs], "apply": [], "codec": [], "validate": [], "choices": [], "log": [], "chains": [], "tester": {}}
    for label, outbound in node_list:
        shape = shape_of(outbound)
        rec["nodes"].append({"label": label, "outbound": outbound, "shape": None if shape is None else {"core": shape.core.value, "protocol": shape.protocol, "network": shape.network, "security": shape.security, "flow": shape.flow}})
    for doc_index, (label, text) in enumerate(docs):
        settings = codec.decode_text(text)
        results = []
        for node_index, (_, outbound) in enumerate(node_list):
            masked, notes = apply_server(outbound, settings, f"n{node_index}")
            results.append({"notes": notes, "same": masked is outbound, "outbound": None if masked is outbound else masked})
        rec["apply"].append(results)
        # codec: the round trip, with and without a previous document that carries a future key
        rec["codec"].append({"plain": codec.encode_text(settings), "carry": codec.encode_text(settings, '{"schema":1,"futureKey":{"a":[1,2]},"enabled":true}'), "carry_bad": codec.encode_text(settings, "[nope")})
        parts = []
        for section_name, masking in [("global", settings.global_masking)] + [(f"ov:{k}", v.masking) for k, v in sorted(settings.overrides.items()) if v.kind is OverrideKind.CUSTOM]:
            entry = {"section": section_name}
            if masking.wireguard is not None: entry["wireguard"] = problems(wireguard.validate(masking.wireguard))
            if masking.xray is not None: entry["xray"] = problems(xray_rules.validate(masking.xray))
            if masking.singbox is not None: entry["singbox"] = problems(singbox_rules.validate(masking.singbox))
            parts.append(entry)
        rec["validate"].append(parts)
        g = settings.global_masking
        rec["choices"].append({"wg": choices.wireguard_choice(g), "xmux": choices.xmux_choice(g), "desync": choices.desync_choice(g), "mux": choices.mux_on(g), "xfrag": choices.xray_fragment_on(g), "sfrag": choices.singbox_fragment_on(g),
                               "labels": {k: choices.override_label(v) for k, v in sorted(settings.overrides.items())}})
    # compose_global over a grid
    compose = []
    bases = [Masking()] + [p.masking for p in presets.all_presets()]
    for bi, base in enumerate(bases):
        for wg in ("off", "custom", "wg-dns", "wg-junk-only"):
            for xmux in ("off", "custom", "xmux-rotate"):
                for desync in ("off", "custom", "desync-disorder"):
                    for mux, xf, sf in ((False, False, False), (True, True, True), (True, False, True)):
                        compose.append({"base": bi, "args": [wg, mux, xmux, xf, sf, desync], "result": codec.encode_masking(choices.compose_global(base, wireguard=wg, mux=mux, xmux=xmux, xray_fragment=xf, singbox_fragment=sf, desync=desync))})
    rec["compose"] = compose
    rec["server_choices"] = {p: choices.server_choices(p) for p in ("vless", "vmess", "trojan", "wireguard", "awg", "hysteria2", "hy2", "anytls", "http", "shadowsocks", "naive")}
    rec["with_override"] = [{"choice": c, "result": codec.encode(choices.with_override(MaskingSettings(True), {"a", "b"}, c))} for c in ("inherit", "off", "wg-dns", "xmux-few", "desync-fake", "singbox-fragment")]
    # presets and chains
    rec["presets"] = [{"id": p.id, "group": int(p.group), "title": p.title, "note": p.note, "masking": codec.encode_masking(p.masking)} for p in presets.all_presets()]
    rec["desync_ttl_presets"] = [{"id": p.id, "title": p.title, "masking": codec.encode_masking(p.masking)} for p in (presets.desync_fake(3), presets.desync_fake(8))]
    rec["dns_chains"] = {d: presets.dns_chain(d) if hasattr(presets, "dns_chain") else wireguard.dns_chain(d) for d in list(wireguard.DNS_DOMAINS) + ["a.b", "bad_label.ru", "x", "UPPER.Example.COM.", "-a.ru", "ok-1.example.org.."]}
    for chain in ["", "   ", "<b 0x0100>", "<b 0100>", "<b 0x010>", "<b>", "<r 0>", "<r 1400>", "<r 1401>", "<r>", "<t>", "<t 1>", "<c>", "<x 1>", "<b 0x01 0x02>", "<r 2><b 0x0100>", "abc", "<b 0x" + "00" * 700 + ">", "<b 0x" + "00" * 701 + ">", "<r 700><r 700><t>", "<r 5", "< b 0x01>", "<b 0X01>", "<rc 10><rd 10>", "<r ١٢>"]:
        size, reason = wireguard.validate_chain(chain)
        rec["chains"].append({"chain": chain, "size": size, "reason": reason})
    # logs
    for enabled, changed, notes in [(False, 0, []), (False, 2, ["a"]), (True, 0, []), (True, 3, ["x", "y", "x", "x"]), (True, 1, ["only"])]:
        rec["log"].append({"enabled": enabled, "changed": changed, "notes": notes, "line": log_line(enabled, changed, notes)})
    # tester: candidates per shape, verdicts of hand-made transfer samples (parity of the logic; real captures are not available)
    T = tester.Transfer; E = tester.End
    def ramp(total, step_ms, stall_at=None, stall_ms=0):
        samples, at, got = [(0, 0)], 0, 0
        while got < total:
            at += step_ms; got = min(total, got + 16 * 1024); samples.append((at, got))
            if stall_at is not None and got >= stall_at:
                at += stall_ms; samples.append((at, got)); stall_at = None
        return tuple(samples)
    frozen_a = T(ramp(40 * 1024, 100) + ((9000, 40 * 1024),), E.TIMEOUT, 256 * 1024)
    frozen_b = T(((0, 0), (100, 36 * 1024), (9500, 36 * 1024)), E.TIMEOUT, 256 * 1024)
    far_apart = T(((0, 0), (100, 200 * 1024), (9500, 200 * 1024)), E.TIMEOUT, 256 * 1024)
    ok = T(ramp(256 * 1024, 120), E.COMPLETED, 256 * 1024)
    slow = T(ramp(256 * 1024, 700), E.COMPLETED, 256 * 1024)
    reset = T(((0, 0), (100, 10 * 1024), (400, 10 * 1024)), E.RESET, 256 * 1024)
    small = T(ramp(20 * 1024, 50), E.COMPLETED, 20 * 1024)
    empty = T((), E.ERROR, None)
    scenarios = {"frozen-twice": ([frozen_a, frozen_b], 256 * 1024), "frozen-no-control": ([frozen_a, frozen_b], 10 * 1024), "different-offsets": ([frozen_a, far_apart], 256 * 1024), "ok": ([ok, ok], 256 * 1024), "slow-and-ok": ([slow, ok], 256 * 1024),
                 "reset": ([reset, reset], 256 * 1024), "small": ([small, small], 20 * 1024), "none": ([], 0), "empty-samples": ([empty, empty], 0), "stall-but-completed": ([T(ramp(256 * 1024, 100, 64 * 1024, 9000), E.COMPLETED, 256 * 1024)], 256 * 1024)}
    verdicts = {}
    for name, (transfers, control) in scenarios.items():
        v = tester.verdict(transfers, control)
        verdicts[name] = {"samples": [[list(t.samples), t.end.value, t.target_bytes] for t in transfers], "control": control, "kind": v.kind, "bps": v.bytes_per_second, "offset": v.offset_bytes, "reason": v.reason, "text": tester.reason(v)}
    rec["tester"]["verdicts"] = verdicts
    longest = {name: (lambda s: None if s is None else list(s))(tester.longest_stall(t)) for name, t in {"a": frozen_a, "b": frozen_b, "ok": ok, "empty": empty}.items()}
    rec["tester"]["longest_stall"] = longest
    rec["tester"]["same_offset"] = [[a, b, tester.same_offset(a, b)] for a, b in ((0, 0), (1000, 5000), (1000, 5200), (100000, 124000), (100000, 126000), (5000, 1000))]
    cands = {}
    for node_index, (label, outbound) in enumerate(node_list):
        shape = shape_of(outbound)
        if shape is None:
            continue
        cands[label] = {"plain": [[c.id, c.title, c.override.kind.value] for c in tester.candidates(shape)],
                        "current_custom": [[c.id, c.title] for c in tester.candidates(shape, Masking(xray=presets.XRAY_MUX.masking.xray.__class__(mux=presets.XRAY_MUX.masking.xray.mux.__class__(concurrency=64)), wireguard=presets.WIREGUARD_JUNK_ONLY.masking.wireguard))],
                        "current_preset": [[c.id, c.title] for c in tester.candidates(shape, presets.XMUX_ROTATE.masking)]}
    rec["tester"]["candidates"] = cands
    cand = tester.candidates(shape_of(RAW["raw-anytls-tls"]))
    results = [(c, tester.verdict([ok, ok], 256 * 1024) if i % 2 == 0 else tester.verdict([frozen_a, frozen_b], 256 * 1024), 100 + i) for i, c in enumerate(cand)]
    rec["tester"]["rank"] = [[r.candidate.id, r.verdict.kind, r.reason, r.first_byte_ms] for r in tester.rank(results)]
    ms = [tester.Measurement(cand[0], (ok, ok), 80), tester.Measurement(cand[1], (frozen_a, frozen_b), 90), tester.Measurement(cand[0], (), None, False)]
    rec["tester"]["judge"] = [[r.candidate.id, r.verdict.kind, r.reason, r.first_byte_ms] for r in tester.judge(ms)]
    trial = MaskingSettings(False).with_trial("k", presets.XRAY_MUX.masking and MaskingOverride(OverrideKind.CUSTOM, presets.XRAY_MUX.masking))
    on = MaskingSettings(True, presets.XRAY_FRAGMENT.masking, {"k": OFF, "z": OFF}).with_trial("k", INHERIT)
    rec["trial"] = {"off_switch": codec.encode(trial), "on_switch": codec.encode(on)}
    # «Свои значения»: parse_custom needs Qt to import, so its two pure functions are executed from the source text
    import ast, re as _re, json as _json
    src = (ROOT / "xray_fluent" / "ui" / "masking_dialog.py").read_text(encoding="utf-8")
    tree = ast.parse(src); wanted = [n for n in tree.body if isinstance(n, ast.FunctionDef) and n.name in ("masking_problems", "parse_custom")]
    ns = {"json": _json, "codec": codec, "wireguard": wireguard, "xray": xray_rules, "singbox": singbox_rules, "errors": __import__("xray_fluent.masking.model", fromlist=["errors"]).errors, "Masking": Masking}
    exec(compile(ast.Module(body=wanted, type_ignores=[]), "masking_dialog", "exec"), ns)
    customs = []
    for text in ["{}", json.dumps(codec.encode_masking(presets.wireguard_dns().masking)), json.dumps(codec.encode_masking(presets.XMUX_ROTATE.masking)), '{"foo": 1, "bar": 2}', "[1]", "5", '{"wireguard": {"jc": 3}}', '{"xray": {"mux": {"concurrency": 0}}}',
                 '{"xray": {"xmux": {"maxConnections": "2", "maxConcurrency": "4"}}, "singbox": {"fallbackDelayMs": 0}}', '{"singbox": {"fragment": false}}', "{not json"]:
        parsed, found = ns["parse_custom"](text)
        customs.append({"text": text, "masking": None if parsed is None else codec.encode_masking(parsed), "problems": [] if text == "{not json" else found, "is_json_error": text == "{not json"})
    rec["custom"] = customs
    (OUT / "masking.golden.json").write_text(json.dumps(rec, ensure_ascii=False), encoding="utf-8")
    changed = sum(1 for results in rec["apply"] for r in results if not r["same"])
    print("nodes", len(node_list), "docs", len(docs), "apply cells", sum(len(r) for r in rec["apply"]), "changed", changed, "bytes", (OUT / "masking.golden.json").stat().st_size)

main()
