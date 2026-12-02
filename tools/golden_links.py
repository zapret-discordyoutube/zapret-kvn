"""Record what the Python importer makes of every link of a corpus (differential oracle for the C# link parser).

The corpus is `links.txt` (one input per line; raw JSON outbounds are one line each) plus vmess:// bodies generated here from field
combinations that real v2rayN exports use (numbers vs strings, tls/none, ws/grpc/xhttp, extra as object or text). The oracle is the
shipped Python parser itself, so this proves PARITY with it, not that a live server accepts the result: that needs real servers.
Run on CT 201:  /opt/venv-kvn-win/bin/python tools/golden_links.py   (reads ~/zapret-kvn/windows, writes next/tests/Kvn.Tests/corpus/links.golden.json)
"""
import base64, json, os, re, sys
from pathlib import Path

ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT))
from xray_fluent.importer.link_parser import parse_single, LinkParseError  # noqa: E402
from xray_fluent.importer.subscription_parser import parse_subscription_payload  # noqa: E402

PATTERN = re.compile(r"(?:vmess|trojan|ss|tuic|hysteria2?|hy2|socks5?|naive\+https)://[^\"' )\\]+")

def corpus_from_python_tests() -> list[str]:
    found = set()
    for path in sorted((ROOT / "tests").glob("*.py")):
        for m in PATTERN.finditer(path.read_text(encoding="utf-8", errors="replace")):
            found.add(m.group(0).rstrip(",.;"))
    return sorted(found)

def b64(obj, urlsafe=False, pad=True) -> str:
    raw = json.dumps(obj).encode()
    text = (base64.urlsafe_b64encode(raw) if urlsafe else base64.b64encode(raw)).decode()
    return text if pad else text.rstrip("=")

def vmess_variants() -> list[str]:
    base = {"v": "2", "ps": "Test %20 vmess", "add": "vm.example.com", "port": "443", "id": "2DD61D93-75D8-4DA4-AC0E-6AECE7EAC365", "aid": "0", "scy": "auto", "net": "tcp", "type": "none", "host": "", "path": "", "tls": ""}
    out = [base, {**base, "port": 8443, "aid": 0, "tls": "tls", "sni": "cdn.example.com", "alpn": "h2,http/1.1", "fp": "chrome"},
           {**base, "net": "ws", "host": "ws.example.com", "path": "/p?ed=2048", "tls": "tls", "allowInsecure": 1},
           {**base, "net": "ws", "tls": "tls", "alpn": "h2,http/1.1", "insecure": "1"},
           {**base, "net": "grpc", "path": "svc", "serviceName": "gsvc", "tls": "tls", "type": "multi"},
           {**base, "net": "xhttp", "type": "stream-up", "path": "/x", "host": "x.example.com", "tls": "tls", "extra": {"xPaddingBytes": "100-1000"}},
           {**base, "net": "splithttp", "type": "bogus", "extra": "{\"noGRPCHeader\":true}", "tls": "tls"},
           {**base, "net": "h2", "host": "a.example.com, b.example.com", "path": "/h", "tls": "tls"},
           {**base, "net": "kcp", "type": "wechat-video"}, {**base, "net": "quic", "type": "none", "path": "k"},
           {**base, "tls": "tls", "pcs": "AA:BB" + "cc" * 31, "vcn": "a.example.com, b.example.com"},
           {**base, "aid": 64}, {**base, "aid": "x"}, {**base, "id": ""}, {**base, "add": ""}, {**base, "port": 0}, {**base, "port": "abc"},
           {**base, "tls": "reality"}, {**base, "ps": ""}, {**base, "scy": "chacha20-poly1305"}]
    links = []
    for i, payload in enumerate(out):
        links.append("vmess://" + b64(payload, urlsafe=bool(i % 2), pad=bool(i % 3)))
    links.append("vmess://!!!not-base64!!!"); links.append("vmess://" + base64.b64encode(b"[1,2]").decode())
    return links

