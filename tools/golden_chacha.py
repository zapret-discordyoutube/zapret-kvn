"""Record ChaCha20-Poly1305 and Poly1305 results of OpenSSL (the `cryptography` package) for a few keys, nonces and message lengths (an independent oracle for the managed ChaCha20-Poly1305 of Kvn.Import.HappCrypt).
Lengths cover an empty body, one byte, a block boundary and several blocks. Run on CT 201:  /opt/venv-kvn-win/bin/python tools/golden_chacha.py"""
import json, os
from pathlib import Path
from cryptography.hazmat.primitives.ciphers.aead import ChaCha20Poly1305
from cryptography.hazmat.primitives.poly1305 import Poly1305
OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus" / "chacha.golden.json"
records = []
seed = bytes(range(256))
for index, length in enumerate((0, 1, 15, 16, 17, 63, 64, 65, 127, 128, 129, 300, 1000)):
    key = bytes((seed[(index * 7 + i) % 256] ^ 0x5A) for i in range(32)); nonce = bytes((index * 13 + i) % 256 for i in range(12)); data = bytes((seed[(index + i * 3) % 256]) for i in range(length))
    sealed = ChaCha20Poly1305(key).encrypt(nonce, data, None)
    pkey = bytes((index * 11 + i * 5) % 256 for i in range(32))
    records.append({"key": key.hex(), "nonce": nonce.hex(), "plain": data.hex(), "sealed": sealed.hex(), "poly_key": pkey.hex(), "poly_tag": Poly1305.generate_tag(pkey, data).hex()})
OUT.write_text(json.dumps(records), encoding="utf-8"); print(len(records), "records")
