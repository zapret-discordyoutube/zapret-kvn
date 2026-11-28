"""Record what the REAL Python structured editor (ui/singbox: SchemaForm, create_editor and the editors) does, run headless (offscreen Qt): which editor each field of the real schema gets, how typed text becomes a JSON value,
how a form of a real object is laid out (shown fields, the «add» menu, variants, unknown fields) and how its actions rewrite the object (switch variant, remove, add). Differential oracle for Kvn.Routing.SchemaEditing / FormModel.
Run on CT 201:  KVN_PY_ROOT=/root/zapret-kvn/windows /opt/venv-kvn-win/bin/python tools/golden_schema_edit.py"""
import copy, json, os, sys
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); OUT = Path(__file__).resolve().parent.parent / "tests" / "Kvn.Tests" / "corpus"
sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT))
from PyQt6.QtWidgets import QApplication, QWidget   # noqa: E402
app = QApplication([])
from qfluentwidgets import setTheme, Theme   # noqa: E402
setTheme(Theme.LIGHT)
from xray_fluent.singbox_config import schema as sc, catalog, document   # noqa: E402
from xray_fluent.ui.singbox import fields as F, form as FM, lists as L     # noqa: E402

schema = sc.SingboxSchema.load(); template = json.loads((OUT / "template.json").read_text(encoding="utf-8"))
ctx = F.FormContext(schema=schema, document=copy.deepcopy(template), open_list=lambda *a: None, extra={})

# ---- 1. which editor a field gets ----
kinds = []
def ser(s): return {"kind": s.kind, "enum": list(s.enum), "tag_ref": s.tag_ref, "listable": s.listable, "item": ser(s.item) if s.item is not None else None, "alternatives": [ser(a) for a in s.alternatives], "has_node": s.node is not None}
seen = set()
for name, node in schema.defs.items():
    ref = {"$ref": f"#/$defs/{name}"}; variants = schema.variants(ref) or [None]
    for v in variants:
        value = {v.key: v.value} if v else {}
        for g in schema.groups(ref, value):
            for f in g.fields:
                key = json.dumps([f.name, ser(f.shape)], sort_keys=True)
                if key in seen: continue
                seen.add(key)
                try: editor = F.create_editor(ctx, {}, f.name, f.shape); label = type(editor).__name__; editor.deleteLater()
                except RecursionError: label = "RECURSION"   # a union of a plain string and an object: the Python UnionEditor builds itself forever
                kinds.append({"name": f.name, "shape": ser(f.shape), "editor": label, "open_list": False})
for open_list in (True,):
    ctx2 = F.FormContext(schema=schema, document=copy.deepcopy(template), open_list=lambda *a: None, extra={})
    for rec in list(kinds):
        if rec["shape"]["kind"] == "array":
            shape = sc.Shape(rec["shape"]["kind"], item=sc.Shape(rec["shape"]["item"]["kind"], node={"x": 1}) if rec["shape"]["item"] else None)
    f_shape = sc.Shape("array", item=sc.Shape("object", node={"properties": {"a": {"type": "string"}}}))
    for name in ("rules", "other"):
        e = F.create_editor(ctx2, {}, name, f_shape); kinds.append({"name": name, "shape": "rules-array-of-objects", "editor": type(e).__name__, "open_list": True}); e.deleteLater()

# ---- 2. typed text -> JSON value ----
def S(kind, **kw): return sc.Shape(kind, **kw)
shapes = {"int": S("int"), "duration": S("duration"), "string": S("string"), "enum-int": S("enum", enum=(1, 2, 3)), "enum-str": S("enum", enum=("a", "b")), "union-int-str": S("union", alternatives=(S("int"), S("string"))),
          "union-bool-str": S("union", alternatives=(S("bool"), S("string"))), "union-str-obj": S("union", alternatives=(S("string"), S("object", node={"required": ["server"], "properties": {"server": {"type": "string"}}})))}
