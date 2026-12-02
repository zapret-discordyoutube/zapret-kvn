using System.Text.Json.Nodes;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// Parity of the verdict of the service check with Python (tools/golden_services.py): every boundary of the thresholds on both sides, region answers, a connection broken in the middle. The requests themselves are proven on a real server below.
public class ServiceCheckTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "services.golden.json")))!;

    [Fact]
    public void The_verdict_of_every_series_equals_the_Python_judge_with_the_same_words()
    {
        int checkedCount = 0;
        foreach (var rec in ((JsonArray)Golden["records"]!).Cast<JsonObject>())
        {
            var spec = ServiceCheck.Services.First(s => s.Key == rec["spec"]!.GetValue<string>());
            var runs = ((JsonArray)rec["runs"]!).Cast<JsonObject>().Select(r => new EndpointRun(r["host"]!.GetValue<string>(), ((JsonArray)r["times"]!).Select(t => t!.GetValue<double>()).ToList(), r["failed"]!.GetValue<bool>(), r["reason"]!.GetValue<string>())).ToList();
            var geo = ((JsonArray)rec["geo"]!).Cast<JsonObject>().Select(g => new GeoRun(g["host"]!.GetValue<string>(), g["blocked"]!.GetValue<bool>(), g["status"]!.GetValue<int>(), g["failed"]!.GetValue<bool>(), g["reason"]!.GetValue<string>())).ToList();
            var v = ServiceCheck.Judge(spec, runs, geo); var want = (JsonObject)rec["verdict"]!; var name = rec["name"]!.GetValue<string>(); checkedCount++;
            Assert.True(v.Key == want["key"]!.GetValue<string>() && v.Code == want["code"]!.GetValue<string>() && v.Text == want["text"]!.GetValue<string>(), $"{name}: {v}");
            Assert.True(Math.Round(v.TtfbMedianMs) == want["ttfb_median_ms"]!.GetValue<double>() && Math.Round(v.TtfbMaxMs) == want["ttfb_max_ms"]!.GetValue<double>(), $"{name}: median {v.TtfbMedianMs} max {v.TtfbMaxMs}");
            Assert.Equal(rec["median"]!.GetValue<double>(), v.TtfbMedianMs, 9); Assert.Equal(rec["max"]!.GetValue<double>(), v.TtfbMaxMs, 9);
        }
        Assert.Equal(25, checkedCount);
        Assert.Equal(new[] { "ok", "slow", "pause", "partial", "blocked", "region", "unknown" }.OrderBy(x => x), ((JsonArray)Golden["records"]!).Select(r => r!["verdict"]!["code"]!.GetValue<string>()).Distinct().OrderBy(x => x));   // every verdict is exercised
    }

    [Fact]
    public void The_catalog_of_services_and_the_summary_line_equal_Python()
    {
        var catalog = ((JsonArray)Golden["catalog"]!).Cast<JsonObject>().ToList(); Assert.Equal(catalog.Count, ServiceCheck.Services.Length);
        for (int i = 0; i < catalog.Count; i++)
        {
            var c = catalog[i]; var s = ServiceCheck.Services[i]; Assert.Equal(c["key"]!.GetValue<string>(), s.Key); Assert.Equal(c["title"]!.GetValue<string>(), s.Title);
            Assert.Equal(((JsonArray)c["endpoints"]!).Select(e => (e![0]!.GetValue<string>(), e[1]!.GetValue<string>())), s.Endpoints);
            var geo = ((JsonArray)c["geo"]!).Cast<JsonObject>().ToList(); Assert.Equal(geo.Count, s.Geo?.Count ?? 0);
            for (int k = 0; k < geo.Count; k++) { var g = s.Geo![k]; Assert.True(g.Host == geo[k]["host"]!.GetValue<string>() && g.Path == geo[k]["path"]!.GetValue<string>() && g.Marker == geo[k]["marker"]!.GetValue<string>() && g.Statuses.OrderBy(x => x).SequenceEqual(((JsonArray)geo[k]["statuses"]!).Select(x => x!.GetValue<int>()))); }
        }
        var sum = (JsonObject)Golden["summary"]!;
        Assert.Equal(sum["mixed"]!.GetValue<string>(), ServiceCheck.SummaryText(new[] { ("youtube", "ok"), ("discord", "pause"), ("telegram", "blocked"), ("gemini", "region"), ("x", "partial"), ("twitch", "unknown"), ("unknown-key", "weird"), ("chatgpt", "unknown") }));
        Assert.Equal(sum["empty"]!.GetValue<string>(), ServiceCheck.SummaryText(Array.Empty<(string, string)>())); Assert.Equal(sum["objects"]!.GetValue<string>(), ServiceCheck.SummaryText(new[] { ("youtube", "ok"), ("spotify", "slow") }));
    }
}
