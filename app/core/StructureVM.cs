using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Kvn.Routing;
using Kvn.Services;
namespace Kvn.Core;

/// One choice of a list of check boxes (enum values or tags).
public sealed class ChoiceBox(FieldRow owner, JsonNode? value, string label, bool on) : Obs
{
    bool _on = on;
    public string Label { get; } = label; public JsonNode? Value { get; } = value;
    public bool IsChecked { get => _on; set { if (Set(ref _on, value)) owner.ChoiceToggled(); } }
}

/// One parameter of a form: its label and the editor it gets (the page draws the controls that fit `Kind`); every commit goes through `SchemaEditing`, so what lands in the user's JSON is what the Python app writes.
public sealed class FieldRow : Obs
{
    readonly FormVM _form; readonly SchemaField _field; readonly Shape _shape; string _text = "", _error = ""; bool _bool; string? _selected; bool _refreshing;
    public FieldRow(FormVM form, SchemaField field)
    {
        _form = form; _field = field; var (kind, shape) = SchemaEditing.KindFor(field.Shape, field.Name, false); Kind = kind; _shape = shape; Name = field.Name; Label = Catalog.FieldLabel(field.Name) + (field.Shape.Deprecated ? " (устарело)" : "");
        Removable = !field.Required && !form.Model.Locked; Editable = !form.Model.Locked;
        if (Kind == EditorKind.Union) { _unionObject = field.Shape.Alts.FirstOrDefault(a => a.Kind == "object"); var scalar = field.Shape.Alts.FirstOrDefault(a => a.Kind != "object"); _unionScalar = scalar is null ? null : scalar.Kind != "string" || scalar.TagRef is not null ? scalar : field.Shape; }
        Load();
        RemoveCmd = new Cmd(() => _form.RemoveField(Name));
    }
    public string Name { get; } public string Label { get; } public EditorKind Kind { get; } public bool Removable { get; } public bool Editable { get; } public Cmd RemoveCmd { get; }
    public bool IsBool => Kind == EditorKind.Bool; public bool IsPick => Kind is EditorKind.Enum or EditorKind.Tag; public bool IsText => Kind == EditorKind.Text;
    public bool IsMulti => Kind is EditorKind.List or EditorKind.Json or EditorKind.NestedList; public bool IsChoices => Kind == EditorKind.ChoiceList;
    public string Hint => Kind switch { EditorKind.Json or EditorKind.Object or EditorKind.Union or EditorKind.NestedList => "значение в формате JSON", EditorKind.List => "по одному значению на строку", _ => _shape.Kind == "duration" ? "например 300ms, 5s, 1m" : _shape.Kind == "int" ? "число" : "" };
    public ObservableCollection<string> Options { get; } = new(); readonly List<JsonNode?> _optionValues = new();
    /// The nested form of an object field (`ObjectEditor` of the Python app: an indented sub-form) or of the object side of a «string | object» field. It edits the very object of the user's JSON; an empty pinned object stays detached until the first real edit,
    /// so showing it never adds `{}` to the JSON.
    public FormVM? Nested { get; private set; }
    public bool IsObject => Kind == EditorKind.Object; public bool IsUnion => Kind == EditorKind.Union;
    /// Union: the short form (a string or a tag) is on screen, not the object.
    public bool UnionShort => IsUnion && Nested is null;
    /// Union: is the short form a tag (a list to pick from) or plain text.
    public bool UnionShortIsTag => UnionShort && UnionScalarShape.Kind == "string" && UnionScalarShape.TagRef is not null;
    Shape? _unionScalar, _unionObject;
    Shape UnionScalarShape => _unionScalar ?? _field.Shape;
    /// The body of a union was replaced (short <-> detailed): the page draws the row's editor again.
    public event Action? BodyChanged;
    public Cmd SwitchUnionCmd => new(() => { SchemaEditing.UnionSwitch(_form.Model.Value, Name, _field.Shape); _form.Changed(); Load(); BodyChanged?.Invoke(); });
    public bool CanSwitchUnion => IsUnion && _unionObject is not null && _unionScalar is not null && Editable;
    public ObservableCollection<ChoiceBox> Choices { get; } = new();
    public bool BoolValue { get => _bool; set { if (_refreshing || !Set(ref _bool, value)) return; _form.Write(Name, JsonValue.Create(value)); } }
    public string? SelectedOption { get => _selected; set { if (_refreshing || !Set(ref _selected, value)) return; var i = value is null ? -1 : Options.IndexOf(value); if (i >= 0) _form.Write(Name, _optionValues[i]?.DeepClone()); } }
    public string Text { get => _text; set => Set(ref _text, value); }
    public string Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;