texts = ["", "  ", "12", " 7 ", "abc", "-5", "1.5", "5s", "300ms", "1h30m", "0", "+3s", "1d", "5 s", "true", "false", "x1", "٣", "1_0", "1e3"]
converts = []
for sname, shape in shapes.items():
    for t in texts:
        try: v = F._convert_scalar(t, shape); r = {"ok": True, "value": v}
        except ValueError as e: r = {"ok": False, "error": str(e) if "длительность" in str(e) else "int"}
        converts.append({"shape": sname, "text": t, **r})

# ---- 3. commits through the REAL editors ----
def commit_text(shape, owner, name, text):
    e = F.TextEditor(ctx, owner, name, shape); e.edit.setText(text); e._commit()
    return {"owner": copy.deepcopy(owner), "error": None if e.error.isHidden() else e.error.text()}
text_commits = []
for sname in ("int", "duration", "string", "union-int-str", "enum-int"):
    for existing in (None, "old", 5):
        for t in ["", "42", "abc", "5s", "-1", "  9  ", "true", "1.5"]:
            owner = {"k": existing} if existing is not None else {}
            text_commits.append({"shape": sname, "existing": existing, "text": t, **commit_text(shapes[sname], owner, "k", t)})
list_shapes = {"str": S("string", listable=True, item=S("string")), "int": S("int", listable=True, item=S("int")), "dur": S("duration", listable=True, item=S("duration")), "union": S("union", listable=True, item=S("union", alternatives=(S("int"), S("string"))))}
list_texts = ["", "a", "a\nb", "a\na\nb", "2ip.ru, 2ip.io", "Example.COM\n.sub.example.com", "443, 80", "1.2.3.4/24", "bad value!", "10.0.0.0/33", "1:2\n3:4", "5s\n10m", "x\n5", "  \n  ", "dup\ndup"]
list_commits = []
for lname, shape in list_shapes.items():
    for field in ("domain_suffix", "ip_cidr", "port", "domain_keyword", "other", "network"):
        for existing in (None, "tcp", ["tcp", "udp"]):
            for t in list_texts:
                owner = {field: existing} if existing is not None else {}
                e = F.ListEditor(ctx, owner, field, shape); e.edit.setPlainText(t); e._commit()
                list_commits.append({"shape": lname, "field": field, "existing": existing, "text": t, "owner": copy.deepcopy(owner), "error": e.error.text() if not e.error.isHidden() else None})
choice_commits = []
enum_list = S("enum", enum=("tcp", "udp", "icmp"), listable=True, item=S("enum", enum=("tcp", "udp", "icmp")))
for existing in (None, "tcp", ["tcp"], ["tcp", "udp"], ["zzz"]):
    for pick in ([], ["udp"], ["tcp", "icmp"], ["tcp", "udp", "icmp"]):
        owner = {"network": copy.deepcopy(existing)} if existing is not None else {}
        e = F.ChoiceListEditor(ctx, owner, "network", enum_list)
        for box, value in e._boxes: box.setChecked(value in pick)
        choice_commits.append({"existing": existing, "pick": pick, "owner": copy.deepcopy(owner), "values": [v for _b, v in e._boxes]})
json_commits = []
for existing in (None, {"a": 1}):
    for t in ["", "  ", "{}", '{"a": [1, 2]}', "[1,", "nope", '"str"', "5", "null", '{"é": "ё"}']:
        owner = {"k": copy.deepcopy(existing)} if existing is not None else {}
        e = F.JsonEditor(ctx, owner, "k", S("map")); e.edit.setPlainText(t); e._commit()
        json_commits.append({"existing": existing, "text": t, "owner": copy.deepcopy(owner), "error": e.error.text() if not e.error.isHidden() else None})
