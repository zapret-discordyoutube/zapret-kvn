using System.Text.Json.Nodes;
namespace Kvn.Routing;

/// One entry of the menu «Добавить параметр»: the text, the submenu it is under (foreign platforms) and the field it adds.
public sealed record AddEntry(string Text, string Submenu, SchemaField Field);

/// One group of a form: the choice of the object's kind (`type` / `action`), the fields shown now, and what can still be added.
public sealed record GroupLayout(int Index, string? Discriminator, IReadOnlyList<string> VariantValues, string? VariantCurrent, IReadOnlyList<SchemaField> Rows, IReadOnlyList<SchemaField> Hidden, string AddText, string Title);

/// The form of one native sing-box object (port of `ui/singbox/form.py`, without the widgets): the object's discriminators are choices, then only the fields that matter now: those already set in the JSON, those the core requires and a
/// few pinned by the catalog. Every other field the core accepts is one click away in «Добавить». A short form for the common case and the complete option set of the core when needed. The actions (switch the kind, remove a field,
/// add one) edit the object in place; the page only draws what `Build` says.
public sealed class FormModel(SingboxSchema schema, JsonObject node, JsonObject value, string context, IEnumerable<string>? hidden = null, bool locked = false)
{
    static readonly Dictionary<(string, int), string> GroupTitles = new() { [("rule", 0)] = "Условия", [("rule", 1)] = "Действие", [("dns_rule", 0)] = "Условия", [("dns_rule", 1)] = "Действие" };
    readonly HashSet<string> _hidden = (hidden ?? Array.Empty<string>()).ToHashSet(); readonly HashSet<string> _shownExtra = new();
    public JsonObject Value => value;
    public SingboxSchema Schema => schema;
    public string Context => context;
    public bool Locked => locked;
    public IReadOnlySet<string> ShownExtra => _shownExtra;
    /// The object has no known groups (a kind the core does not know): everything is shown as JSON.
    public bool Unknown { get; private set; }

    public sealed record Built(IReadOnlyList<GroupLayout> Groups, IReadOnlyList<string> UnknownKeys, bool Unknown);

    public Built Build()
    {
        var groups = schema.Groups(node, value); var layouts = new List<GroupLayout>(); Unknown = groups.Count == 0;
        if (groups.Count == 0) return new Built(layouts, value.Select(kv => kv.Key).ToList(), true);
        var discriminators = new Dictionary<string, string>();
        foreach (var g in groups.Where(g => g.Discriminator is not null)) { var current = value[g.Discriminator!]?.ToString(); discriminators[g.Discriminator!] = !string.IsNullOrEmpty(current) ? current : g.DefaultVariant ?? ""; }
        var pinned = Catalog.PinnedFields(context, discriminators); var known = new HashSet<string>();
        for (int index = 0; index < groups.Count; index++) { known.UnionWith(groups[index].Fields.Select(f => f.Name)); layouts.Add(BuildGroup(index, groups[index], pinned, groups.Count > 1)); }
        return new Built(layouts, value.Select(kv => kv.Key).Where(k => !known.Contains(k)).ToList(), false);
    }

    GroupLayout BuildGroup(int index, FieldGroup group, List<string> pinned, bool titled)
    {
        string? variantCurrent = null; var variantValues = new List<string>(); string? key = null;
        if (group.Discriminator is { } d && !_hidden.Contains(d))
        {
            key = d; variantValues = (group.Variants ?? Array.Empty<string>()).ToList(); var cur = value[d]?.ToString(); variantCurrent = !string.IsNullOrEmpty(cur) ? cur : group.DefaultVariant;
            if (variantCurrent is not null && !variantValues.Contains(variantCurrent)) variantValues.Add(variantCurrent);
            variantCurrent ??= variantValues.FirstOrDefault();   // a combo box with items shows the first one when nothing was chosen
        }
        var order = pinned.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i); var visible = new List<SchemaField>(); var hiddenFields = new List<SchemaField>();
        foreach (var item in group.Fields)
        {
            if (item.Name == group.Discriminator || _hidden.Contains(item.Name) || item.Shape.Kind == "const") continue;
            if (value.ContainsKey(item.Name) || item.Required || order.ContainsKey(item.Name) || _shownExtra.Contains(item.Name)) visible.Add(item); else hiddenFields.Add(item);
        }
        // a stable sort: pinned fields first in their own order, the rest keep the schema's order
        var sorted = visible.Select((f, i) => (f, i)).OrderBy(x => order.TryGetValue(x.f.Name, out var o) ? o : order.Count).ThenBy(x => x.i).Select(x => x.f).ToList();
        string addText = (context is "rule" or "dns_rule" or "headless") && index == 0 ? "Добавить условие" : "Добавить параметр";
        return new GroupLayout(index, key, variantValues, variantCurrent, sorted, locked ? new List<SchemaField>() : hiddenFields, addText, titled && GroupTitles.TryGetValue((context, index), out var title) ? title : "");
    }

    /// The entries of the menu «Добавить»: the common conditions first, the rest by label, other platforms last in a submenu; a deprecated field is not offered (except under other platforms).
    public static List<AddEntry> AddEntries(IEnumerable<SchemaField> fields)
    {
        var byName = fields.ToDictionary(f => f.Name); var common = Catalog.CommonMatchFields.Where(byName.ContainsKey).ToList();
        var rest = byName.Keys.Where(n => !common.Contains(n) && !Catalog.ForeignPlatformFields.Contains(n)).OrderBy(n => Catalog.FieldLabel(n).ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var foreign = byName.Keys.Where(Catalog.ForeignPlatformFields.Contains).OrderBy(n => n, StringComparer.Ordinal).ToList(); var entries = new List<AddEntry>();
        foreach (var name in common.Concat(rest).Concat(foreign))
        {
            var item = byName[name]; if (item.Shape.Deprecated && !foreign.Contains(name)) continue;
            var label = Catalog.FieldLabel(name); entries.Add(new AddEntry(label == name ? label : $"{label}  ·  {name}", foreign.Contains(name) ? "Другие платформы" : "", item));
        }
        return entries;
    }

    // ---- actions ----
    /// The kind of the object was changed (`type` / `action`): the fields the new kind does not accept are dropped. False = nothing to do.
    public bool SwitchVariant(string key, string newValue)
    {
        if (newValue is null || value[key]?.ToString() == newValue) return false;
        value[key] = newValue; var accepted = schema.Fields(node, value).Keys.ToHashSet();
        foreach (var name in value.Select(kv => kv.Key).ToList()) if (!accepted.Contains(name)) value.Remove(name);
        _shownExtra.Clear(); return true;
    }

    /// «Убрать параметр». True when the field existed (the object changed).
    public bool Remove(string name) { _shownExtra.Remove(name); bool existed = value.ContainsKey(name); value.Remove(name); return existed; }

    /// An added parameter: its default is written when it has one, and it stays on the form until the person removes it.
    public bool AddField(SchemaField field)
    {
        var def = SchemaEditing.DefaultValue(field); if (def is not null) value[field.Name] = def; _shownExtra.Add(field.Name); return def is not null;
    }
}
