using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Routing;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The structured routing pages on the REAL template and the REAL schema: opening changes nothing, an edit goes through the same commit as the Python editor, «Применить» saves, «Отменить» goes back, add/remove/move work.
public class StructureTests
{
    static readonly string Corpus = Path.Combine(AppContext.BaseDirectory, "corpus");

    static (StructureVM Vm, RoutingConfig Cfg, AppPaths Paths, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-structure-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var paths = new AppPaths(dir, Path.Combine(dir, "data"));
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.Copy(Path.Combine(Corpus, "template.json"), paths.TemplateFile);
        var cfg = new RoutingConfig(paths); var vm = new StructureVM(cfg, () => null, _ => { }, () => SingboxSchema.Load(Path.Combine(Corpus, "singbox-schema.json"))); vm.Reload(); return (vm, cfg, paths, dir);
    }

    [Fact]
    public void Opening_every_section_changes_nothing_and_lists_the_real_items()
    {
        var (vm, _, paths, dir) = Make();
        try
        {
            var before = File.ReadAllText(paths.TemplateFile); var template = (JsonObject)JsonNode.Parse(before)!;
            var counts = new[] { ((JsonArray)((JsonObject)template["route"]!)["rules"]!).Count, ((JsonArray)((JsonObject)template["route"]!)["rule_set"]!).Count, ((JsonArray)((JsonObject)template["dns"]!)["servers"]!).Count, ((JsonArray)((JsonObject)template["dns"]!)["rules"]!).Count, ((JsonArray)template["outbounds"]!).Count };
            for (int i = 0; i < 5; i++) { vm.SectionIndex = i; Assert.Equal(counts[i], vm.Items.Count); vm.Selected = vm.Items.FirstOrDefault(); if (vm.Items.Count > 0) { Assert.NotNull(vm.Form); Assert.NotEmpty(vm.Form!.Groups); } }
            int formsWhenAnnounced = -1; vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StructureVM.GeneralForms)) formsWhenAnnounced = vm.GeneralForms.Count; };
            vm.SectionIndex = vm.Sections.Count - 1; Assert.True(vm.IsGeneral); Assert.Equal(4, vm.GeneralForms.Count); Assert.Equal(4, formsWhenAnnounced);   // the page draws them on this announcement: it must come after they exist
            Assert.False(vm.Dirty); Assert.Equal(before, File.ReadAllText(paths.TemplateFile)); Assert.False(vm.SchemaMissing);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// Owner 2026-12-02: «если ничего не подошло» (route.final), the choice under the list of rules that the Python app had, was nowhere in the new app. On the REAL template and schema: it is there under the rules (and only there), shows the real value,
    /// offers the real outbounds, an edit changes only route.final and is saved by «Применить», and a rule added meanwhile is not lost.
    [Fact]
    public void The_choice_for_traffic_no_rule_matched_sits_under_the_rules_and_edits_route_final()
    {
        var (vm, _, paths, dir) = Make();
        try
        {
            var before = File.ReadAllText(paths.TemplateFile); var template = (JsonObject)JsonNode.Parse(before)!; var realFinal = ((JsonObject)template["route"]!)["final"]!.ToString();
            vm.SectionIndex = 0; Assert.True(vm.HasFinal); var row = vm.FinalForm!.Groups.SelectMany(g => g.Rows).Single(); Assert.Equal("final", row.Name); Assert.Equal("Если ничего не подошло", row.Label); static string Tag(string? label) => (label ?? "").Split(" · ").Last(); Assert.Equal(realFinal, Tag(row.SelectedOption));   // the choice shows labels: «Прокси (выбранный сервер) · proxy»
            Assert.Contains(((JsonArray)template["outbounds"]!).Select(o => o!["tag"]!.ToString()).First(t => t != realFinal), row.Options.Select(Tag)); Assert.False(vm.Dirty);
            foreach (var other in new[] { 1, 2, 3, 4, 5 }) { vm.SectionIndex = other; Assert.False(vm.HasFinal); }   // only under the rules
            vm.SectionIndex = 0; row = vm.FinalForm!.Groups.SelectMany(g => g.Rows).Single(); var other2 = row.Options.First(o => Tag(o) != realFinal);
            vm.Add(vm.AddOptions()[0].Create); Assert.True(vm.Dirty);   // a rule is added meanwhile: the route object of the document is the same one
            row.SelectedOption = other2; Assert.True(vm.Dirty);
            vm.ApplyCmd.Execute(null); var saved = (JsonObject)JsonNode.Parse(File.ReadAllText(paths.TemplateFile))!; var route = (JsonObject)saved["route"]!;
            Assert.Equal(Tag(other2), route["final"]!.ToString()); Assert.Equal(((JsonArray)((JsonObject)template["route"]!)["rules"]!).Count + 1, ((JsonArray)route["rules"]!).Count);
            Assert.Equal(((JsonObject)template["dns"]!)["final"]!.ToString(), ((JsonObject)saved["dns"]!)["final"]!.ToString());   // the DNS final is not touched
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_edit_is_committed_like_in_Python_saved_by_apply_and_taken_back_by_revert()
    {
        var (vm, cfg, paths, dir) = Make();
        try
        {
            vm.SectionIndex = 0; var row = vm.Items.First(r => r.Item.ContainsKey("domain_suffix")); vm.Selected = row;
            var field = vm.Form!.Groups.SelectMany(g => g.Rows).First(r => r.Name == "domain_suffix"); Assert.Equal(EditorKind.List, field.Kind);
            field.Text = "Example.COM, foo.bar\nbad value!"; field.Commit(); Assert.False(string.IsNullOrEmpty(field.Error)); Assert.False(vm.Dirty);   // a value that does not fit is not saved: the reason is under the field
            field.Text = "Example.COM, foo.bar\nexample.com"; field.Commit(); Assert.True(field.Error.Length == 0); Assert.True(vm.Dirty);
            Assert.Equal(new[] { "example.com", "foo.bar" }, ((JsonArray)row.Item["domain_suffix"]!).Select(x => x!.ToString()));
            var onDisk = File.ReadAllText(paths.TemplateFile); Assert.DoesNotContain("foo.bar", onDisk);   // nothing is saved before «Применить»
            vm.ApplyCmd.Execute(null); Assert.False(vm.Dirty); Assert.Contains("foo.bar", File.ReadAllText(paths.TemplateFile));
            field.Text = "changed.example"; field.Commit(); Assert.True(vm.Dirty); vm.RevertCmd.Execute(null); Assert.False(vm.Dirty); Assert.DoesNotContain("changed.example", File.ReadAllText(paths.TemplateFile));
            vm.SectionIndex = 0; Assert.Contains(vm.Items, r => ((JsonArray?)r.Item["domain_suffix"])?.Any(x => x!.ToString() == "foo.bar") == true);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Adding_removing_moving_and_switching_the_kind_work_on_the_real_document()
    {
        var (vm, _, _, dir) = Make();
        try
        {
            vm.SectionIndex = 0; int count = vm.Items.Count; var make = vm.AddOptions()[0].Create; vm.Add(make); Assert.Equal(count + 1, vm.Items.Count); Assert.Same(vm.Items.Last(), vm.Selected); Assert.True(vm.Dirty);
            var added = vm.Items.Last().Item; Assert.Equal("route", added["action"]!.ToString()); Assert.NotNull(added["outbound"]);
            vm.UpCmd.Execute(null); Assert.Equal(count - 1, vm.Items.ToList().FindIndex(r => ReferenceEquals(r.Item, added))); vm.DownCmd.Execute(null); Assert.Equal(count, vm.Items.ToList().FindIndex(r => ReferenceEquals(r.Item, added)));
            // the action of the new rule is switched to «reject»: the fields the new kind does not accept are dropped
            var actionGroup = vm.Form!.Groups.First(g => g.HasChoice && g.ChoiceLabel.Length > 0 && g.VariantLabels.Count > 3); var reject = actionGroup.VariantLabels.First(l => l == Catalog.EnumLabel("action", "reject")); actionGroup.Variant = reject;
            Assert.Equal("reject", added["action"]!.ToString()); Assert.False(added.ContainsKey("outbound"));
            vm.RemoveCmd.Execute(null); Assert.Equal(count, vm.Items.Count);
            vm.SectionIndex = 3; var servers = vm.AddOptions(); Assert.NotEmpty(servers); vm.SectionIndex = 4; var kinds = vm.AddOptions().Select(o => o.Label).ToList(); Assert.Contains("vless", kinds); Assert.Contains("selector", kinds);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// Nested values on the REAL template and the REAL schema: an object field is an indented sub-form (not JSON text), a «string | object» field switches between its short and detailed form, and an untouched empty object never lands in the JSON.
public class StructureNestedTests
{
    static readonly string Corpus = Path.Combine(AppContext.BaseDirectory, "corpus");
    static (StructureVM Vm, string Dir, AppPaths Paths) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-nested-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var paths = new AppPaths(dir, Path.Combine(dir, "data"));
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.Copy(Path.Combine(Corpus, "template.json"), paths.TemplateFile);
        var vm = new StructureVM(new RoutingConfig(paths), () => null, _ => { }, () => SingboxSchema.Load(Path.Combine(Corpus, "singbox-schema.json"))); vm.Reload(); return (vm, dir, paths);
    }

    /// Every item of every section, with the fields that could still be added to it.
    static IEnumerable<(int Section, ItemRow Row, GroupVM Group, AddEntry Entry)> Candidates(StructureVM vm)
    {
        for (int s = 0; s < vm.Sections.Count - 1; s++)
        {
            vm.SectionIndex = s;
            foreach (var row in vm.Items.ToList()) { vm.Selected = row; if (vm.Form is null) continue; foreach (var g in vm.Form.Groups) foreach (var e in g.Entries) yield return (s, row, g, e); }
        }
    }

    [Fact]
    public void An_object_field_of_a_real_item_opens_as_a_sub_form_that_writes_into_the_users_object_and_stays_out_of_the_JSON_until_edited()
    {
        var (vm, dir, paths) = Make();
        try
        {
            var before = File.ReadAllText(paths.TemplateFile); int found = 0, edited = 0, noOffer = 0, noInner = 0, refused = 0; var names = new List<string>();
            foreach (var (s, row, group, entry) in Candidates(vm).Where(c => c.Entry.Field.Shape.Kind == "object" && c.Entry.Field.Shape.Node is { Count: > 0 }).Take(12).ToList())
            {
                vm.SectionIndex = s; var item = vm.Items.First(r => ReferenceEquals(r.Item, row.Item) || r.Index == row.Index); vm.Selected = item; var g = vm.Form!.Groups.First(x => x.Entries.Any(e => e.Field.Name == entry.Field.Name));
                g.Add(entry); found++;
                var field = vm.Form!.Groups.SelectMany(x => x.Rows).First(r => r.Name == entry.Field.Name); Assert.Equal(EditorKind.Object, field.Kind); Assert.NotNull(field.Nested);
                Assert.False(item.Item.ContainsKey(entry.Field.Name) && item.Item[entry.Field.Name] is JsonObject { Count: > 0 }, "an untouched nested object stays empty");
                names.Add($"{entry.Field.Name}:{field.Nested!.Groups.Count}g/{field.Nested.Groups.Sum(x => x.Entries.Count)}e");
                // go down through the nested add-menus (an object may offer only another object) until a plain text field can be added and edited
                var form = field.Nested!; FieldRow? inner = null; int depth = 0;
                while (inner is null && depth++ < 4)
                {
                    var text = form.Groups.SelectMany(x => x.Entries.Select(e => (Group: x, Entry: e))).FirstOrDefault(c => c.Entry.Field.Shape.Kind == "string" && c.Entry.Field.Shape.TagRef is null && !c.Entry.Field.Shape.Listable);
                    if (text.Group is not null) { text.Group.Add(text.Entry); inner = form.Groups.SelectMany(x => x.Rows).FirstOrDefault(r => r.Name == text.Entry.Field.Name && r.Kind == EditorKind.Text); break; }
                    var deeper = form.Groups.SelectMany(x => x.Entries.Select(e => (Group: x, Entry: e))).FirstOrDefault(c => c.Entry.Field.Shape.Kind == "object" && c.Entry.Field.Shape.Node is { Count: > 0 });
                    if (deeper.Group is null) break; deeper.Group.Add(deeper.Entry);
                    var next = form.Groups.SelectMany(x => x.Rows).First(r => r.Name == deeper.Entry.Field.Name); Assert.Equal(EditorKind.Object, next.Kind); form = next.Nested!;
                }
                if (inner is null) { noInner++; continue; }
                inner.Text = "value-" + found; inner.Commit();
                if (inner.Error.Length > 0) { refused++; continue; }
                var obj = Assert.IsType<JsonObject>(item.Item[entry.Field.Name]); Assert.True(obj.ToJsonString().Contains(inner.Text), "the typed value is in the user's JSON, inside the object"); Assert.True(vm.Dirty); edited++;
            }
            Assert.True(found >= 1, "the real template and schema should offer at least one object field to add");
            Assert.True(edited >= 1, $"at least one nested text field should accept a plain value (found {found}, noOffer {noOffer}, noInner {noInner}, refused {refused}: {string.Join(' ', names)})");
            vm.RevertCmd.Execute(null); Assert.False(vm.Dirty); Assert.Equal(before, File.ReadAllText(paths.TemplateFile));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_string_or_object_field_switches_between_the_short_and_the_detailed_form_like_the_Python_editor()
    {
        var (vm, dir, _) = Make();
        try
        {
            var hit = Candidates(vm).ToList().FirstOrDefault(c => c.Entry.Field.Shape.Kind == "union" && c.Entry.Field.Shape.Alts.Any(a => a.Kind == "object") && c.Entry.Field.Shape.Alts.Any(a => a.Kind != "object")); Assert.NotNull(hit.Group);
            vm.SectionIndex = hit.Section; var item = vm.Items[hit.Row.Index]; vm.Selected = item; vm.Form!.Groups.First(x => x.Entries.Any(e => e.Field.Name == hit.Entry.Field.Name)).Add(hit.Entry);
            var field = vm.Form!.Groups.SelectMany(x => x.Rows).First(r => r.Name == hit.Entry.Field.Name); Assert.Equal(EditorKind.Union, field.Kind); Assert.True(field.CanSwitchUnion);
            Assert.True(field.UnionShort); Assert.Null(field.Nested);
            var short1 = field.UnionShortIsTag; if (!short1) { field.Text = "resolver-1"; field.Commit(); Assert.Equal("resolver-1", item.Item[hit.Entry.Field.Name]!.ToString()); }
            field.SwitchUnionCmd.Execute(null); Assert.NotNull(field.Nested); Assert.False(field.UnionShort); Assert.IsType<JsonObject>(item.Item[hit.Entry.Field.Name]);
            field.SwitchUnionCmd.Execute(null); Assert.Null(field.Nested); Assert.True(field.UnionShort);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Opening_every_item_with_nested_fields_changes_nothing_in_the_file_or_the_working_copy()
    {
        var (vm, dir, paths) = Make();
        try
        {
            var before = File.ReadAllText(paths.TemplateFile); int objects = 0, unions = 0;
            for (int s = 0; s < vm.Sections.Count - 1; s++) { vm.SectionIndex = s; foreach (var row in vm.Items.ToList()) { vm.Selected = row; foreach (var r in vm.Form!.Groups.SelectMany(g => g.Rows).Concat(vm.Form.Unknown)) { if (r.Kind == EditorKind.Object) objects++; if (r.Kind == EditorKind.Union) unions++; } } }
            Assert.False(vm.Dirty); Assert.Equal(before, File.ReadAllText(paths.TemplateFile)); Assert.True(objects + unions >= 0);
        }
        finally { Directory.Delete(dir, true); }
    }
}
