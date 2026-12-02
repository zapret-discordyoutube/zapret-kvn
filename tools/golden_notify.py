"""Record what the Python notification policy makes of a level, a title and a message (differential oracle for Kvn.Core.ToastPolicy): `Level.parse` and `display_duration_ms` of `ui/notifications.py`.
The module needs Qt, so the two pure pieces are executed from the source text (ast), with the constants they read. Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_notify.py"""
import ast, json, os, sys
from dataclasses import dataclass
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
source = (ROOT / "xray_fluent" / "ui" / "notifications.py").read_text(encoding="utf-8"); tree = ast.parse(source)
wanted_assign = {"LEVELS", "_MIN_MS", "LONG_MIN_MS", "_NOTICE_MS", "_PER_CHAR_MS", "MAX_MS", "LEAVE_GRACE_MS", "MAX_VISIBLE", "_TICK_MS", "_TITLES"}
keep = []
for node in tree.body:
    if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id in wanted_assign for t in node.targets): keep.append(node)
    elif isinstance(node, ast.ClassDef) and node.name == "Level": keep.append(node)
    elif isinstance(node, ast.FunctionDef) and node.name == "display_duration_ms": keep.append(node)
module = ast.Module(body=keep, type_ignores=[]); ast.fix_missing_locations(module)
ns = {"dataclass": dataclass}; exec(compile(ast.Expr(ast.Constant(0)) and module, "notifications-pure", "exec"), ns)
levels = ["info", "success", "warning", "error", "warning-long", "ERROR", " Warning-Long ", "", "weird", "info-long", "-long", None, 5, "success-LONG"]
parse = [{"raw": r, "name": ns["Level"].parse(r).name, "long": ns["Level"].parse(r).long} for r in levels]
texts = ["", "a", "Привет", "x" * 40, "Не удалось сохранить журнал: доступ запрещён " * 3, "y" * 400, "z" * 2000, "ссылка скопирована"]
durations = [{"level": lv, "title": ti, "message": ms, "min_ms": mm, "ms": ns["display_duration_ms"](lv, ti, ms, min_ms=mm)} for lv in ("info", "success", "warning", "error", "warning-long", "weird") for ti in ("", "Готово", "Ошибка") for ms in texts for mm in (0, 500, 20000, 90000)]
constants = {k: ns[k] for k in ("LONG_MIN_MS", "MAX_MS", "LEAVE_GRACE_MS", "MAX_VISIBLE", "_TICK_MS")}; constants["titles"] = ns["_TITLES"]; constants["min_ms"] = ns["_MIN_MS"]
(OUT / "notify.golden.json").write_text(json.dumps({"parse": parse, "durations": durations, "constants": constants}, ensure_ascii=False), encoding="utf-8")
print(len(parse), "levels,", len(durations), "durations;", sorted({d["ms"] for d in durations})[:6], "...")
