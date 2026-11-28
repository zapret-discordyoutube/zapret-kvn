"""Record what the Python Xray control plane makes of its inputs (differential oracle for Kvn.Cores.XrayControl): the argv of `xray api bo`, the tag of a refused outbound read from core output,
the single-node config and the pruning of a refused outbound. The core lines are the real one kept in the Python tests (a real xray error) plus its neighbours; the config is the REAL Xray sidecar
config the Python planner makes for real corpus nodes (tools/golden_plans / plans.golden.json shapes), so the pool tags are real.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_xray_control.py"""
import copy, json, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from xray_fluent.engines.xray import balancer_api as ba                       # noqa: E402
from xray_fluent.engines.xray_outbound_compat import failed_outbound_tag      # noqa: E402
from xray_fluent.application.outbound_pool_service import single_node_xray_config, XRAY_OUTBOUND_PREFIX  # noqa: E402
from xray_fluent.engines.xray.manager import XrayManager                      # noqa: E402

commands = []
for args in [("X.exe", 19085, "__app_proxy_selector", "__app_proxy_abc", False, 8), ("C:\\a b\\xray.exe", 1, "b", "t", False, None), ("X", 5, "b", "", True, 8), ("X", 5, "b", "", False, 8), ("", 5, "b", "t", False, 8),
             ("X", 0, "b", "t", False, 8), ("X", -3, "b", "t", False, 8), ("X", 5, "", "t", False, 8), ("X", 5, "  ", "t", False, 8), ("X", 5, "b", "  ", False, 8), ("  ", 5, "b", "t", False, 8)]:
    path, port, balancer, outbound, remove, timeout = args
    try: out = {"argv": ba.build_balancer_override_command(path, port, balancer, outbound, remove=remove, timeout=timeout)[1:], "error": None}
    except ValueError as e: out = {"argv": None, "error": str(e)}
    commands.append({"path": path, "port": port, "balancer": balancer, "outbound": outbound, "remove": remove, "timeout": timeout, **out})

real = ("Failed to start: main: failed to load config files: [x.json] > infra/conf: failed to build outbound config with tag " + XRAY_OUTBOUND_PREFIX + "1c2407ea4cdc7dca9f3b > infra/conf: failed to build stream settings")
warn = "2026/10/18 13:28:06 [Warning] common/errors: The feature gRPC transport is deprecated"
line_sets = [[warn, real], [real], [], [warn], [real, real.replace("1c2407ea4cdc7dca9f3b", "ffff")], [real.replace("tag ", "tag   ")], [real.upper()], ["failed to build outbound config with tag other_xx"], ["failed to build outbound config with tag"],
             ["x failed to build outbound config with tag " + XRAY_OUTBOUND_PREFIX + "aa\tmore"], [None, real]]
tags = [{"lines": ls, "prefix": pf, "tag": failed_outbound_tag(ls, prefix=pf)} for ls in line_sets for pf in (XRAY_OUTBOUND_PREFIX, "other_", "")]

def cfg(tags_):
    return {"log": {"loglevel": "warning"}, "inbounds": [{"tag": "in", "port": 1}], "outbounds": [{"tag": t, "protocol": "vless", "settings": {"n": i}} for i, t in enumerate(tags_)] + [{"tag": "__app_hybrid_protect_out"}, {"tag": "direct"}, {"protocol": "freedom"}],
            "routing": {"balancers": [{"tag": "__app_proxy_selector", "selector": [XRAY_OUTBOUND_PREFIX]}]}}
pool_tags = [XRAY_OUTBOUND_PREFIX + h for h in ("1c2407ea4cdc7dca9f3b", "aa01", "bb02", "cc03")]
configs, prune_cases = [], []
for sel in pool_tags + ["missing", "", XRAY_OUTBOUND_PREFIX + "selector"]:
    c = cfg(pool_tags); r = single_node_xray_config(c, sel)
    configs.append({"config": c, "selected": sel, "reduced": r, "untouched": c == cfg(pool_tags)})
for tag in pool_tags[:2] + ["missing", "direct", ""]:
    c = cfg(pool_tags); ok = XrayManager._prune_outbound(c, tag); prune_cases.append({"config": cfg(pool_tags), "tag": tag, "ok": ok, "after": c})
bad_shape = [{"outbounds": "x"}, {}, {"outbounds": []}]
shapes = [{"config": b, "ok": XrayManager._prune_outbound(copy.deepcopy(b), "t"), "single": single_node_xray_config(copy.deepcopy(b), "t")} for b in bad_shape]
(OUT / "xray-control.golden.json").write_text(json.dumps({"commands": commands, "tags": tags, "single_node": configs, "prune": prune_cases, "shapes": shapes}, ensure_ascii=False), encoding="utf-8")
print(len(commands), "commands,", len(tags), "tag cases,", len(configs), "single-node,", len(prune_cases), "prune;", [t["tag"][:20] for t in tags[:3]])
