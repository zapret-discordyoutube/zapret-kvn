#!/usr/bin/env python3
"""Plays a TV that knows nothing but a DNS server: asks ADDRESS for every name and opens real sites at the answer.
Usage: tv_door_client.py ADDRESS      (the computer with «Включить вход для телевизора», see tools/win10_tv_door.ps1)
Run it OUTSIDE a panel chat: the network of a chat answers every question to port 53 itself, whatever the address (seen 26.12.2026: even an address without a computer «answered»), and the sites then open past the door.
So the first thing checked is that the answer is the door's own address; anything else ends the run."""
import socket, struct, subprocess, sys, time
HOME = sys.argv[1]


def ask(name, kind=1, tcp=False):
    labels = b"".join(bytes([len(p)]) + p.encode() for p in name.split("."))
    q = struct.pack(">HHHHHH", 0x4B56, 0x0100, 1, 0, 0, 0) + labels + bytes(1) + struct.pack(">HH", kind, 1)
    if tcp:
        s = socket.create_connection((HOME, 53), 10); s.sendall(struct.pack(">H", len(q)) + q); n = struct.unpack(">H", s.recv(2))[0]; r = b""
        while len(r) < n: r += s.recv(n - len(r))
    else:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.settimeout(10); s.sendto(q, (HOME, 53)); r = s.recv(4096)
    count = struct.unpack(">H", r[6:8])[0]; at = len(q); found = []
    for _ in range(count):
        size = struct.unpack(">H", r[at + 10:at + 12])[0]; found.append(socket.inet_ntoa(r[at + 12:at + 12 + size]) if size == 4 else "?"); at += 12 + size
    return found


def curl(url, *more):
    host = url.split("/")[2]; port = 443 if url.startswith("https") else 80; at = ask(host)
    return subprocess.run(["curl", "-s", "--noproxy", "*", "--max-time", "60", "--resolve", f"{host}:{port}:{at[0]}", *more, url], capture_output=True, text=True).stdout


udp, tcp, six, clock = ask("www.youtube.com"), ask("www.youtube.com", tcp=True), ask("www.youtube.com", 28), ask("pool.ntp.org")
print("udp", udp, "tcp", tcp, "ipv6", six, "clock past us", clock not in ([], [HOME]))
if udp != [HOME] or tcp != [HOME] or six: sys.exit(f"NOT THE DOOR: every site must have the one address {HOME} and no IPv6; somebody else answers port 53 here")
print("youtube", curl("https://www.youtube.com/generate_204", "-o", "/dev/null", "-w", "%{http_code}"), "http page", "Example Domain" in curl("http://example.com/"))
trace = dict(l.split("=", 1) for l in curl("https://www.cloudflare.com/cdn-cgi/trace").splitlines() if "=" in l); print("exit country", trace.get("loc"))
t = time.time(); size = int(curl("https://dl.google.com/go/go1.22.0.linux-amd64.tar.gz", "-o", "/dev/null", "-w", "%{size_download}") or 0); print(f"{size} bytes, {size * 8 / 1e6 / (time.time() - t):.0f} Mbit/s")
