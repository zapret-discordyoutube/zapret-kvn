"""Golden for the C# sharing code: the real Python `zapret_update.share_*` modules answer the same questions (addresses, replies, packets, NAT-PMP/PCP)."""
import base64, ipaddress, json, os, random, struct, sys
sys.path.insert(0, os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
from zapret_update import share_serve, share_peers, share_manifest, share_discover, share_portmap, share_natpmp, share_activity_view as view, share_service
from zapret_update.share_activity import Event

rng = random.Random(7)
addresses = ["10.0.0.1", "10.255.255.255", "172.15.255.255", "172.16.0.1", "172.31.255.255", "172.32.0.1", "192.168.1.1", "192.167.1.1", "169.254.1.1", "127.0.0.1", "0.0.0.0", "255.255.255.255", "100.64.0.1", "100.127.255.255", "100.128.0.1",
             "8.8.8.8", "1.1.1.1", "192.0.2.5", "198.18.0.1", "198.19.255.255", "198.51.100.1", "203.0.113.9", "240.0.0.1", "224.0.0.1", "192.0.0.9", "192.0.0.10", "192.0.0.1", "192.0.0.170", "192.0.0.171", "::1", "::", "fe80::1", "fe80::1%eth0", "fc00::1", "fd12:3456::1",
             "2001:db8::1", "2001::1", "2001:1::1", "2001:1::2", "2001:3::1", "2001:4:112::1", "2001:20::1", "2001:30::1", "2001:200::1", "2002::1", "2606:4700::1111", "2a00:1450:4001::1", "::ffff:10.0.0.1", "::ffff:8.8.8.8", "::ffff:127.0.0.1", "64:ff9b::1", "64:ff9b:1::1", "100::1",
             "", " ", "1", "1.2.3", "1.2.3.4.5", "01.2.3.4", "1.2.3.04", "256.1.1.1", "1.2.3.-4", "1.2.3.4 ", " 1.2.3.4", "+1.2.3.4", "١.٢.٣.٤", "0x7f.0.0.1", "localhost", "[::1]", "::1/128", "10.0.0.1/8", "g::1", "1:2:3:4:5:6:7:8:9", "1::2::3", "1.2.3.4%x", "12.34.56.78"]
addresses += [str(ipaddress.IPv4Address(rng.getrandbits(32))) for _ in range(120)] + [str(ipaddress.IPv6Address(rng.getrandbits(128))) for _ in range(40)]
def lan(a, lo): return share_serve.is_lan_address(a, allow_loopback=lo)
def clean(h, p, local): return share_peers.clean_peer(h, p, allow_local=local)
def kind(a):
    return [share_portmap.address_kind(a), share_portmap.is_global_address(a)]
addr_cases = [{"a": a, "lan": lan(a, False), "lan_loop": lan(a, True), "clean": clean(a, 4000, False), "clean_local": clean(a, 4000, True), "kind": kind(a)} for a in addresses]
ports = [0, 1023, 1024, 4000, 65535, 65536, -1, True, 1.5, "4000", None]
port_cases = [{"p": p, "clean": clean("8.8.8.8", p, False)} for p in ports]
raw_a, raw_b = b"manifest-bytes\x00\xff" * 5, b"sig" * 20
reply = share_manifest.encode_manifest_reply(raw_a, raw_b).decode()
decode_inputs = [reply, json.dumps({"manifest": "!!!", "signature": "AAAA"}), json.dumps({"manifest": base64.b64encode(b"x").decode()}), "not json", json.dumps({"manifest": "", "signature": "AAAA"}), json.dumps({"manifest": base64.b64encode(b"x").decode(), "signature": base64.b64encode(b"s" * 2000).decode()}), json.dumps({"manifest": "YQ", "signature": "YQ=="}), json.dumps([1]), json.dumps({"manifest": 5, "signature": "AAAA"})]
decodes = []
for text in decode_inputs:
    r = share_manifest.decode_manifest_reply(text.encode())
    decodes.append({"in": text, "out": None if r is None else [base64.b64encode(r[0]).decode(), base64.b64encode(r[1]).decode()]})
peer_lists = [[("8.8.8.8", 4000), ("1.1.1.1", 65535)], [("8.8.8.8", 4000)] * 3, []]
peer_encode = [{"peers": p, "product": pr, "version": v, "text": share_peers.encode_peer_list(p, product=pr, version=v).decode()} for p, pr, v in [(peer_lists[0], "zapret-kvn", "0.8.1"), (peer_lists[1], "", ""), (peer_lists[2], "x", "")]]
peer_replies = [json.dumps({"peers": [["8.8.8.8", 4000], ["8.8.8.8", 4000], ["10.0.0.1", 4000], ["1.1.1.1", 80], ["1.1.1.1", True], [5, 5], "x", ["9.9.9.9", 5000, 1]], "product": "p" * 100, "version": 5}),
                json.dumps({"peers": "x"}), json.dumps([1]), "garbage", json.dumps({"peers": [["2606:4700::1111", 4443]], "product": "zapret-kvn", "version": "1.2.3"}), json.dumps({"peers": [["8.8.8.8", 4000]] * 60})]
peer_parse = [{"in": t, "out": [[list(x) for x in r[0]], r[1], r[2]]} for t in peer_replies for r in [share_peers.parse_peer_reply(t.encode())]]
packs = [{"fields": f, "text": share_discover._pack(**f).decode()} for f in [{"op": "who", "product": "zapret-kvn-next", "version": "0.9.0.3"}, {"op": "here", "product": "p", "version": "v", "port": 41234}]]
unpack_inputs = [packs[0]["text"], '{"z":"zapret-share","v":2}', '{"z":"other","v":1}', "x" * 600, "", '{"z":"zapret-share","v":1.0}', '{"z":"zapret-share","v":true}', '[1]']
unpacks = [{"in": t, "ok": share_discover._unpack(t.encode()) is not None} for t in unpack_inputs]
def hexs(b): return None if b is None else b.hex()
nonce = bytes(range(12))
pcp_req = share_natpmp._pcp_request("192.168.1.55", 41000, 41000, 3600, nonce).hex()
pcp_req_unmap = share_natpmp._pcp_request("192.168.1.55", 41000, 40000, 0, nonce).hex()
pmp_ext, pmp_map, pmp_unmap = struct.pack("!BB", 0, 0).hex(), struct.pack("!BBHHHI", 0, 2, 0, 41000, 41000, 3600).hex(), struct.pack("!BBHHHI", 0, 2, 0, 41000, 0, 0).hex()
def pcp_reply(result=0, nonce_=nonce, port=41000, ext="203.0.113.7", flags=0x81):
    return bytes([2, flags, 0, result]) + struct.pack("!I", 3600) + b"\x00" * 16 + nonce_ + struct.pack("!B3xHH", 6, 41000, port) + b"\x00" * 10 + b"\xff\xff" + ipaddress.IPv4Address(ext).packed
def pmp_ext_reply(result=0, ip="8.8.4.4"): return struct.pack("!BBHI", 0, 128, result, 5) + ipaddress.IPv4Address(ip).packed
def pmp_map_reply(result=0, ext_port=41000, op=130): return struct.pack("!BBHIHHI", 0, op, result, 5, 41000, ext_port, 3600)
cases = []
def run(name, replies, fn):
    sent = []
    queue = list(replies)
    def send(host, port, packet):
        sent.append(packet.hex())
        return queue.pop(0) if queue else None
    out = fn(send)
    return {"name": name, "replies": [None if r is None else r.hex() for r in replies], "sent": sent, "out": out}
def m(mapping): return None if mapping is None else [mapping.external_ip, mapping.external_port, mapping.internal_ip, mapping.internal_port]
pcp = lambda r: run("pcp", [r], lambda send: [m((x := share_natpmp.pcp_map("192.168.1.1", "192.168.1.55", 41000, send=send, nonce=nonce))[0]), x[1]])
for r in [pcp_reply(), pcp_reply(2), pcp_reply(8), pcp_reply(99), pcp_reply(0, bytes(12)), pcp_reply(0, flags=0x01), None, b"\x00" * 30, pcp_reply(0, ext="192.168.9.9"), pcp_reply(port=0), pcp_reply(ext="8.8.8.8", port=55555), pmp_ext_reply(), bytes([2, 0x81, 0, 0]) + b"\x00" * 10]:
    cases.append(pcp(r))
pmp = lambda rs: run("natpmp", rs, lambda send: [m((x := share_natpmp.natpmp_map("192.168.1.1", "192.168.1.55", 41000, send=send))[0]), x[1]])
for rs in [[pmp_ext_reply(), pmp_map_reply()], [pmp_ext_reply(), pmp_map_reply(ext_port=50000)], [None], [pmp_ext_reply(), None], [pmp_ext_reply(1)], [pmp_ext_reply(3)], [pmp_ext_reply(), pmp_map_reply(2)], [pmp_ext_reply(), pmp_map_reply(99)], [pmp_ext_reply(), pmp_map_reply(op=129)], [b"\x01\x80\x00\x00" + b"\x00" * 8], [pmp_ext_reply(0, "10.1.1.1"), pmp_map_reply()], [pmp_ext_reply(), b"\x00\x82\x00\x00"]]:
    cases.append(pmp(rs))
tryopen = lambda rs, hosts=("192.168.1.1",): run("try_open", rs, lambda send: [m((x := share_natpmp.try_open(list(hosts), port=41000, send=send, local_address=lambda g: "192.168.1.55"))[0]), x[1], x[2], x[3]])
for rs in [[pcp_reply(ext="8.8.8.8")], [None, None, None], [bytes([2, 0x81, 0, 1]) + b"\x00" * 20, pmp_ext_reply(), pmp_map_reply()], [pcp_reply(ext="100.64.1.1"), pcp_reply(0)], [pcp_reply(2), pmp_ext_reply(1)], [None, pmp_ext_reply(0, "9.9.9.9"), pmp_map_reply()], [pcp_reply(ext="192.168.1.9"), None], [bytes([2, 0x81, 0, 1]) + b"\x00" * 20, pmp_ext_reply(0, "100.70.0.1"), pmp_map_reply(), None]]:
    cases.append(tryopen(rs))
route_text = "Active Routes:\nNetwork Destination        Netmask          Gateway       Interface  Metric\n          0.0.0.0          0.0.0.0      192.168.1.1    192.168.1.55     25\n          0.0.0.0          0.0.0.0       10.0.0.1       10.0.0.7      5\n          0.0.0.0          0.0.0.0     203.0.113.1    203.0.113.9     1\n          0.0.0.0          0.0.0.0      192.168.1.1    192.168.1.60     30\n"
_platform = sys.platform
sys.platform = "win32"   # the Windows branch (route print) is the one the app runs; this recorder runs on Linux
try: gw_out = share_natpmp.default_gateways(run_route=lambda: route_text, lan_addresses=lambda: ["192.168.1.55", "172.20.4.9"])
finally: sys.platform = _platform
gateways = {"route": route_text, "lan": ["192.168.1.55", "172.20.4.9"], "out": gw_out}
find_text = [{"line": l, "out": share_service.lan_allowed([l])} for l in ["Private:Internet", "DomainAuthenticated:LocalNetwork", "Public:Internet", "Private:Disconnected", "Private:", "private:internet", " Private : Internet ", "Public:Internet\nPrivate:NoTraffic", "", "x"]]
events = [Event(1700000000.0, "in", "lan", "10.0.0.5", "file", "Zapret.exe", 5_000_000, "ok"), Event(1700000001.0, "out", "internet", "8.8.8.8", "file", "a.dll", 700, "failed"), Event(1700000002.0, "in", "lan", "10.0.0.5", "search", "", 0, "ok"), Event(1700000003.0, "in", "internet", "1.1.1.1", "manifest", "", 3000, "ok"), Event(1700000004.0, "in", "lan", "10.0.0.6", "request", "", 0, "refused"), Event(1700000005.0, "out", "lan", "10.0.0.7", "file", "b.dll", 0, "not_found"), Event(1700000006.0, "in", "lan", "10.0.0.8", "file", "", 1500, "interrupted"), Event(1700000007.0, "in", "lan", "10.0.0.9", "peers", "", 90, "busy"), Event(1700000008.0, "in", "lan", "10.0.0.9", "file", "c.dll", 1024 * 1024 * 3 // 2, "ok")]
import time
os.environ["TZ"] = "UTC"
if hasattr(time, "tzset"): time.tzset()
rows = [{"event": [e.when, e.direction, e.via, e.peer, e.what, e.detail, e.size, e.result], "row": list(view.row_texts(e, lambda k, d: d))} for e in events]
sizes = [{"n": n, "t": view.size_text(n)} for n in [-5, 0, 1, 1023, 1024, 1536, 2047, 1048575, 1048576, 1572864, 5_000_000, 1 << 40]]
snap = [{"snap": s, "lines": view.status_lines(s, lambda k, d: d)} for s in [{"available": False}, {"available": True, "lan_port": 4100, "lan_switch": True, "internet_running": True, "internet_address": "1.2.3.4:5"}, {"available": True, "lan_port": None, "lan_switch": False, "internet_switch": False}, {"available": True, "lan_port": 0, "lan_switch": True, "internet_switch": True, "internet_running": True}]]
summaries = [{"s": s, "t": view.summary_text(s, lambda k, d: d)} for s in [{"events": 3, "visitors": 2, "given_bytes": 1500000, "taken_bytes": 0}, {}]]
out = {"addresses": addr_cases, "ports": port_cases, "decodes": decodes, "reply": {"raw": base64.b64encode(raw_a).decode(), "sig": base64.b64encode(raw_b).decode(), "text": reply}, "peer_encode": [{**c, "peers": [list(x) for x in c["peers"]]} for c in peer_encode], "peer_parse": peer_parse, "packs": packs, "unpacks": unpacks,
       "pcp_req": pcp_req, "pcp_req_unmap": pcp_req_unmap, "pmp": [pmp_ext, pmp_map, pmp_unmap], "nonce": nonce.hex(), "natpmp": cases, "gateways": gateways, "profiles": find_text, "rows": rows, "sizes": sizes, "status": snap, "summaries": summaries}
json.dump(out, open(os.path.join(os.path.dirname(__file__), "..", "tests", "Kvn.Tests", "corpus", "sharing.golden.json"), "w"), indent=1, ensure_ascii=False)
print("addresses", len(addr_cases), "natpmp cases", len(cases))