def hand_written() -> list[str]:
    """Edge cases of the grammar (each line has a reason in its comment key; the oracle decides what is right)."""
    ss_cred = base64.urlsafe_b64encode(b"aes-256-gcm:pa:ss").decode().rstrip("=")
    legacy = base64.b64encode(b"chacha20-ietf-poly1305:secret@ss.example.com:8388").decode()
    return [
        f"ss://{ss_cred}@ss.example.com:8388#SS%20one", f"ss://{ss_cred}@ss.example.com:8388/?plugin=v2ray-plugin%3Bhost%3Dx#p",
        f"ss://{legacy}#legacy", f"ss://{legacy}", "ss://method:pass@h.example.com:1234#plain", "ss://:pass@h.example.com:1", "ss://abc@h.example.com", "ss://@",
        "trojan://pw@t.example.com:443?sni=t.example.com&type=ws&path=%2Fws&host=h.example.com#Tr", "trojan://pw@t.example.com?security=reality&pbk=abc&sid=01&fp=chrome",
        "trojan://pw@t.example.com:99999", "trojan://@t.example.com", "trojan://pw@[2001:db8::1]:8443?allowInsecure=1#v6", "trojan://pw@t.example.com?security=weird",
        "trojan://pw@t.example.com?alpn=h2,http/1.1&type=ws", "trojan://pw@t.example.com?pcs=zz",
        "socks://u:p%40x@s.example.com:1081#S", "socks5://s.example.com", "socks://:@s.example.com:9", "socks://",
        "http://u:p@h.example.com:3128#H", "https://h.example.com#HS", "http://h.example.com:0", "http://",
        "hysteria://h.example.com:8443/?auth=secret&upmbps=50&down_mbps=100&peer=cdn.example.com&alpn=h3,h2&obfs=mask#HY1",
        "hysteria://u:p@h.example.com:20000-20100/?up=10%20mbps&down=abc&insecure=1&ca_str=a%0Ab&tfo=1&hop_interval=10s",
        "hysteria://h.example.com:443,5000-5002?mport=6000-6100&up=5", "hysteria://h.example.com:1-2-3",
        "tuic://2DD61D93-75D8-4DA4-AC0E-6AECE7EAC365:pw@h.example.com:443?congestion_control=cubic&udp_over_stream=1&udp_relay_mode=quic&alpn=h3&disable_sni=1&heartbeat=5s&tfo=1#T",
        "tuic://h.example.com:443", "tuic://u@h.example.com:abc",
        "naive+https://client.id-1:" + "A" * 22 + "@naive.example.com:8443?insecure-concurrency=4#Naive%20one", "naive+https://c:" + "B" * 30 + "@naive.example.com#n",
        "naive+https://c:short@naive.example.com#n", "naive+https://c:" + "B" * 30 + "@1.2.3.4#n", "naive+https://c:" + "B" * 30 + "@Naive.Example.com#n",
        "naive+https://c:" + "B" * 30 + "@naive.example.com?x=1#n", "naive+https://c:" + "B" * 30 + "@naive.example.com?insecure-concurrency=100#n",
        "naive+https://c:" + "B" * 30 + "@naive.example.com/path#n", "naive+https://c:" + "B" * 30 + "@naive.example.com", "naive+https://c:" + "B" * 30 + "@naive.example.com :9#n",
        json.dumps({"protocol": "vmess", "settings": {"vnext": [{"address": "j.example.com", "port": 10086, "users": [{"id": "x"}]}]}}),
        # Xray-style JSON outbounds of sing-box-owned protocols with TLS: the only way TLS settings reach the sing-box conversion
        json.dumps({"protocol": "socks", "settings": {"servers": [{"address": "s.example.com", "port": 1080, "users": [{"user": "u", "pass": "p"}]}]}, "streamSettings": {"network": "tcp", "security": "tls", "tlsSettings": {"serverName": "s.example.com", "alpn": ["h2", "http/1.1"], "fingerprint": "firefox", "allowInsecure": True}}}),
        json.dumps({"protocol": "http", "settings": {"servers": [{"address": "h.example.com", "port": 8443}]}, "streamSettings": {"network": "tcp", "security": "tls", "tlsSettings": {"pinnedPeerCertSha256": "ab" * 32}}}),
        json.dumps({"protocol": "shadowsocks", "settings": {"servers": [{"address": "x.example.com", "port": 443, "method": "aes-256-gcm", "password": "pw"}]}, "streamSettings": {"network": "tcp", "security": "reality", "realitySettings": {"serverName": "r.example.com", "publicKey": "PUB", "shortId": "01", "fingerprint": ""}}}),
        json.dumps({"protocol": "socks", "settings": {"servers": [{"address": "q.example.com", "port": 1}]}, "streamSettings": {"network": "kcp", "security": "tls", "tlsSettings": {}}}),
        json.dumps({"type": "anytls", "tag": "saved", "server": "example.com", "server_port": 443, "password": "secret", "tls": {"enabled": True}}),
        json.dumps({"outbounds": [{"type": "direct", "tag": "direct"}, {"type": "hysteria2", "tag": "proxy", "server": "h.example.com", "server_ports": ["5000:6000"], "password": "x"}]}),
        json.dumps({"endpoints": [{"type": "wireguard", "tag": "w", "peers": [{"address": "w.example.com", "port": 51820}], "amnezia": {"jc": 3}}]}),
        json.dumps({"outbounds": []}), json.dumps({"nothing": 1}), "{not json", "ftp://x", "", "vless://", "vless://u@h:0",
    ]

