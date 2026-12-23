using System.Text.Json.Nodes;
using Kvn.Import;
using Xunit;
namespace Kvn.Tests;

/// Differential test of the whole link grammar against the shipped Python importer (tools/golden_links.py records its answers).
/// The corpus is the links of the Python project's own tests plus vmess bodies and grammar edge cases generated from field combinations.
/// This proves PARITY with the reference parser, including what it rejects; it does not prove that a live server accepts the result.
public class LinkCorpusTests
{
    static readonly string File = Path.Combine(AppContext.BaseDirectory, "corpus", "links.golden.json");

    [Fact]
    public void Every_link_of_the_corpus_is_read_exactly_as_the_python_importer_reads_it()
    {
        var golden = JsonNode.Parse(System.IO.File.ReadAllText(File))!.AsArray(); Assert.True(golden.Count > 200, "the corpus is missing or too small");
        var problems = new List<string>(); int imported = 0, rejected = 0;
        for (int i = 0; i < golden.Count; i++)
        {
            var g = golden[i]!.AsObject(); var input = g["input"]!.GetValue<string>(); bool expectOk = g["ok"]!.GetValue<bool>();
            ImportedNode? n = null; string? failure = null;
            try { n = LinkParser.ParseSingle(input); } catch (LinkParseException e) { failure = "link:" + e.Message; } catch (Exception e) { failure = "other:" + e.GetType().Name; }
            if (!expectOk)
            {
                // Since 2026-12-22 (owner: «полноценная поддержка naive») the NaiveProxy grammar is wider than the Python one, which knew only the bot's keys: what is refused now is `NaiveKeyTests`. The keys Python accepted are still compared below.
                if (input.StartsWith("naive+", StringComparison.OrdinalIgnoreCase) || (n?.Scheme == "naive")) continue;
                rejected++;
                if (n is not null) problems.Add($"#{i}: python rejects, c# imports ({n.Scheme})");
                else if (g["error"]!.GetValue<string>() == "link" && failure != "link:" + g["message"]!.GetValue<string>()) problems.Add($"#{i}: rejected with another message: python '{g["message"]}' c# '{failure}'");
                continue;
            }
            imported++;
            if (n is null) { problems.Add($"#{i}: python imports ({g["scheme"]}), c# rejects: {failure}"); continue; }
            if (n.Scheme != g["scheme"]!.GetValue<string>()) problems.Add($"#{i}: scheme");
            if (n.Name != g["name"]!.GetValue<string>()) problems.Add($"#{i}: name");
            if (n.Server != g["server"]!.GetValue<string>()) problems.Add($"#{i}: server");
            if (n.Port != g["port"]!.GetValue<int>()) problems.Add($"#{i}: port {g["port"]} vs {n.Port}");
            if (n.Group != g["group"]!.GetValue<string>()) problems.Add($"#{i}: group");
            var diff = JsonDiff.Paths(g["outbound"], n.Outbound); if (diff.Count > 0) problems.Add($"#{i} ({n.Scheme}): outbound differs at {string.Join(", ", diff.Take(4))}");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} of {golden.Count} links differ from the python importer (imported {imported}, rejected {rejected}):\n" + string.Join("\n", problems.Take(25)));
    }

    [Fact]
    public void Every_subscription_body_of_the_corpus_gives_the_same_servers_warnings_and_refusals_as_the_python_importer()
    {
        var golden = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "bodies.golden.json")))!.AsArray(); Assert.True(golden.Count >= 15, "the body corpus is missing or too small");
        var problems = new List<string>();
        foreach (var g in golden)
        {
            var label = g!["label"]!.GetValue<string>(); var body = Convert.FromBase64String(g["body_b64"]!.GetValue<string>());
            List<ImportedNode>? nodes = null; List<string> warnings = new(); int skipped = 0; string? error = null;
            try { (nodes, warnings, skipped) = SubscriptionPayload.Parse(body); } catch (SubscriptionParseException e) { error = e.Message; }
            if (!g["ok"]!.GetValue<bool>())
            {
                if (nodes is not null) problems.Add($"{label}: python refuses the body, c# reads {nodes.Count} servers");
                else if (error != g["error"]!.GetValue<string>()) problems.Add($"{label}: refused with another message: python '{g["error"]}' c# '{error}'");
                continue;
            }
            if (nodes is null) { problems.Add($"{label}: python reads the body, c# refuses: {error}"); continue; }
            var exp = g["nodes"]!.AsArray();
            if (exp.Count != nodes.Count) { problems.Add($"{label}: {exp.Count} servers in python, {nodes.Count} in c#"); continue; }
            if (skipped != g["skipped"]!.GetValue<int>()) problems.Add($"{label}: skipped {g["skipped"]} vs {skipped}");
            var ew = g["warnings"]!.AsArray().Select(x => x!.GetValue<string>()).ToList(); if (!ew.SequenceEqual(warnings)) problems.Add($"{label}: warnings differ ({ew.Count} vs {warnings.Count}): " + string.Join(" | ", ew.Except(warnings).Concat(warnings.Except(ew)).Take(3)));
            for (int i = 0; i < exp.Count; i++)
            {
                var e = exp[i]!.AsObject(); var n = nodes[i]; string at = $"{label}#{i}";
                if (n.Scheme != e["scheme"]!.GetValue<string>()) problems.Add($"{at}: scheme"); if (n.Name != e["name"]!.GetValue<string>()) problems.Add($"{at}: name");
                if (n.Server != e["server"]!.GetValue<string>()) problems.Add($"{at}: server"); if (n.Port != e["port"]!.GetValue<int>()) problems.Add($"{at}: port {e["port"]} vs {n.Port}");
                if (n.Group != e["group"]!.GetValue<string>()) problems.Add($"{at}: group");
                var diff = JsonDiff.Paths(e["outbound"], n.Outbound); if (diff.Count > 0) problems.Add($"{at}: outbound differs at {string.Join(", ", diff.Take(3))}");
                if (e["link"]!.GetValue<string>().StartsWith('{')) { var l = JsonDiff.Paths(JsonNode.Parse(e["link"]!.GetValue<string>()), JsonNode.Parse(n.Link)); if (l.Count > 0) problems.Add($"{at}: json link differs at {string.Join(", ", l.Take(3))}"); }
                else if (n.Link != e["link"]!.GetValue<string>()) problems.Add($"{at}: link");
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {golden.Count} bodies:\n" + string.Join("\n", problems.Take(30)));
    }
}
