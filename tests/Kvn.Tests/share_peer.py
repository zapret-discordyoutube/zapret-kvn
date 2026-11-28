"""The Python side of the sharing interop tests: the REAL `zapret_update.share_*` modules acting as a neighbour (`serve`) or as a client of the C# code (`client`).

Run with PYTHONPATH pointing at the folder that holds `zapret_update`. `serve` prints one JSON line (ports and the files it serves) and works until its stdin closes; `client` prints one JSON line with what it found.
"""
import hashlib, json, os, sys, tempfile, threading
from pathlib import Path

from zapret_update import share_discover, share_internet, share_manifest, share_prefill
from zapret_update.manifest import FileEntry
from zapret_update.plan import Want
from zapret_update.share_activity import ActivityLog
from zapret_update.share_cert import server_context
from zapret_update.share_discover import Neighbour, Responder
from zapret_update.share_serve import InstalledFiles, ShareServer


def pick(directory):
    out = []
    for item in sorted(Path(directory).iterdir()):
        if item.is_file() and 16 * 1024 <= item.stat().st_size <= 20 * 1024 * 1024 and not item.name.lower().endswith('.db'):
            out.append(FileEntry(item.name, item.stat().st_size, hashlib.sha256(item.read_bytes()).hexdigest()))
        if len(out) >= 5:
            break
    return out


def serve(directory, manifest, signature, product, version):
    raw, sig = Path(manifest).read_bytes(), Path(signature).read_bytes()
    entries = pick(directory)
    files = InstalledFiles(Path(directory), entries)
    activity = ActivityLog()
    server = ShareServer(files, host="127.0.0.1", allow_loopback=True, manifest_provider=lambda: (raw, sig), identity=(product, version), activity=activity)
    responder = Responder(product, version, server.port, host="127.0.0.1", port=0, allow_loopback=True, activity=activity)
    tls = ShareServer(files, host="127.0.0.1", ssl_context=server_context(), peers_provider=lambda: [("8.8.8.8", 4000)], identity=(product, version), admits=lambda a: True, manifest_provider=lambda: (raw, sig), via="internet", activity=activity)
    for part in (server, tls, responder):
        part.start()
    print(json.dumps({"port": server.port, "disc": responder.port, "tls_port": tls.port, "files": [{"name": e.path, "size": e.size, "sha": e.sha256} for e in entries]}), flush=True)
    sys.stdin.read()
    for part in (responder, tls, server):
        part.stop()
    print(json.dumps({"served": [[e.direction, e.via, e.what, e.detail, e.size, e.result] for e in activity.snapshot()]}), flush=True)


def client(port, disc, tls_port, product, version, listing, directory):
    result = {}
    found = share_discover.find_neighbours(product, version, timeout=2.0, port=disc, targets=[("127.0.0.1", disc)], sources=["127.0.0.1"], allow_loopback=True)
    result["found"] = [[n.host, n.port, n.tls] for n in found]
    peer = Neighbour("127.0.0.1", port)
    answer = share_manifest._ask(peer, 4.0)
    result["manifest"] = None if answer is None else [hashlib.sha256(answer[0]).hexdigest(), hashlib.sha256(answer[1]).hexdigest()]
    downloads = []
    with tempfile.TemporaryDirectory() as work:
        for item in listing:
            want = Want(FileEntry(item["name"], item["size"], item["sha"]))
            for neighbour in (peer, Neighbour("127.0.0.1", tls_port, tls=True)):
                part = Path(work) / (item["sha"] + (".tls" if neighbour.tls else ".plain"))
                try:
                    share_prefill._download(neighbour, want, part, 5.0, lambda: False)
                    downloads.append([item["name"], neighbour.tls, "ok", hashlib.sha256(part.read_bytes()).hexdigest() == item["sha"]])
                except Exception as error:  # noqa: BLE001
                    downloads.append([item["name"], neighbour.tls, type(error).__name__, False])
        absent = Want(FileEntry("nothing.bin", 20000, "0" * 64))
        try:
            share_prefill._download(peer, absent, Path(work) / "absent", 5.0, lambda: False)
            result["absent"] = "downloaded"
        except Exception as error:  # noqa: BLE001
            result["absent"] = type(error).__name__
    result["downloads"] = downloads
    probe = share_internet.probe("127.0.0.1", tls_port, allow_local=True)
    result["probe"] = None if probe is None else [[list(p) for p in probe[0]], probe[1], probe[2]]
    print(json.dumps(result), flush=True)


if __name__ == "__main__":
    mode = sys.argv[1]
    if mode == "serve":
        serve(*sys.argv[2:7])
    else:
        client(int(sys.argv[2]), int(sys.argv[3]), int(sys.argv[4]), sys.argv[5], sys.argv[6], json.loads(Path(sys.argv[7]).read_text()), sys.argv[8])