    JsonNode? Current => _form.Model.Value.TryGetPropertyValue(Name, out var v) ? v : null;
    static string Show(JsonNode? v) => v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString() ?? "";

    /// Reads the object into the controls.
    public void Load()
    {
        _refreshing = true;
        try
        {
            var current = Current;
            switch (Kind)
            {
                case EditorKind.Bool: _bool = current is JsonValue b && b.TryGetValue<bool>(out var on) && on; Raise(nameof(BoolValue)); break;
                case EditorKind.Enum:
                {
                    var values = _field.Shape.EnumValues.Select(v => v?.DeepClone()).ToList(); if (current is not null && !values.Any(v => SchemaEditing.PyEquals(v, current))) values.Add(current.DeepClone());
                    SetOptions(values, v => Catalog.EnumLabel(Name, v?.ToString() ?? ""), current); break;
                }
                case EditorKind.Tag: LoadTag(_field.Shape, current); break;
                case EditorKind.Object: BuildNested(current, _field.Shape); break;
                case EditorKind.Union:
                    if (current is JsonObject || _unionScalar is null) BuildNested(current, _unionObject ?? _field.Shape);
                    else { Nested = null; var scalar = UnionScalarShape; if (scalar.Kind == "string" && scalar.TagRef is not null) LoadTag(scalar, current); else Text = current is null ? "" : Show(current); }
                    Raise(nameof(Nested), nameof(UnionShort), nameof(UnionShortIsTag), nameof(CanSwitchUnion)); break;
                case EditorKind.Text: Text = current is null ? "" : Show(current); break;
                case EditorKind.List: Text = string.Join("\n", SchemaEditing.AsList(current).Select(Show)); break;
                case EditorKind.ChoiceList:
                {
                    Choices.Clear(); var all = SchemaEditing.ChoiceValues(_shape, t => RouteDocument.Tags(_form.Document, t), current); var item = _shape.Item ?? _shape;
                    foreach (var v in all) Choices.Add(new ChoiceBox(this, v, item.TagRef == "outbound" ? Catalog.OutboundLabel(v?.ToString() ?? "") : Catalog.EnumLabel(Name, v?.ToString() ?? ""), SchemaEditing.AsList(current).Any(x => SchemaEditing.PyEquals(x, v)))); break;
                }
                default: Text = current is null ? "" : current.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }); break;
            }
        }
        finally { _refreshing = false; }
    }

    void LoadTag(Shape shape, JsonNode? current)
    {
        var known = RouteDocument.Tags(_form.Document, shape.TagRef ?? ""); var values = known.Select(t => (JsonNode?)JsonValue.Create(t)).ToList();
        if (current is JsonValue cv && cv.TryGetValue<string>(out var cs) && cs.Length > 0 && !known.Contains(cs)) values.Add(JsonValue.Create(cs));
        SetOptions(values, v => { var t = v?.ToString() ?? ""; return shape.TagRef == "outbound" ? Catalog.OutboundLabel(t) : known.Contains(t) ? t : $"{t} — нет такого тега"; }, current);
    }

    void BuildNested(JsonNode? current, Shape shape)
    {
        var obj = current as JsonObject ?? new JsonObject(); if (shape.Node is null) { Nested = null; return; }
        Nested = new FormVM(_form.Model.Schema, shape.Node, obj, Name, _form.Document, () => { if (!ReferenceEquals(Current, obj)) _form.Model.Value[Name] = obj; _form.Changed(); }, locked: _form.Model.Locked); Raise(nameof(Nested));
    }

    void SetOptions(List<JsonNode?> values, Func<JsonNode?, string> label, JsonNode? current)
    {
        Options.Clear(); _optionValues.Clear(); foreach (var v in values) { _optionValues.Add(v); Options.Add(label(v)); }
        var at = current is null ? -1 : _optionValues.FindIndex(v => SchemaEditing.PyEquals(v, current)); _selected = at >= 0 ? Options[at] : null; Raise(nameof(SelectedOption));
    }

    /// The person left the field (or pressed Enter): the text becomes the value, or the reason it cannot is shown under the field.
    public void Commit()
    {
        string? error; bool changed;
        switch (Kind)
        {
            case EditorKind.Text: error = SchemaEditing.CommitText(_form.Model.Value, Name, _field.Shape, Text, out changed); break;
            case EditorKind.Union when Nested is null: error = SchemaEditing.CommitText(_form.Model.Value, Name, UnionScalarShape, Text, out changed); break;
            case EditorKind.List: error = SchemaEditing.CommitList(_form.Model.Value, Name, _shape, Text, out changed); if (error is null) Load(); break;
            default: error = SchemaEditing.CommitJson(_form.Model.Value, Name, Text, out changed); break;
        }
        Error = error ?? ""; if (changed) _form.Changed();
    }

    internal void ChoiceToggled() { if (_refreshing) return; SchemaEditing.CommitChoices(_form.Model.Value, Name, _shape, Choices.Where(c => c.IsChecked).Select(c => c.Value).ToList()); _form.Changed(); }
}

