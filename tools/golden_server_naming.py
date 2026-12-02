"""Record what the Python `parse_server_name` makes of the REAL server names of the owner's state (1964 nodes, fixture of the Python repository) and of the odd shapes its docstring lists
(differential oracle for Kvn.Services.ServerNaming). Run on CT 201:  python3 tools/golden_server_naming.py"""
import json, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.profiles.server_naming import parse_server_name   # noqa: E402
fixture = json.loads((ROOT / "tests" / "fixtures" / "real_server_names.json").read_text(encoding="utf-8"))
names = sorted({n["name"] for n in fixture["nodes"]})
extra = ["", "   ", "proxy", "🏴 Скрытый", "🏳️‍🌈 Радуга · VLESS", "🇩🇪 Hiphopgen через Россию", "🇳🇱 Нидерланды 3", "plc31-tcp", "awg-82.26.193.106:44313", "• 🇸🇪 4stok · VLESS gRPC · TLS · V2", "A — b — c", "Server (7)", "x - y"]
out = []
for name in names + extra:
    r = parse_server_name(name); out.append({"name": name, "flag": r.flag, "server": r.server, "variant": r.variant, "via": r.via, "key": r.server_key})
(OUT / "server-naming.golden.json").write_text(json.dumps({"captured": fixture["captured"], "cases": out}, ensure_ascii=False, indent=0), encoding="utf-8")
print(len(out), "names")
