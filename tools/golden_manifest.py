"""Record what the Python signed-release reader makes of the REAL manifest of the public release v0.8.140 and of tampered copies (differential oracle for Kvn.Services.Updates).

Input: tests/Kvn.Tests/corpus/update-manifest.v0.8.140.json and .sig (public release assets: file names, sizes and hashes, no secrets). Output: what load_signed returns or the error code, for the real pair and for changes of
the bytes, the signature, the product, the channel and the installed version; Ed25519 sign/verify vectors from Python (deterministic signatures). Run on CT 201:
KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_manifest.py"""
import base64, hashlib, json, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from zapret_update import manifest as m, ed25519            # noqa: E402
from xray_fluent.updates.signed_release import TRUSTED_KEYS, PRODUCT, CHANNEL   # noqa: E402

raw = (OUT / "update-manifest.v0.8.140.json").read_bytes(); sig = (OUT / "update-manifest.v0.8.140.json.sig").read_text(encoding="ascii")
def summary(mf): return {"product": mf.product, "channel": mf.channel, "version": mf.version, "created": mf.created, "key": mf.key, "files": len(mf.files), "patches": len(mf.patches), "installer": [mf.installer.name, mf.installer.size, mf.installer.sha256] if mf.installer else None,
                         "files_hash": hashlib.sha256("\n".join(f"{f.path}|{f.size}|{f.sha256}|{f.zsize}" for f in mf.files).encode()).hexdigest(), "patches_hash": hashlib.sha256("\n".join(f"{p.from_sha256}|{p.to_sha256}|{p.size}|{p.kind}" for p in mf.patches).encode()).hexdigest()}
cases = []
def attempt(name, r, s, product=PRODUCT, channel=CHANNEL, newer="", same=False):
    try: cases.append({"name": name, "ok": True, "manifest": summary(m.load_signed(r, s, trusted=TRUSTED_KEYS, product=product, channel=channel, newer_than=newer, allow_same=same))})
    except m.ManifestError as e: cases.append({"name": name, "ok": False, "code": e.code, "message": str(e)})
attempt("real", raw, sig); attempt("real-older-installed", raw, sig, newer="0.8.139"); attempt("real-same-installed", raw, sig, newer="0.8.140"); attempt("real-same-installed-allowed", raw, sig, newer="0.8.140", same=True)
attempt("real-newer-installed", raw, sig, newer="0.9.0"); attempt("wrong-product", raw, sig, product="other"); attempt("wrong-channel", raw, sig, channel="dev")
attempt("one-byte-changed", raw[:100] + bytes([raw[100] ^ 1]) + raw[101:], sig); attempt("signature-changed", raw, base64.b64encode(bytes([base64.b64decode(sig)[0] ^ 1]) + base64.b64decode(sig)[1:]).decode())
attempt("signature-short", raw, base64.b64encode(b"x" * 10).decode()); attempt("signature-junk", raw, "!!!"); attempt("signature-padding", raw, sig.strip().rstrip("="))
attempt("too-large", b" " * (m.MAX_MANIFEST_BYTES + 1), sig); attempt("empty", b"", sig)
attempt("bad-version-installed", raw, sig, newer="abc")
# a manifest signed by our own test key: shape errors after a valid signature
seed = bytes(range(32)); pub = ed25519.public_key_from_seed(seed); trusted = {"testkey": pub}
good = json.loads(raw.decode("utf-8")); good["key"] = "testkey"; good["files"] = good["files"][:8]; good["patches"] = []; good.pop("bsdiff", None)   # small: every case below carries its own body
bodies = {}
def signed_attempt(name, doc, key_id="testkey"):
    body = json.dumps(doc).encode("utf-8"); s = base64.b64encode(ed25519.sign_ed25519(seed, body)).decode(); bodies[name] = body.decode("utf-8")
    try: cases.append({"name": name, "ok": True, "manifest": summary(m.load_signed(body, s, trusted=trusted, product=doc.get("product", PRODUCT), channel=doc.get("channel", CHANNEL)))})
    except m.ManifestError as e: cases.append({"name": name, "ok": False, "code": e.code, "message": str(e)})