/// One group of the form (a rule has two: the conditions and the action): the choice of the object's kind, the parameters shown, and the menu of those that can still be added.
public sealed class GroupVM : Obs
{
    readonly FormVM _form; readonly GroupLayout _layout; bool _refreshing; string? _variant;
    public GroupVM(FormVM form, GroupLayout layout)
    {
        _form = form; _layout = layout; Title = layout.Title; Rows = new ObservableCollection<FieldRow>(layout.Rows.Select(r => new FieldRow(form, r)));
        HasChoice = layout.Discriminator is not null; ChoiceLabel = layout.Discriminator is null ? "" : Catalog.FieldLabel(layout.Discriminator);
        foreach (var v in layout.VariantValues) VariantLabels.Add(Catalog.EnumLabel(layout.Discriminator ?? "", v)); _refreshing = true; _variant = layout.VariantCurrent is null ? null : VariantLabels.ElementAtOrDefault(layout.VariantValues.ToList().IndexOf(layout.VariantCurrent)); _refreshing = false;
        AddText = layout.AddText; Entries = FormModel.AddEntries(layout.Hidden); CanAdd = Entries.Count > 0 && !form.Model.Locked; Enabled = !form.Model.Locked;
    }
    public string Title { get; } public bool HasTitle => Title.Length > 0; public bool HasChoice { get; } public string ChoiceLabel { get; } public bool Enabled { get; }
    public ObservableCollection<string> VariantLabels { get; } = new(); public ObservableCollection<FieldRow> Rows { get; }
    public string? Variant { get => _variant; set { if (_refreshing || !Set(ref _variant, value)) return; var i = value is null ? -1 : VariantLabels.IndexOf(value); if (i >= 0) _form.SwitchVariant(_layout.Discriminator!, _layout.VariantValues[i]); } }
    public string AddText { get; } public IReadOnlyList<AddEntry> Entries { get; } public bool CanAdd { get; }
    public void Add(AddEntry entry) => _form.AddField(entry.Field);
}

/// The form of one native object (the page of an item): rebuilt after every action that changes its structure.
public sealed class FormVM : Obs
{
    readonly Action _changed;
    public FormVM(SingboxSchema schema, JsonObject node, JsonObject value, string context, JsonObject document, Action changed, IEnumerable<string>? hidden = null, bool locked = false, string? note = null)
    {
        Model = new FormModel(schema, node, value, context, hidden, locked); Document = document; _changed = changed; Note = note ?? ""; Rebuild();
    }
    public FormModel Model { get; } public JsonObject Document { get; } public string Note { get; } public bool HasNote => Note.Length > 0; public string Title { get; set; } = "";
    public ObservableCollection<GroupVM> Groups { get; } = new(); public ObservableCollection<FieldRow> Unknown { get; } = new();
    public bool UnknownKind { get; private set; }
    public void Changed() => _changed();
    /// The structure of the form changed (a kind was switched, a parameter added or removed): the page draws it again.
    public event Action? Rebuilt;

