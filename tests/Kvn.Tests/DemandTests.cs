using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_demand.py): the demand on the tunnel over REAL recorded Clash API connection lists, replayed with the previous-bytes state carried between polls.
public class DemandTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "demand.golden.json")))!;

    [Fact]
    public void Demand_equals_Python_poll_by_poll_including_the_carried_state()
    {
        var excluded = ((JsonArray)Golden["excluded"]!).Select(x => x!.ToString()).ToHashSet(); int growing = 0, polls = 0;
        foreach (var run in ((JsonArray)Golden["runs"]!).Cast<JsonObject>())
        {
            var prev = new Dictionary<string, (long, long)>(); var pollList = (JsonArray)run["polls"]!; var outputs = (JsonArray)run["outputs"]!; var states = (JsonArray)run["states"]!;
            for (int i = 0; i < pollList.Count; i++)
            {
                double elapsed = new[] { 2.0, 0.0, 0.0005, 3.5 }[i % 4]; using var doc = JsonDocument.Parse(pollList[i]!.ToJsonString());
                var got = ProxyDemand.Clash(doc.RootElement, prev, elapsed, excluded); var want = (JsonObject)outputs[i]!; var where = $"{run["name"]} poll {i}";
                Assert.True(want["active"]!.GetValue<int>() == got.Active, $"{where}: active"); Assert.True(want["growing"]!.GetValue<int>() == got.Growing, $"{where}: growing");
                Assert.True(Math.Abs(want["down_bps"]!.GetValue<double>() - got.DownBps) <= 1e-6 * Math.Max(1, got.DownBps), $"{where}: down_bps {want["down_bps"]} vs {got.DownBps}");
                var wantState = (JsonObject)states[i]!; Assert.Equal(wantState.Count, prev.Count);
                foreach (var kv in wantState) { Assert.True(prev.TryGetValue(kv.Key, out var v), $"{where}: state of {kv.Key}"); Assert.Equal(kv.Value![0]!.GetValue<long>(), v.Item1); Assert.Equal(kv.Value![1]!.GetValue<long>(), v.Item2); }
                if (got.Growing > 0) growing++; polls++;
            }
        }
        Assert.True(polls > 200 && growing > 100, $"{polls} polls, {growing} growing");
    }
}
