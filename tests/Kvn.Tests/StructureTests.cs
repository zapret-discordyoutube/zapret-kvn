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