    public void Rebuild()
    {
        Groups.Clear(); Unknown.Clear(); var built = Model.Build(); UnknownKind = built.Unknown; Raise(nameof(UnknownKind));
        foreach (var g in built.Groups) Groups.Add(new GroupVM(this, g));
        foreach (var key in built.UnknownKeys) Unknown.Add(new FieldRow(this, new SchemaField(key, new Shape("any"))));
        Rebuilt?.Invoke();
    }
    public void Write(string name, JsonNode? value) { if (SchemaEditing.Write(Model.Value, name, value)) _changed(); }
    public void SwitchVariant(string key, string value) { if (Model.SwitchVariant(key, value)) { _changed(); Rebuild(); } }
    public void RemoveField(string name) { var existed = Model.Remove(name); Rebuild(); if (existed) _changed(); }
    public void AddField(SchemaField field) { var wrote = Model.AddField(field); Rebuild(); if (wrote) _changed(); }
}

public sealed record SectionChoice(string Key, string Title);

/// One row of the list of items of a section. Its texts are updated in place while the person edits: the list keeps its selection (replacing the row would clear it and close the form).
public sealed class ItemRow(int index, JsonObject item, string title, string sub, string note, string label) : Obs
{
    string _title = title, _sub = sub, _note = note, _label = label;
    public int Index { get; } = index; public JsonObject Item { get; } = item;
    public string Title { get => _title; private set => Set(ref _title, value); } public string Sub { get => _sub; private set => Set(ref _sub, value); }
    public string Note { get => _note; private set { if (Set(ref _note, value)) Raise(nameof(HasNote)); } } public string Label { get => _label; private set => Set(ref _label, value); }
    public bool HasNote => _note.Length > 0;
    public void Update(ItemRow fresh) { Title = fresh.Title; Sub = fresh.Sub; Note = fresh.Note; Label = fresh.Label; }
}

/// The structured routing pages (port of `ui/singbox/sections.py` and the session of `ui/singbox/session.py`): the sections of the sing-box JSON as lists of items, each item as a form built from the schema of the pinned core. Edits change a
/// working copy of the document; «Применить» saves it (and the connection restarts), «Отменить» goes back to the saved text. Opening a page never changes the user's JSON: a container such as `route` or `dns` is created on the first real edit.
public sealed class StructureVM : Obs
{
    sealed record Spec(string Key, string Title, string[] Path, string Context, Func<SingboxSchema, JsonObject> Node, string AddText, string EmptyText, string Noun, string Section);
    readonly RoutingConfig _cfg; readonly Func<IDialogs?> _dialogs; readonly Action<string> _toast; readonly Func<SingboxSchema?> _schemaLoader; SingboxSchema? _schema; JsonObject? _doc; string _saved = "", _notice = ""; int _section; ItemRow? _selected; FormVM? _form; bool _dirty;
    static JsonObject ItemOf(SingboxSchema s, string section, string key) => s.Resolve(s.Resolve(((JsonObject)s.Section(section)["properties"]!)[key]!)["items"]);
    static readonly Spec[] Specs =
    {
        new("rules", "Правила", new[] { "route", "rules" }, "rule", s => s.Definition("Rule"), "Добавить правило", "Правил нет — весь трафик уходит по «Если ничего не подошло».", "правило", ""),
        new("rule_sets", "Наборы правил", new[] { "route", "rule_set" }, "rule_set", s => s.Definition("RuleSet"), "Добавить набор", "Наборов нет.", "набор", ""),
        new("dns_servers", "DNS: серверы", new[] { "dns", "servers" }, "dns_server", s => s.Definition("DNSServer"), "Добавить сервер", "Серверов нет.", "сервер", "dns.servers"),
        new("dns_rules", "DNS: правила", new[] { "dns", "rules" }, "dns_rule", s => s.Definition("DNSRule"), "Добавить правило", "Правил DNS нет — все запросы идут на «final».", "правило", ""),
        new("outbounds", "Исходящие", new[] { "outbounds" }, "outbound", s => s.ArrayItem("outbounds"), "Добавить outbound", "Outbound'ов нет — ядро отправит всё напрямую.", "outbound", "outbounds"),
        new("endpoints", "Endpoints", new[] { "endpoints" }, "endpoint", s => s.ArrayItem("endpoints"), "Добавить endpoint", "Endpoints нет.", "endpoint", ""),
        new("inbounds", "Входящие", new[] { "inbounds" }, "inbound", s => s.ArrayItem("inbounds"), "Добавить inbound", "Входящих нет — режим TUN не запустится.", "inbound", ""),
    };
    public StructureVM(RoutingConfig cfg, Func<IDialogs?> dialogs, Action<string> toast, Func<SingboxSchema?> schemaLoader) { _cfg = cfg; _dialogs = dialogs; _toast = toast; _schemaLoader = schemaLoader; Sections = new(Specs.Select(s => new SectionChoice(s.Key, s.Title)).Append(new SectionChoice("general", "Общие параметры"))); ApplyCmd = new Cmd(Apply); RevertCmd = new Cmd(Revert); RemoveCmd = new Cmd(Remove); UpCmd = new Cmd(() => Move(-1)); DownCmd = new Cmd(() => Move(1)); }