def record(text: str) -> dict:
    try:
        n = parse_single(text)
    except LinkParseError as e:
        return {"input": text, "ok": False, "error": "link", "message": str(e)}
    except Exception as e:  # noqa: BLE001 - any other failure is also "not imported"
        return {"input": text, "ok": False, "error": "other", "message": type(e).__name__}
    return {"input": text, "ok": True, "scheme": n.scheme, "name": n.name, "server": n.server, "port": n.port, "outbound": n.outbound, "group": "" if getattr(n, "group", "Default") in ("", "Default") else n.group}

def bodies(results: list[dict]) -> list[tuple[str, bytes]]:
    """Subscription bodies built from the oracle's own outputs: URI lists (plain and base64), Xray / sing-box JSON documents, stubs, duplicates."""
    good = [r for r in results if r["ok"]]
    pick = lambda scheme, n=3: [r for r in good if r["scheme"] == scheme][:n]
    out: list[tuple[str, bytes]] = []
    uris = [r["input"] for r in good if r["scheme"] in {"vmess", "trojan", "ss", "tuic", "hysteria", "socks", "http", "naive", "hysteria2", "vless"}][:60]
    text = "\n".join(["# a comment", ""] + uris + ["", "// another", "ftp://nope", uris[0]])
    out.append(("uri-list", text.encode())); out.append(("uri-list-base64", base64.b64encode(text.encode()))); out.append(("uri-list-crlf-bom", b"\xef\xbb\xbf" + text.replace("\n", "\r\n").encode()))
    xray = []
    for r in pick("vmess", 4) + pick("trojan", 4) + pick("ss", 2) + pick("socks", 2) + pick("http", 2) + pick("vless", 1):
        ob = json.loads(json.dumps(r["outbound"])); ob["tag"] = "tag-" + r["scheme"] + str(len(xray)); xray.append(ob)
    xray += [{"protocol": "freedom", "tag": "direct"}, {"protocol": "blackhole", "tag": "block"}, {"protocol": "vmess", "tag": "broken", "settings": {}},
             {"protocol": "vless", "tag": "dep", "proxySettings": {"tag": "other"}, "settings": {"vnext": [{"address": "a.example.com", "port": 443, "users": [{"id": "x"}]}]}},
             {"protocol": "mystery", "tag": "m"}, {"tag": "none"}, {"protocol": "hysteria", "tag": "h2", "settings": {"address": "h.example.com", "port": 443, "version": 2}},
             {"protocol": "wireguard", "tag": "wg", "settings": {"secretKey": "k", "peers": [{"publicKey": "p", "endpoint": "w.example.com:51820"}]}}]
    out.append(("xray-array", json.dumps(xray).encode())); out.append(("xray-outbounds-doc", json.dumps({"outbounds": xray}).encode()))
    native = [dict(r["outbound"], tag="n-" + r["scheme"] + str(i)) for i, r in enumerate(pick("tuic", 2) + pick("hysteria", 2) + pick("hysteria2", 3) + pick("anytls", 1))]
    native += [{"type": "direct", "tag": "direct"}, {"type": "selector", "tag": "sel", "outbounds": []}, {"type": "vless", "tag": "v", "server": "v.example.com", "server_port": 443},
               {"type": "shadowsocks", "tag": "ss1", "server": "s.example.com", "server_port": 1, "method": "aes-128-gcm", "password": "p"}, {"type": "shadowsocks", "tag": "ss2", "server": "s.example.com", "server_port": 1},
               {"type": "tuic", "tag": "t", "server": "t.example.com", "server_port": 1, "uuid": "u", "detour": "x"}, {"type": "trojan", "tag": "tr", "server": "x.example.com", "server_port": 443}]
    out.append(("singbox-doc", json.dumps({"outbounds": native}).encode())); out.append(("singbox-with-endpoints", json.dumps({"outbounds": native[:2], "endpoints": [{"type": "wireguard", "tag": "w", "private_key": "x", "peers": [{"address": "w.example.com", "port": 1}]}]}).encode()))
    out.append(("json-list-of-docs", json.dumps([{"outbounds": native[:2]}, {"outbounds": xray[:2]}, 5, "x"]).encode())); out.append(("json-scalar-root", b"[1, 2]"))
    stub = "\n".join(f"vless://00000000-0000-0000-0000-000000000000@0.0.0.0:1?security=none#{t}" for t in ("Subscription%20revoked", "Contact%20support"))
    out.append(("stub-0.0.0.0", stub.encode())); out.append(("stub-without-names", b"vless://00000000-0000-0000-0000-000000000000@0.0.0.0:1?security=none#"))
    out.append(("duplicates", (uris[0] + "\n" + uris[0] + "\n" + uris[1] + "\n").encode())); out.append(("nothing-valid", b"ftp://x\nsome text\n")); out.append(("empty", b"")); out.append(("not-utf8", b"\xff\xfe\xfa"))
    out.append(("tls-insecure-without-pin", b"vless://u@h.example.com:443?security=tls&allowInsecure=1#x\ntrojan://p@h.example.com:443?security=tls&allowInsecure=1#y\nvless://u@h.example.com:443?security=reality#norealitykey\n"))
    out.append(("vmess-alter-id", ("vmess://" + b64({"add": "a.example.com", "port": 1, "id": "i", "aid": 4, "ps": "old"})).encode()))
    return out

