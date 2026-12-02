"""Golden for the C# X25519: public keys of fixed and random private keys from Python's `cryptography`, and the route order of warp_registration.routes."""
import json, os, sys, base64, secrets
sys.path.insert(0, os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows"))
from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric.x25519 import X25519PrivateKey
from xray_fluent.network import warp_registration as wr, warp_masque_account as wm
keys = []
fixed = [bytes(32), bytes([255]) * 32, bytes(range(32))] + [secrets.token_bytes(32) for _ in range(60)]
for raw in fixed:
    k = X25519PrivateKey.from_private_bytes(raw)
    pub = k.public_key().public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw)
    keys.append({"private": base64.b64encode(raw).decode(), "public": base64.b64encode(pub).decode()})
cases = [[], ["1.2.3.4"], ["104.19.192.1", "9.9.9.9"], ["8.6.112.0", "5.5.5.5", "5.5.5.5"]]
routes = [{"found": c, "routes": [[n, a, f] for n, a, f in wr.routes(lambda c=c: list(c))]} for c in cases]
hosts = ["162.159.198.2:0", "[2606:4700::1]:0", "", "2606:4700::1", "host", None]
import datetime as _real
class _FixedDT(_real.datetime):
    @classmethod
    def now(cls, tz=None): return cls(2026, 11, 28, 9, 5, 7, tzinfo=tz)
wr._dt.datetime = _FixedDT
wr.secrets.token_hex = lambda n: "0123456789abcdef"
body = wr._registration_body("AAAA").decode()
out = {"body": body, "keys": keys, "routes": routes, "hosts": [{"in": h, "out": wm.host_of(h)} for h in hosts]}
json.dump(out, open(os.path.join(os.path.dirname(__file__), "..", "tests", "Kvn.Tests", "corpus", "warp_registration.golden.json"), "w"), indent=1)
print("keys", len(keys), "routes", len(routes))
