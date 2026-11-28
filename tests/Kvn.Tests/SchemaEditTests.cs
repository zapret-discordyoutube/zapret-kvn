using System.Text.Json.Nodes;
using Kvn.Routing;
using Xunit;
namespace Kvn.Tests;

/// Parity with the REAL structured editor of the Python app, run headless (tools/golden_schema_edit.py): which editor each field of the real schema gets, how typed text becomes a JSON value, what each editor writes into the
/// object, how the form of every object of the real template is laid out and how its actions rewrite the object.
public class SchemaEditTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");
    static readonly SingboxSchema Schema = SingboxSchema.Load(Path.Combine(Dir, "singbox-schema.json"));
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "schema-edit.golden.json")))!;
    static IEnumerable<JsonObject> Items(string key) => ((JsonArray)Golden[key]!).Cast<JsonObject>();
    static void Same(JsonNode? want, JsonNode? got, string where) => Assert.True(SchemaEditing.PyEquals(want, got), $"{where}\nPython: {want?.ToJsonString()}\nC#:     {got?.ToJsonString()}");

    static Shape ShapeOf(JsonNode? n)
    {
        var o = (JsonObject)n!; var alts = ((JsonArray)o["alternatives"]!).Select(ShapeOf).ToList();
        return new Shape(o["kind"]!.ToString(), ((JsonArray)o["enum"]!).Select(x => x?.DeepClone()).ToList(), o["tag_ref"]?.ToString(), Listable: o["listable"]!.GetValue<bool>(), Item: o["item"] is null ? null : ShapeOf(o["item"]), Alternatives: alts,
            Node: o["has_node"]!.GetValue<bool>() ? new JsonObject { ["properties"] = new JsonObject { ["a"] = new JsonObject { ["type"] = "string" } } } : null);
    }
    static Shape S(string kind, params Shape[] alts) => new(kind, Alternatives: alts.Length > 0 ? alts : null);
    static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["int"] = S("int"), ["duration"] = S("duration"), ["string"] = S("string"), ["enum-int"] = new Shape("enum", new JsonNode?[] { 1, 2, 3 }), ["enum-str"] = new Shape("enum", new JsonNode?[] { "a", "b" }),
        ["union-int-str"] = S("union", S("int"), S("string")), ["union-bool-str"] = S("union", S("bool"), S("string")),
        ["union-str-obj"] = S("union", S("string"), new Shape("object", Node: new JsonObject { ["required"] = new JsonArray("server"), ["properties"] = new JsonObject { ["server"] = new JsonObject { ["type"] = "string" } } })),
    };
    static bool AsListContains(JsonNode? existing, JsonNode? value) => SchemaEditing.AsList(existing).Any(x => SchemaEditing.PyEquals(x, value));
    static JsonObject OwnerOf(JsonNode? existing, string key) => existing is null ? new JsonObject() : new JsonObject { [key] = existing.DeepClone() };

    [Fact]
    public void Every_field_of_the_real_schema_gets_the_same_kind_of_editor_as_in_Python()
    {
        var names = new Dictionary<string, EditorKind> { ["BoolEditor"] = EditorKind.Bool, ["EnumEditor"] = EditorKind.Enum, ["TagEditor"] = EditorKind.Tag, ["TextEditor"] = EditorKind.Text, ["ListEditor"] = EditorKind.List, ["ChoiceListEditor"] = EditorKind.ChoiceList, ["JsonEditor"] = EditorKind.Json,
            ["NestedListEditor"] = EditorKind.NestedList, ["ObjectEditor"] = EditorKind.Object, ["UnionEditor"] = EditorKind.Union, ["RECURSION"] = EditorKind.Union };   // the Python union editor of a plain string and an object builds itself forever (masquerade): the port gives the union editor
        int checkedCount = 0;
        foreach (var k in Items("kinds"))
        {
            var shape = k["shape"] is JsonObject ? ShapeOf(k["shape"]) : new Shape("array", Item: new Shape("object", Node: new JsonObject { ["properties"] = new JsonObject { ["a"] = new JsonObject { ["type"] = "string" } } }));
            var (kind, _) = SchemaEditing.KindFor(shape, k["name"]!.ToString(), canOpenList: true);   // the Python form context always had an open_list callback
            Assert.True(names[k["editor"]!.ToString()] == kind, $"{k["name"]} {k["shape"]?.ToJsonString()}: Python {k["editor"]}, C# {kind}"); checkedCount++;
        }
        Assert.True(checkedCount > 700, checkedCount.ToString());
    }

    [Fact]
    public void Typed_text_becomes_the_same_JSON_value_or_the_same_refusal_as_in_Python()
    {
        foreach (var c in Items("converts"))
        {
            var (value, error) = SchemaEditing.ConvertScalar(c["text"]!.ToString(), Shapes[c["shape"]!.ToString()]); var where = $"{c["shape"]} «{c["text"]}»";
            if (c["ok"]!.GetValue<bool>()) { Assert.True(error is null, $"{where}: refused ({error}) but Python took it"); Same(c["value"], value, where); }
            else Assert.True(error is not null && (error.Contains("длительность") ? "duration" : "int") == (c["error"]!.ToString() == "int" ? "int" : "duration"), $"{where}: Python refused ({c["error"]}), C# {(error ?? "took " + value?.ToJsonString())}");
        }
    }

    [Fact]
    public void The_editors_write_the_same_object_and_say_the_same_error_as_the_real_Python_editors()
    {
        foreach (var c in Items("text_commits"))
        {
            var owner = OwnerOf(c["existing"], "k"); var error = SchemaEditing.CommitText(owner, "k", Shapes[c["shape"]!.ToString()], c["text"]!.ToString(), out _); var where = $"text {c["shape"]} «{c["text"]}» over {c["existing"]}";
            Same(c["owner"], owner, where); Assert.True(c["error"]?.ToString() == error, $"{where}: error Python «{c["error"]}», C# «{error}»");
        }
        var listShapes = new Dictionary<string, Shape> { ["str"] = new("string", Listable: true, Item: S("string")), ["int"] = new("int", Listable: true, Item: S("int")), ["dur"] = new("duration", Listable: true, Item: S("duration")), ["union"] = new("union", Listable: true, Item: S("union", S("int"), S("string"))) };
        int refused = 0;
        foreach (var c in Items("list_commits"))
        {
            var owner = OwnerOf(c["existing"], c["field"]!.ToString()); var error = SchemaEditing.CommitList(owner, c["field"]!.ToString(), listShapes[c["shape"]!.ToString()], c["text"]!.ToString(), out _); var where = $"list {c["shape"]}/{c["field"]} «{c["text"]}» over {c["existing"]?.ToJsonString()}";
            Same(c["owner"], owner, where); Assert.True(c["error"]?.ToString() == error, $"{where}: error Python «{c["error"]}», C# «{error}»"); if (error is not null) refused++;
        }
        Assert.True(refused > 100, refused.ToString());
        var enumList = new Shape("enum", new JsonNode?[] { "tcp", "udp", "icmp" }, Listable: true, Item: new Shape("enum", new JsonNode?[] { "tcp", "udp", "icmp" }));
        foreach (var c in Items("choice_commits"))
        {
            var owner = OwnerOf(c["existing"], "network"); var choices = SchemaEditing.ChoiceValues(enumList, _ => Array.Empty<string>(), owner["network"]); var pick = ((JsonArray)c["pick"]!).Select(x => x!.ToString()).ToHashSet();
            Assert.Equal(((JsonArray)c["values"]!).Select(x => x!.ToString()), choices.Select(x => x!.ToString())); // every click commits (the real check boxes do): the boxes are set one after the other, and only a box that really changes commits
            var on = choices.Select(v => AsListContains(c["existing"], v)).ToList();
            for (int i = 0; i < choices.Count; i++) { bool want = pick.Contains(choices[i]!.ToString()); if (want == on[i]) continue; on[i] = want; SchemaEditing.CommitChoices(owner, "network", enumList, choices.Where((_, k) => on[k]).ToList()); }
            Same(c["owner"], owner, $"choices {c["pick"]} over {c["existing"]}");
        }
        foreach (var c in Items("json_commits"))
        {
            var owner = OwnerOf(c["existing"], "k"); var error = SchemaEditing.CommitJson(owner, "k", c["text"]!.ToString(), out _); var where = $"json «{c["text"]}»";
            Same(c["owner"], owner, where); Assert.True((c["error"] is null) == (error is null), $"{where}: Python «{c["error"]}», C# «{error}»");   // the wording of a parser's complaint belongs to the parser; that there is one, and the line, are checked
            if (error is not null) Assert.EndsWith(c["error"]!.ToString()[c["error"]!.ToString().LastIndexOf("(строка")..], error);
        }
    }

    [Fact]
    public void Union_switch_store_list_and_write_equal_Python()
    {
        JsonObject Req(params string[] names) => new() { ["required"] = new JsonArray(names.Select(n => (JsonNode?)n).ToArray()), ["properties"] = new JsonObject() };
        var unions = new Dictionary<string, Shape> { ["one-required"] = new("union", Alternatives: new[] { S("string"), new Shape("object", Node: Req("server")) }), ["two-required"] = new("union", Alternatives: new[] { S("string"), new Shape("object", Node: Req("a", "b")) }), ["no-required"] = new("union", Alternatives: new[] { S("string"), new Shape("object", Node: new JsonObject { ["properties"] = new JsonObject() }) }) };
        foreach (var c in Items("union_switches")) { var owner = OwnerOf(c["existing"], "k"); SchemaEditing.UnionSwitch(owner, "k", unions[c["union"]!.ToString()]); Same(c["owner"], owner, $"union {c["union"]} over {c["existing"]?.ToJsonString()}"); }
        foreach (var c in Items("store"))
        {
            var owner = OwnerOf(c["previous"], "k"); SchemaEditing.StoreList(owner, "k", ((JsonArray)c["items"]!).Select(x => x?.DeepClone()).ToList(), new Shape("string", Listable: c["listable"]!.GetValue<bool>())); Same(c["owner"], owner, $"store {c["previous"]?.ToJsonString()} <- {c["items"]}");
        }
        foreach (var c in Items("writes"))
        {
            var owner = OwnerOf(c["existing"], "k"); var changed = SchemaEditing.Write(owner, "k", c["value"]?.DeepClone()); var where = $"write {c["value"]?.ToJsonString()} over {c["existing"]?.ToJsonString()}"; Same(c["owner"], owner, where); Assert.True(c["changed"]!.GetValue<bool>() == changed, where + ": changed flag");
        }
    }

    static JsonObject NodeFor(string context)
    {
        JsonObject ItemOf(JsonObject parent, string key) => Schema.Resolve(Schema.Resolve(((JsonObject)parent["properties"]!)[key]!)["items"]);
        return context switch
        {
            "rule" => ItemOf(Schema.Section("route"), "rules"), "dns_rule" => ItemOf(Schema.Section("dns"), "rules"), "dns_server" => ItemOf(Schema.Section("dns"), "servers"), "rule_set" => ItemOf(Schema.Section("route"), "rule_set"),
            "outbound" => Schema.ArrayItem("outbounds"), "inbound" => Schema.ArrayItem("inbounds"), "route" or "dns" or "log" or "experimental" => Schema.Section(context), _ => throw new ArgumentException(context),
        };
    }

    [Fact]
    public void The_form_of_every_real_object_shows_the_same_rows_menu_choices_and_unknown_fields_as_the_Python_form()
    {
        int forms = 0, menus = 0;
        foreach (var f in Items("forms"))
        {
            var context = f["context"]!.ToString(); var value = (JsonObject)f["value"]!.DeepClone(); var hidden = ((JsonArray?)f["hidden"])?.Select(x => x!.ToString()).ToList(); var model = new FormModel(Schema, NodeFor(context), value, context, hidden, f["locked"]?.GetValue<bool>() ?? false);
            if (f["shown"] is JsonArray shown) foreach (var name in shown) model.AddField(new SchemaField(name!.ToString(), new Shape("any")));
            var built = model.Build(); var where = $"{context} {f["value"]?.ToJsonString()[..Math.Min(80, f["value"]!.ToJsonString().Length)]}";
            Assert.Equal(((JsonArray)f["rows"]!).Select(x => x!.ToString()), built.Groups.SelectMany(g => g.Rows.Select(r => r.Name)));
            var adds = ((JsonArray)f["adds"]!).Cast<JsonObject>().ToList(); var gotAdds = built.Groups.Where(g => g.Hidden.Count > 0).ToList(); Assert.True(adds.Count == gotAdds.Count, $"{where}: {adds.Count} menus, C# {gotAdds.Count}");
            for (int i = 0; i < adds.Count; i++)
            {
                Assert.Equal(adds[i]["index"]!.GetValue<int>(), gotAdds[i].Index); Assert.Equal(adds[i]["text"]!.ToString(), gotAdds[i].AddText); Assert.Equal(((JsonArray)adds[i]["fields"]!).Select(x => x!.ToString()), gotAdds[i].Hidden.Select(h => h.Name));
                var entries = FormModel.AddEntries(gotAdds[i].Hidden); var want = ((JsonArray)adds[i]["entries"]!).Cast<JsonArray>().ToList(); Assert.Equal(want.Count, entries.Count);
                for (int k = 0; k < want.Count; k++) { Assert.Equal(want[k][0]!.ToString(), entries[k].Text); Assert.Equal(want[k][1]!.ToString(), entries[k].Submenu); }
                menus++;
            }
            var variants = ((JsonArray)f["variant"]!).Cast<JsonObject>().ToList(); var gotVariants = built.Groups.Where(g => g.Discriminator is not null).ToList(); Assert.Equal(variants.Count, gotVariants.Count);
            for (int i = 0; i < variants.Count; i++) { Assert.Equal(variants[i]["key"]!.ToString(), gotVariants[i].Discriminator); Assert.True(((JsonArray)variants[i]["values"]!).Select(x => x!.ToString()).SequenceEqual(gotVariants[i].VariantValues), $"{where}: variant values"); Assert.True(variants[i]["current"]?.ToString() == gotVariants[i].VariantCurrent, $"{where}: current variant Python «{variants[i]["current"]}», C# «{gotVariants[i].VariantCurrent}»"); }
            var unknown = ((JsonArray)f["unknown"]!).Cast<JsonArray>().SelectMany(a => a.Select(x => x!.ToString())).ToList(); Assert.Equal(unknown, built.UnknownKeys);
            Same(f["result"], value, where + " (building must not change the object)"); forms++;
        }
        Assert.True(forms >= 60 && menus >= 40, $"{forms} forms, {menus} menus");
    }

    [Fact]
    public void Switching_the_kind_removing_and_adding_a_field_rewrite_the_object_like_the_Python_form()
    {
        int switched = 0, removed = 0, added = 0;
        foreach (var a in Items("actions"))
        {
            var context = a["context"]!.ToString(); var value = (JsonObject)a["start"]!.DeepClone(); var model = new FormModel(Schema, NodeFor(context), value, context); var where = $"{context} {a["action"]} {a["key"] ?? a["name"]}";
            switch (a["action"]!.ToString())
            {
                case "switch": model.SwitchVariant(a["key"]!.ToString(), a["to"]!.ToString()); switched++; break;
                case "remove": model.Remove(a["name"]!.ToString()); removed++; break;
                default:
                    var field = Schema.Fields(NodeFor(context), value)[a["name"]!.ToString()]; model.AddField(field); added++;
                    Same(a["default"], SchemaEditing.DefaultValue(field), where + ": default"); break;
            }
            Same(a["result"], value, where); if (a["shown_extra"] is JsonArray se) Assert.Equal(se.Select(x => x!.ToString()), model.ShownExtra.Order());
        }
        Assert.True(switched > 30 && removed > 20 && added > 100, $"{switched} switches, {removed} removals, {added} additions");
    }
}