    public ObservableCollection<SectionChoice> Sections { get; }
    public ObservableCollection<ItemRow> Items { get; } = new();
    public Cmd ApplyCmd { get; } public Cmd RevertCmd { get; } public Cmd RemoveCmd { get; } public Cmd UpCmd { get; } public Cmd DownCmd { get; }
    public string Notice { get => _notice; private set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
    public bool HasNotice => _notice.Length > 0;
    public bool Dirty { get => _dirty; private set { if (Set(ref _dirty, value)) { Raise(nameof(Status)); } } }
    public string Status => _dirty ? "Есть неприменённые изменения" : "Всё сохранено";
    public int SectionIndex { get => _section; set { if (Set(ref _section, value)) { Raise(nameof(IsGeneral)); Raise(nameof(IsList)); Raise(nameof(AddText)); Raise(nameof(EmptyText)); Refresh(); } } }
    public bool IsGeneral => Sections[Math.Clamp(_section, 0, Sections.Count - 1)].Key == "general"; public bool IsList => !IsGeneral;
    Spec? Current => IsGeneral ? null : Specs[_section];
    public string AddText => Current?.AddText ?? ""; public string EmptyText => Current?.EmptyText ?? "";
    public ItemRow? Selected { get => _selected; set { if (Set(ref _selected, value)) { OpenSelected(); Raise(nameof(HasSelected)); Raise(nameof(NoSelection)); } } }
    public bool HasSelected => _selected is not null; public bool NoSelection => _selected is null;
    public FormVM? Form { get => _form; private set { _form = value; Raise(); Raise(nameof(HasForm)); } }
    public bool HasForm => _form is not null;
    public bool SchemaMissing => _schema is null;
    public ObservableCollection<FormVM> GeneralForms { get; } = new();
    /// «Если ничего не подошло» (`route.final`): the outbound that gets everything no rule matched. It sits under the list of rules, where the Python app had it; it was hidden from the general form of the route and drawn nowhere in the new app until 2026-12-02.
    public FormVM? FinalForm { get; private set; } public bool HasFinal => FinalForm is not null;

    /// Loads the active config and the schema (when the page is opened).
    public void Reload()
    {
        _schema ??= _schemaLoader(); Raise(nameof(SchemaMissing));
        var (doc, text, notice) = _cfg.Load(); _doc = doc; _saved = doc is null ? "" : RouteDocument.Dump(doc); Notice = _schema is null ? "Схема ядра sing-box не найдена рядом с приложением: страницы структуры недоступны." : doc is null ? notice : "";
        Dirty = false; Refresh();
    }

    void MarkDirty() { Dirty = _doc is not null && RouteDocument.Dump(_doc) != _saved; if (Selected is { } row) RefreshRow(row); }

    void Refresh()
    {
        Items.Clear(); Selected = null; Form = null; GeneralForms.Clear();
        if (_doc is not null && _schema is not null)
        {
            if (IsGeneral) BuildGeneral();
            else { var spec = Specs[_section]; var items = RouteDocument.SectionItems(_doc, spec.Path); for (int i = 0; i < items.Count; i++) if (items[i] is JsonObject o) Items.Add(Row(spec, i, o)); }
        }
        BuildFinal(); Raise(nameof(FinalForm)); Raise(nameof(HasFinal));
        Raise(nameof(GeneralForms));   // after the forms exist: the page draws them on this, not on the index change (that one comes first)
    }

    ItemRow Row(Spec spec, int index, JsonObject item)
    {
        string title, sub; var note = spec.Section.Length > 0 ? RouteDocument.AppOwnedNote(spec.Section, item) : "";
        string S(string key) => item[key]?.ToString() ?? "";
        switch (spec.Key)
        {
            case "rules": title = Catalog.MatchSummary(item); sub = Catalog.ActionSummary(item); break;
            case "dns_rules": title = Catalog.MatchSummary(item); sub = Catalog.ActionSummary(item, dns: true); break;
            case "rule_sets":
            {
                var kind = S("type").Length > 0 ? S("type") : "inline"; var detail = kind switch { "local" => S("path"), "remote" => S("url"), _ => $"встроенных правил: {(item["rules"] as JsonArray)?.Count ?? 0}" };
                var tag = S("tag"); int uses = tag.Length > 0 ? StructuredSections.CountReferences(_doc, tag, item) : 0; title = tag.Length > 0 ? tag : "без тега"; sub = $"{(Catalog.TypeLabels.TryGetValue(kind, out var tl) ? tl : kind)} · {detail}" + (uses > 0 ? $" · используется: {uses}" : " · не используется"); break;
            }
            case "dns_servers": title = S("tag").Length > 0 ? S("tag") : "без тега"; sub = (S("type").Length > 0 ? S("type") : "?") + (S("server").Length > 0 ? " · " + S("server") : ""); break;
            case "outbounds": title = Catalog.OutboundLabel(S("tag").Length > 0 ? S("tag") : "без тега"); sub = (S("type").Length > 0 ? S("type") : "?") + (S("server").Length > 0 ? $" · {S("server")}:{S("server_port")}" : ""); break;
            default: title = S("tag").Length > 0 ? S("tag") : S("type").Length > 0 ? S("type") : "без тега"; sub = S("type").Length > 0 ? S("type") : "?"; break;
        }
        return new ItemRow(index, item, title, sub, note, spec.Key switch { "rules" => $"Правило {index + 1}", "dns_rules" => $"Правило DNS {index + 1}", _ => S("tag").Length > 0 ? S("tag") : spec.Title });
    }

    void RefreshRow(ItemRow row) { if (Current is { } spec) row.Update(Row(spec, row.Index, row.Item)); }

    void OpenSelected()
    {
        if (_selected is null || _schema is null || _doc is null || Current is not { } spec) { Form = null; return; }
        var locked = spec.Key == "outbounds" && _selected.Item["tag"]?.ToString() == "proxy";
        Form = new FormVM(_schema, spec.Node(_schema), _selected.Item, spec.Context, _doc, MarkDirty, locked: locked, note: spec.Section.Length > 0 ? RouteDocument.AppOwnedNote(spec.Section, _selected.Item) : null);
    }

    /// The form of the one field `route.final`: the same form of the schema as the general route form, with every other field hidden. A `route` that does not exist yet is created by the first edit; one that appeared meanwhile (a rule was added) takes the value instead of being replaced.
    void BuildFinal()
    {
        FinalForm = null; if (_schema is null || _doc is null || IsGeneral || Current?.Key != "rules") return;
        var node = _schema.Section("route"); var value = _doc["route"] as JsonObject ?? new JsonObject(); var doc = _doc;
        var hidden = _schema.Fields(node, value).Keys.Where(k => k != "final").ToList();
        FinalForm = new FormVM(_schema, node, value, "route", doc, () =>
        {
            if (doc["route"] is not JsonObject current) doc["route"] = value;
            else if (!ReferenceEquals(current, value)) { if (value["final"] is { } f) current["final"] = f.DeepClone(); else current.Remove("final"); }
            MarkDirty();
        }, hidden) { Title = "Если ничего не подошло" };
    }

    void BuildGeneral()
    {
        if (_schema is null || _doc is null) return;
        // containers are created only when something is really edited: the forms work on detached objects until then
        foreach (var (key, title, hidden) in new[] { ("route", "Маршрутизация", new[] { "rules", "rule_set", "final" }), ("dns", "DNS", new[] { "servers", "rules" }), ("log", "Журнал ядра", Array.Empty<string>()), ("experimental", "Experimental", Array.Empty<string>()) })
        {
            var existing = _doc[key] as JsonObject; var value = existing ?? new JsonObject(); var form = new FormVM(_schema, _schema.Section(key), value, key, _doc, () => { if (_doc[key] is not JsonObject) _doc[key] = value; MarkDirty(); }, hidden); form.Title = title; GeneralForms.Add(form);
        }
    }

    /// The kinds a new item of the section can be: the label and the factory (the page draws them as a menu).
    public List<(string Label, string Submenu, Func<JsonObject> Create)> AddOptions()
    {
        if (_schema is null || _doc is null || Current is not { } spec) return new();
        var doc = _doc; var result = new List<(string, string, Func<JsonObject>)>();
        switch (spec.Key)
        {
            case "rules": result.Add(("Правило ядра — все параметры", "", () => StructuredSections.NewRule(doc))); result.Add(("Логическое правило (И / ИЛИ)", "", () => StructuredSections.NewLogicalRule(doc))); break;
            case "dns_rules": result.Add(("Правило", "", () => StructuredSections.NewDnsRule(doc))); result.Add(("Логическое правило (И / ИЛИ)", "", () => StructuredSections.NewLogicalDnsRule(doc))); break;
            case "rule_sets": foreach (var (label, kind) in new[] { ("Локальный файл", "local"), ("По URL", "remote"), ("Встроенный", "inline") }) result.Add((label, "", () => StructuredSections.NewRuleSet(kind, doc))); break;
            case "dns_servers": foreach (var (l, sub) in StructuredSections.TypeOptions(_schema, spec.Node(_schema), StructuredSections.DnsServerKinds)) { var kind = l; result.Add((l, sub, () => StructuredSections.NewDnsServer(kind, doc))); } break;
            case "outbounds": foreach (var (l, sub) in StructuredSections.TypeOptions(_schema, spec.Node(_schema), StructuredSections.OutboundKinds)) { var kind = l; result.Add((l, sub, () => StructuredSections.NewTagged(kind, "outbounds", doc))); } break;
            case "endpoints": foreach (var (l, sub) in StructuredSections.TypeOptions(_schema, spec.Node(_schema), StructuredSections.EndpointKinds)) { var kind = l; result.Add((l, sub, () => StructuredSections.NewTagged(kind, "endpoints", doc))); } break;
            case "inbounds": foreach (var (l, sub) in StructuredSections.TypeOptions(_schema, spec.Node(_schema), StructuredSections.InboundKinds)) { var kind = l; result.Add((l, sub, () => StructuredSections.NewInbound(kind, doc))); } break;
        }
        return result;
    }

    public void Add(Func<JsonObject> create)
    {
        if (_doc is null || Current is not { } spec) return;
        var items = RouteDocument.EnsureSectionItems(_doc, spec.Path); var item = create(); items.Add(item); MarkDirty(); Refresh(); Selected = Items.LastOrDefault();
    }

    async void Remove()
    {
        if (_doc is null || _selected is null || Current is not { } spec) return; var row = _selected;
        var warning = spec.Section.Length > 0 || spec.Key == "rule_sets" ? StructuredSections.ReferenceWarning(_doc, row.Item, spec.Noun, spec.Section) : "";
        if (warning.Length > 0) { if (_dialogs() is { } d && !await d.Confirm("Удалить «" + row.Label + "»?", warning, "Всё равно удалить")) return; }
        else if (_dialogs() is { } d2 && !await d2.Confirm($"Удалить «{row.Label}»?", "Это изменение можно отменить кнопкой «Отменить изменения», пока оно не применено.", "Удалить")) return;
        var items = RouteDocument.SectionItems(_doc, spec.Path); items.Remove(row.Item); MarkDirty(); Refresh();
    }

    void Move(int delta)
    {
        if (_doc is null || _selected is null || Current is not { } spec) return; var items = RouteDocument.SectionItems(_doc, spec.Path); int at = items.IndexOf(_selected.Item), to = at + delta;
        if (at < 0 || to < 0 || to >= items.Count) return; var item = _selected.Item; items.RemoveAt(at); items.Insert(to, item); MarkDirty(); Refresh(); Selected = Items.FirstOrDefault(r => ReferenceEquals(r.Item, item));
    }

    void Apply()
    {
        if (_doc is null) return; var error = _cfg.SaveText(RouteDocument.Dump(_doc)); if (error.Length > 0) { Notice = error; _toast(error); return; }
        _saved = RouteDocument.Dump(_doc); Dirty = false; Notice = ""; _toast("Конфиг сохранён");
    }

    void Revert() { Reload(); _toast("Изменения отменены"); }
}