signed_attempt("own-key-ok", good)
def mut(f): d = json.loads(json.dumps(good)); f(d); return d
signed_attempt("own-key-named-other", {**good, "key": "kvn-2026a"}); signed_attempt("schema-2", mut(lambda d: d.update(schema=2))); signed_attempt("bad-product-name", mut(lambda d: d.update(product="Bad Name")))
signed_attempt("bad-version", mut(lambda d: d.update(version="1.x"))); signed_attempt("no-created", mut(lambda d: d.pop("created"))); signed_attempt("negative-created", mut(lambda d: d.update(created=-1)))
signed_attempt("path-escape", mut(lambda d: d["files"].insert(0, {"path": "../x.exe", "size": 1, "sha256": "0" * 64}))); signed_attempt("path-backslash", mut(lambda d: d["files"].insert(0, {"path": "a\\b.exe", "size": 1, "sha256": "0" * 64})))
signed_attempt("path-drive", mut(lambda d: d["files"].insert(0, {"path": "C:/x", "size": 1, "sha256": "0" * 64}))); signed_attempt("path-absolute", mut(lambda d: d["files"].insert(0, {"path": "/x", "size": 1, "sha256": "0" * 64})))
signed_attempt("duplicate-case", mut(lambda d: d["files"].extend([{"path": "A.dll", "size": 1, "sha256": "1" * 64}, {"path": "a.DLL", "size": 1, "sha256": "2" * 64}])))
signed_attempt("bad-sha", mut(lambda d: d["files"][0].update(sha256="xyz"))); signed_attempt("negative-size", mut(lambda d: d["files"][0].update(size=-1))); signed_attempt("bool-size", mut(lambda d: d["files"][0].update(size=True)))
signed_attempt("installer-bad-name", mut(lambda d: d["installer"].update(name="a/b.exe"))); signed_attempt("installer-not-object", mut(lambda d: d.update(installer=5))); signed_attempt("no-installer", mut(lambda d: d.pop("installer")))
signed_attempt("patch-unknown-target", mut(lambda d: d.update(patches=[{"from": "1" * 64, "to": "2" * 64, "size": 5}]))); signed_attempt("patch-kind-mismatch", mut(lambda d: d.update(patches=[{"from": "1" * 64, "to": good["files"][0]["sha256"], "size": 5, "kind": "bsdiff"}])))
signed_attempt("patch-ok", mut(lambda d: d.update(patches=[{"from": "1" * 64, "to": good["files"][0]["sha256"], "size": 5}], bsdiff=[{"from": "3" * 64, "to": good["files"][0]["sha256"], "size": 4, "kind": "bsdiff"}])))
vectors = []
for i, n in enumerate((0, 1, 31, 64, 200, 1000)):
    s = bytes((i * 29 + k * 7) % 256 for k in range(32)); msg = bytes((i + k * 13) % 256 for k in range(n)); p = ed25519.public_key_from_seed(s); g = ed25519.sign_ed25519(s, msg)
    vectors.append({"seed": s.hex(), "message": msg.hex(), "public": p.hex(), "signature": g.hex(), "bad_message": ed25519.verify_ed25519_signature(p, g, msg + b"x")})
(OUT / "manifest.golden.json").write_text(json.dumps({"trusted": {k: base64.b64encode(v).decode() for k, v in TRUSTED_KEYS.items()}, "own_seed": seed.hex(), "cases": cases, "vectors": vectors, "signed_bodies": bodies, "signatures": {k: base64.b64encode(ed25519.sign_ed25519(seed, v.encode())).decode() for k, v in bodies.items()}}, ensure_ascii=False), encoding="utf-8")
print(len(cases), "cases:", {c["name"]: ("ok" if c["ok"] else c["code"]) for c in cases})
