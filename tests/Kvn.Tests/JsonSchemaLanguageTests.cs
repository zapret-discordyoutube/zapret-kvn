using System.Diagnostics;
using System.Text.Json.Nodes;
using Kvn.Services.Editor;
using Xunit;
namespace Kvn.Tests;

/// The JSON language of the editor, driven by the real sing-box schema of the pinned core: it must stay silent on every config the app really builds (the shipped template and the hundred configs the real planner made from the real link corpus), and it must find the mistakes a person makes. No invented configuration is the base of a check: faults are made by changing one value of a real config.
public class JsonSchemaLanguageTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static JsonSchemaLanguage Lang => JsonSchemaLanguage.SingBox;
    static string Template() => File.ReadAllText(Corpus("singbox-default.json"));
    static string Pretty(JsonNode n) => n.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    static List<string> PlannerConfigs() => ((JsonArray)JsonNode.Parse(File.ReadAllText(Corpus("plans.golden.json")))!["records"]!).Select(r => r!["plan"]!["singbox_config"]).Where(c => c is JsonObject).Select(c => Pretty(c!)).ToList();
    static List<Diagnostic> Check(string text) => Lang.Diagnose(TextBuffer.From(text)).ToList();
    static string Describe(IEnumerable<Diagnostic> d) => string.Join("\n", d.Take(8).Select(x => $"{x.Line + 1}:{x.Start + 1} {x.Message}"));

    [Fact]
    public void The_shipped_template_and_every_config_the_real_planner_built_are_clean()
    {
        var problems = new List<string>(); var texts = PlannerConfigs(); texts.Insert(0, Template());
        int known = 0;
        for (int i = 0; i < texts.Count; i++) { var d = Check(texts[i]); if (KnownPlannerDefect(texts[i], d)) { known++; continue; } if (d.Count > 0) problems.Add($"#{i}: {d.Count}\n{Describe(d)}"); }
        Assert.True(texts.Count > 50, "the planner corpus is there"); Assert.True(problems.Count == 0, string.Join("\n---\n", problems.Take(5)));
        Assert.Equal(8, known);   // exactly the eight SOCKS-over-TLS records (the predicate below): when the planner is fixed this has to drop to 0 and the allowance goes
    }

    /// TEMPORARY, a real finding of this very check: the planner puts `tls` on a SOCKS outbound (a parity port of the Python builder) and the real core refuses it ("decode config: outbounds[0].tls: json: unknown field \"tls\"", proven with sing-box 1.14.3-extended-2.7.3 on win10). The editor is right to mark it. Remove this allowance with the planner fix.
    static bool KnownPlannerDefect(string text, List<Diagnostic> d)
    {
        if (d.Count != 1 || !d[0].Message.StartsWith("Неизвестное поле «tls»")) return false;
        var outs = (JsonNode.Parse(text) as JsonObject)?["outbounds"] as JsonArray; return outs is not null && outs.Any(o => o?["type"]?.ToString() == "socks" && o["tls"] is not null);
    }

    [Fact]
    public void A_wrong_value_in_a_real_config_is_found_on_its_own_line_with_the_allowed_values()
    {
        var text = Template(); var lines = text.Replace("\r\n", "\n").Split('\n'); int at = Array.FindIndex(lines, l => l.Contains("\"level\""));
        Assert.True(at >= 0); lines[at] = System.Text.RegularExpressions.Regex.Replace(lines[at], "\"level\"\\s*:\\s*\"[a-z]+\"", "\"level\": \"loud\"");
        var d = Check(string.Join("\n", lines)); var hit = Assert.Single(d); Assert.Equal(at, hit.Line); Assert.Contains("info", hit.Message); Assert.Equal(Severity.Error, hit.Severity);
    }

    [Fact]
    public void An_unknown_field_a_wrong_type_and_a_missing_required_field_are_each_named()
    {
        var root = (JsonObject)JsonNode.Parse(Template())!; root["log"]!["colour"] = "red"; root["log"]!["timestamp"] = "yes";
        var outbound = (JsonObject)root["outbounds"]![0]!.DeepClone(); outbound.Remove("type"); ((JsonArray)root["outbounds"]!).Add(outbound);
        var d = Check(Pretty(root)); var all = Describe(d);
        Assert.Contains(d, x => x.Message.Contains("Неизвестное поле «colour»")); Assert.Contains(d, x => x.Message.StartsWith("Здесь нужно: логическое")); Assert.True(d.Count >= 2, all);
    }

    [Fact]
    public void A_plain_syntax_error_is_reported_alone_with_its_line()
    {
        var template = Template(); int at = template.IndexOf("\"log\"", StringComparison.Ordinal); var text = template.Insert(at + 5, " 5"); var d = Check(text); Assert.Single(d); Assert.StartsWith("Ошибка JSON", d[0].Message); Assert.Contains("двоеточие", d[0].Message);   // in Russian, not the reader's English
        var open = Check("{\n  \"log\": {\n    \"level"); Assert.Contains("не хватает", Assert.Single(open).Message);
    }

    static Completion? CompleteAt(string textWithCaret, bool explicitRequest = true)
    {
        var at = textWithCaret.IndexOf('|'); var text = textWithCaret.Remove(at, 1); var before = text[..at].Split('\n'); var buffer = TextBuffer.From(text);
        return Lang.Complete(buffer, new TextPos(before.Length - 1, before[^1].Length), explicitRequest);
    }

    [Fact]
    public void Keys_are_offered_from_the_schema_without_the_ones_already_there_and_the_chosen_one_closes_the_quote()
    {
        var c = CompleteAt("{\n  \"log\": {\n    \"level\": \"info\",\n    \"tim|\n  }\n}")!; Assert.Contains(c.Items, i => i.Label == "timestamp"); Assert.DoesNotContain(c.Items, i => i.Label == "level");
        var ts = c.Items.First(i => i.Label == "timestamp"); Assert.StartsWith("timestamp\": ", ts.InsertText); Assert.Contains("boolean", ts.InsertText + ts.Detail.Replace("логическое значение", "boolean"));
        var open = CompleteAt("{\n  \"log\": {\n    |\n  }\n}")!; Assert.Contains(open.Items, i => i.Label == "output" && i.InsertText.StartsWith("\"output\": \""));
    }

    [Fact]
    public void Values_come_from_the_enum_and_from_the_tags_the_text_itself_defines()
    {
        var level = CompleteAt("{\"log\": {\"level\": \"|\"}}")!; Assert.Contains(level.Items, i => i.Label == "info"); Assert.Contains(level.Items, i => i.Label == "debug"); Assert.All(level.Items, i => Assert.DoesNotContain("\"", i.InsertText));
        var bare = CompleteAt("{\"log\": {\"level\": |}}")!; Assert.Contains(bare.Items, i => i.Label == "info" && i.InsertText == "\"info\"");
        var flag = CompleteAt("{\"log\": {\"timestamp\": |}}")!; Assert.Equal(new[] { "false", "true" }, flag.Items.Select(i => i.Label).OrderBy(x => x).ToArray());
        var tagged = (JsonObject)JsonNode.Parse(Template())!; var tags = ((JsonArray)tagged["outbounds"]!).Select(o => o!["tag"]?.ToString()).Where(t => !string.IsNullOrEmpty(t)).ToList(); Assert.NotEmpty(tags);
        var withDetour = "{\"outbounds\":[{\"type\":\"direct\",\"tag\":\"" + tags[0] + "\"},{\"type\":\"direct\",\"tag\":\"b\",\"detour\":\"|\"}]}"; var d = CompleteAt(withDetour)!;
        Assert.Contains(d.Items, i => i.Label == tags[0] && i.Detail.Contains("outbound"));
    }

    [Fact]
    public void The_description_under_the_mouse_names_the_type_and_the_allowed_values()
    {
        var text = "{\"log\": {\"level\": \"info\"}}"; var buffer = TextBuffer.From(text);
        var onKey = Lang.Describe(buffer, new TextPos(0, text.IndexOf("level") + 2)); Assert.NotNull(onKey); Assert.Contains("level", onKey); Assert.Contains("debug", onKey);
    }

    [Fact]
    public void Checking_the_biggest_real_config_is_fast_enough_to_run_on_every_pause_in_typing()
    {
        var biggest = PlannerConfigs().Append(Template()).OrderByDescending(t => t.Length).First(); var buffer = TextBuffer.From(biggest); Lang.Diagnose(buffer);   // the first call builds the schema views
        var sw = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) Lang.Diagnose(buffer); var each = sw.ElapsedMilliseconds / 20.0;
        Assert.True(each < 150, $"{each:0.0} ms for {biggest.Length} characters");
    }

    [Fact]
    public void The_bypass_list_is_checked_by_the_reader_that_applies_it_entry_by_entry_with_the_reason()
    {
        var text = "# игры\n24.105.0.0/18\n104.16.0.0/13, 2606:4700::/32\n192.168.1.0/24\nexample.com\n999.1.1.1 8.8.8.8";
        var d = AddressListLanguage.Instance.Diagnose(TextBuffer.From(text)).ToList();
        Assert.Equal(new[] { 3, 4, 5 }, d.Select(x => x.Line).ToArray()); Assert.Contains("окальная сеть", d[0].Message); Assert.Contains("нужен ip-адрес", d[1].Message, StringComparison.OrdinalIgnoreCase); Assert.Contains("не похоже на ip-адрес", d[2].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, d[0].Start); Assert.Equal(14, d[0].End);   // the entry is underlined, the comment and the good neighbours are not
        var tokens = AddressListLanguage.Instance.Tokenize("104.16.0.0/13, 2606:4700::/32 # cf"); Assert.Equal(new[] { TokenKind.Value, TokenKind.Value, TokenKind.Comment }, tokens.Select(t => t.Kind).ToArray());
        Assert.Empty(AddressListLanguage.Instance.Diagnose(TextBuffer.From("24.105.0.0/18\n104.16.0.0/13")));
    }
}
