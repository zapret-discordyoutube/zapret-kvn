using System.Text.Json.Nodes;
using Kvn.Routing;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_sections.py): the helpers of the structured routing pages on the real template and tricky documents.
public class SectionsTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");
    static readonly SingboxSchema Schema = SingboxSchema.Load(Path.Combine(Dir, "singbox-schema.json"));
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "sections.golden.json")))!;
    static IEnumerable<JsonObject> Items(string key) => ((JsonArray)Golden[key]!).Cast<JsonObject>();

    [Fact]
    public void Unique_tags_references_condition_checks_and_kind_options_equal_Python()
    {
        foreach (var u in Items("unique")) Assert.Equal(u["tag"]!.ToString(), StructuredSections.UniqueTag(u["base"]!.ToString(), (JsonArray)u["items"]!.DeepClone()));
        var template = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "template.json")))!;
        var owners = new List<JsonNode?> { null }; owners.AddRange(((JsonArray)template["outbounds"]!).Take(2)); owners.AddRange(((JsonArray)((JsonObject)template["dns"]!)["servers"]!).Take(2));
        int nonZero = 0;
        foreach (var r in Items("refs")) { var count = StructuredSections.CountReferences(template, r["tag"]!.ToString(), owners[r["own_index"]!.GetValue<int>()]); Assert.True(r["count"]!.GetValue<int>() == count, $"{r["tag"]} own {r["own_index"]}: Python {r["count"]}, C# {count}"); if (count > 0) nonZero++; }
        Assert.True(nonZero > 10, nonZero.ToString());
        int problems = 0;
        foreach (var c in Items("checks")) { var got = StructuredSections.RuleConditionCheck((JsonObject)c["rule"]!.DeepClone()); Assert.True(c["check"]!.ToString() == got, $"{c["rule"]}: Python «{c["check"]}», C# «{got}»"); if (got.Length > 0) problems++; }
        Assert.True(problems >= 5, problems.ToString());
        var common = new Dictionary<string, (string Name, JsonObject Node, string[] Kinds)>
        {
            ["dns_server"] = ("dns_server", Schema.Definition("DNSServer"), StructuredSections.DnsServerKinds), ["outbound"] = ("outbound", Schema.ArrayItem("outbounds"), StructuredSections.OutboundKinds), ["endpoint"] = ("endpoint", Schema.ArrayItem("endpoints"), StructuredSections.EndpointKinds), ["inbound"] = ("inbound", Schema.ArrayItem("inbounds"), StructuredSections.InboundKinds),
        };
        foreach (var kv in (JsonObject)Golden["options"]!)
        {
            var want = ((JsonArray)kv.Value!).Cast<JsonArray>().Select(a => (a[0]!.ToString(), a[1]!.ToString())).ToList(); var got = StructuredSections.TypeOptions(Schema, common[kv.Key].Node, common[kv.Key].Kinds);
            Assert.True(want.SequenceEqual(got), $"{kv.Key}: kind options differ"); Assert.True(want.Count > 5);
        }
        foreach (var n in Items("notes")) Assert.Equal(n["note"]!.ToString(), RouteDocument.AppOwnedNote(n["section"]!.ToString(), (JsonObject)n["item"]!.DeepClone()));
        foreach (var kv in (JsonObject)Golden["required"]!) foreach (var inner in (JsonObject)kv.Value!) Assert.Equal(inner.Value!.ToString(), RouteDocument.LaunchRequired(kv.Key, inner.Key));
    }
}
