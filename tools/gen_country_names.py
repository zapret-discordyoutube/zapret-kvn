"""Generate src/Kvn.Services/Servers/CountryNames.cs from the Python table (xray_fluent/profiles/country_names.py), so the two apps name the countries alike. Run:  python3 tools/gen_country_names.py"""
import importlib.util, os, sys
from pathlib import Path
ROOT = Path(os.environ.get("KVN_PY_ROOT", "/root/zapret-kvn/windows")); spec = importlib.util.spec_from_file_location("country_names", ROOT / "xray_fluent" / "profiles" / "country_names.py")
mod = importlib.util.module_from_spec(spec); spec.loader.exec_module(mod)
rows = ",\n".join(f'        ["{k}"] = "{v}"' for k, v in mod._NAMES.items())
out = Path(__file__).resolve().parent.parent / "src" / "Kvn.Services" / "Servers" / "CountryNames.cs"
out.write_text(f'''namespace Kvn.Services.Servers;

/// Country names for the group headers of the server list («Германия» for DE). Generated from the Python table by tools/gen_country_names.py: do not edit by hand.
public static class CountryNames
{{
    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {{
{rows},
    }};

    /// An unknown code is shown as it is, an empty one as «Страна не определена».
    public static string Title(string? code) {{ var v = (code ?? "").Trim().ToUpperInvariant(); return v.Length == 0 ? "Страна не определена" : Names.TryGetValue(v, out var n) ? n : v; }}
}}
''', encoding="utf-8")
print(len(mod._NAMES), "countries")