def body_record(label: str, body: bytes) -> dict:
    rec = {"label": label, "body_b64": base64.b64encode(body).decode()}
    try:
        parsed = parse_subscription_payload(body)
    except Exception as e:  # noqa: BLE001
        rec.update(ok=False, error=str(e)); return rec
    rec.update(ok=True, warnings=parsed.warnings, skipped=parsed.skipped,
               nodes=[{"scheme": n.scheme, "name": n.name, "server": n.server, "port": n.port, "link": n.link, "outbound": n.outbound, "group": "" if n.group in ("", "Default") else n.group} for n in parsed.nodes])
    return rec

def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    seen, inputs = set(), []
    for text in corpus_from_python_tests() + vmess_variants() + hand_written():
        if text not in seen:
            seen.add(text); inputs.append(text)
    results = [record(t) for t in inputs]
    (OUT / "links.golden.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")
    recs = [body_record(label, body) for label, body in bodies(results)]
    (OUT / "bodies.golden.json").write_text(json.dumps(recs, ensure_ascii=False, indent=1), encoding="utf-8")
    print("bodies:", {r["label"]: (len(r["nodes"]) if r["ok"] else "ERR") for r in recs})
    ok = sum(r["ok"] for r in results)
    by = {}
    for r in results:
        by[r.get("scheme", "error")] = by.get(r.get("scheme", "error"), 0) + 1
    print(f"links: {len(results)} (imported {ok}, rejected {len(results)-ok}); by scheme: {by}")

if __name__ == "__main__":
    main()