# the union switch (string <-> object)
obj1 = S("object", node={"required": ["server"], "properties": {"server": {"type": "string"}}}); obj2 = S("object", node={"required": ["a", "b"], "properties": {"a": {"type": "string"}, "b": {"type": "string"}}}); obj0 = S("object", node={"properties": {"a": {"type": "string"}}})
union_shapes = {"one-required": S("union", alternatives=(S("string", tag_ref="dns_server"), obj1)), "two-required": S("union", alternatives=(S("string", tag_ref="dns_server"), obj2)), "no-required": S("union", alternatives=(S("string", tag_ref="dns_server"), obj0))}
union_switches = []
for uname, shape in union_shapes.items():
    for existing in (None, "x", "", {"server": "s"}, {"server": ""}, {"other": 1}, {}):
        owner = {"k": copy.deepcopy(existing)} if existing is not None else {}
        e = F.UnionEditor(ctx, owner, "k", shape); e._switch()
        union_switches.append({"union": uname, "existing": existing, "owner": copy.deepcopy(owner)})
store = []
for shape in (S("string", listable=True), S("string")):
    for previous in (None, "a", ["a"], ["a", "b"]):
        for items in ([], ["x"], ["x", "y"]):
            owner = {"k": copy.deepcopy(previous)} if previous is not None else {}; document.store_list(owner, "k", list(items), shape)
            store.append({"listable": shape.listable, "previous": previous, "items": items, "owner": owner})
writes = []
for existing in (None, 1, "a", [1], {"x": 1}):
    for value in (None, 1, "a", [1], {"x": 1}, True, 0, ""):
        owner = {"k": copy.deepcopy(existing)} if existing is not None else {}; e = F.FieldEditor(ctx, owner, "k", S("any")); fired = []; e.changed.connect(lambda: fired.append(1)); e.write(copy.deepcopy(value))
        writes.append({"existing": existing, "value": value, "owner": owner, "changed": bool(fired)})

# ---- 4. the layout of a real form ----
KEEP = []
def layout_of(context, node, value, hidden=(), locked=False, shown=()):
    log = {"rows": [], "adds": [], "variant": [], "unknown": [], "titles": []}
    orig_row, orig_btn, orig_var, orig_unknown = FM.SchemaForm._add_row, FM.SchemaForm._add_button, FM.SchemaForm._variant_combo, FM.SchemaForm._build_unknown_fields
    def rec_row(self, form, item): log["rows"].append(item.name)
    def rec_btn(self, index, fields):
        entries = self._add_entries(fields); log["adds"].append({"index": index, "text": "Добавить условие" if (self.context in ("rule", "dns_rule", "headless") and index == 0) else "Добавить параметр",
                                                              "fields": [f.name for f in fields], "entries": [[t, sub] for t, _fn, sub in entries]}); return QWidget()
    def rec_var(self, group):
        combo = orig_var(self, group); log["variant"].append({"key": group.discriminator, "values": [combo.itemData(i) for i in range(combo.count())], "current": combo.currentData()}); return combo
    def rec_unknown(self, names): log["unknown"].append(list(names)); return orig_unknown(self, names)
    FM.SchemaForm._add_row, FM.SchemaForm._add_button, FM.SchemaForm._variant_combo, FM.SchemaForm._build_unknown_fields = rec_row, rec_btn, rec_var, rec_unknown
    try:
        holder = QWidget(); KEEP.append(holder); f = FM.SchemaForm(ctx, node, value, context, holder, hidden=tuple(hidden), locked=locked)
        if shown:   # the parameters the person added by hand: the form is built again, and only that second build is recorded
            for key in log: log[key].clear()
            f._shown_extra |= set(shown); f.rebuild()
        log["groups"] = [(sg.discriminator, list(sg.variants), sg.default_variant) for sg in schema.groups(node, value)]
        return f, log
    finally:
        FM.SchemaForm._add_row, FM.SchemaForm._add_button, FM.SchemaForm._variant_combo, FM.SchemaForm._build_unknown_fields = orig_row, orig_btn, orig_var, orig_unknown
