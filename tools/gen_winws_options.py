#!/usr/bin/env python3
"""Exports the catalog of winws2 command-line options of the ZapretGUI project (`src/profile/winws2_language/options.py`, the source of its editor hints) as JSON for the editor of this app.
The file is loaded by path (a package named `profile` would clash with the standard library) and only its data is read; nothing of ZapretGUI is changed.
Usage: gen_winws_options.py [path to options.py] > src/Kvn.Services/Editor/winws2-options.json"""
import importlib.util, json, sys
path = sys.argv[1] if len(sys.argv) > 1 else "/root/zapretgui/public_zapretgui/src/profile/winws2_language/options.py"
spec = importlib.util.spec_from_file_location("winws2_options_source", path); mod = importlib.util.module_from_spec(spec); sys.modules[spec.name] = mod; spec.loader.exec_module(mod)
out = []
for o in mod.WINWS2_OPTIONS:
    if not o.available_on_windows: continue
    d = {"name": o.name, "arg": o.arg, "scope": o.scope, "value": o.value, "summary": o.summary, "repeat": o.repeat}
    if o.values: d["values"] = list(o.values)
    if o.placeholder: d["placeholder"] = o.placeholder
    if o.int_min is not None: d["int_min"] = o.int_min
    if o.int_max is not None: d["int_max"] = o.int_max
    out.append(d)
json.dump({"schema": 1, "source": "ZapretGUI src/profile/winws2_language/options.py", "options": out}, sys.stdout, ensure_ascii=False, indent=1)