rnode = schema.section("route"); dnode = schema.section("dns")
def item_node(parent, key): return schema.resolve(schema.resolve(parent.get("properties", {}).get(key, {})).get("items", {}))
contexts = [("rule", item_node(rnode, "rules"), template["route"]["rules"]), ("dns_rule", item_node(dnode, "rules"), template["dns"]["rules"]), ("dns_server", item_node(dnode, "servers"), template["dns"]["servers"]),
            ("outbound", schema.array_item("outbounds"), template["outbounds"]), ("inbound", schema.array_item("inbounds"), template["inbounds"]), ("rule_set", item_node(rnode, "rule_set"), template["route"].get("rule_set", []))]
forms = []
def emit(context, node, value, **kw):
    f, log = layout_of(context, node, copy.deepcopy(value), **kw); forms.append({"context": context, "value": value, **{k: (list(v) if isinstance(v, tuple) else v) for k, v in kw.items()}, **log, "result": copy.deepcopy(f.value)})
for context, node, items in contexts:
    for value in items[:30]:
        if isinstance(value, dict): emit(context, node, value)
    emit(context, node, {}); emit(context, node, {}, locked=True); emit(context, node, {"zzz_unknown": 1, "yyy": [1]})
emit("route", rnode, template["route"], hidden=["rules", "rule_set", "final"]); emit("dns", dnode, template["dns"], hidden=["servers", "rules"]); emit("log", schema.section("log"), template.get("log", {})); emit("experimental", schema.section("experimental"), template.get("experimental", {}))
emit("rule", item_node(rnode, "rules"), {"action": "route", "outbound": "proxy", "domain_suffix": ["a.b"]}, shown=["network", "port"])
# the actions of a form
actions = []
for context, node, items in contexts:
    sample = next((v for v in items if isinstance(v, dict)), {})
    for act in ("switch", "remove", "add"):
        f, _ = layout_of(context, node, copy.deepcopy(sample)); before = copy.deepcopy(f.value)
        if act == "switch":
            for g in schema.groups(node, f.value):
                if g.discriminator:
                    for variant in g.variants[:6]:
                        f2, _ = layout_of(context, node, copy.deepcopy(sample)); f2._switch_variant(g.discriminator, variant)
                        actions.append({"context": context, "action": "switch", "start": sample, "key": g.discriminator, "to": variant, "result": copy.deepcopy(f2.value), "shown_extra": sorted(f2._shown_extra)})
        elif act == "remove":
            for name in list(sample)[:8]:
                f2, _ = layout_of(context, node, copy.deepcopy(sample)); f2._remove(name); actions.append({"context": context, "action": "remove", "start": sample, "name": name, "result": copy.deepcopy(f2.value)})
        else:
            for g in schema.groups(node, f.value):
                for fld in g.fields[:40]:
                    if fld.name in f.value or fld.shape.kind == "const": continue
                    f2, _ = layout_of(context, node, copy.deepcopy(sample)); f2._add_field(fld)
                    actions.append({"context": context, "action": "add", "start": sample, "name": fld.name, "result": copy.deepcopy(f2.value), "shown_extra": sorted(f2._shown_extra), "default": FM._default_value(fld)})
(OUT / "schema-edit.golden.json").write_text(json.dumps({"kinds": kinds, "converts": converts, "text_commits": text_commits, "list_commits": list_commits, "choice_commits": choice_commits, "json_commits": json_commits, "union_switches": union_switches,
                                                           "store": store, "writes": writes, "forms": forms, "actions": actions}, ensure_ascii=False), encoding="utf-8")
print(len(kinds), "editor kinds,", len(converts), "converts,", len(text_commits), "text,", len(list_commits), "list,", len(forms), "forms,", len(actions), "actions;", (OUT / "schema-edit.golden.json").stat().st_size // 1024, "KB; editors:", sorted({k["editor"] for k in kinds}))
