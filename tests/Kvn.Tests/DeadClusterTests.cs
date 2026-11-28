using System.Text.Json.Nodes;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_dead_cluster.py): the tracker of a dead YouTube cache cluster over Clash API connection lists (real recorded connection objects with the host and counters set per scenario, and a seeded
/// random walk of 1500 polls).
public class DeadClusterTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "dead-cluster.golden.json")))!;

    static DeadVideoClusterTracker Make(JsonObject p) => new(
        p["min_dead_flows"]?.GetValue<int>() ?? 3, p["window_sec"]?.GetValue<double>() ?? 90.0, p["max_down_bytes"]?.GetValue<int>() ?? 4096, p["min_age_sec"]?.GetValue<double>() ?? 8.0, p["silent_min_age_sec"]?.GetValue<double>() ?? 3.0,
        p["healthy_down_bytes"]?.GetValue<long>() ?? 64 * 1024, p["max_clusters"]?.GetValue<int>() ?? 64, p["max_seen"]?.GetValue<int>() ?? 4096, p["healthy_grace_sec"]?.GetValue<double>() ?? 90.0);

    static JsonNode? Expand(JsonNode? c)
    {
        if (c is not JsonObject o || !o.ContainsKey("up")) return c?.DeepClone();   // a real recorded object is used as it is; the walk is stored compact
        var meta = new JsonObject { ["host"] = o["host"]?.DeepClone(), ["network"] = o["net"]?.DeepClone() }; if (o["sniff"] is not null) meta["sniffHost"] = o["sniff"]!.DeepClone();
        return new JsonObject { ["id"] = o["id"]!.DeepClone(), ["metadata"] = meta, ["chains"] = o["chains"]?.DeepClone(), ["upload"] = o["up"]?.DeepClone(), ["download"] = o["down"]?.DeepClone() };
    }

    [Fact]
    public void Every_scenario_and_the_random_walk_give_the_same_events_and_active_clusters_as_Python()
    {
        var kinds = new Dictionary<string, int>(); int polls = 0; var scenarios = ((JsonArray)Golden["scenarios"]!).Cast<JsonObject>().ToList();
        foreach (var sc in scenarios)
        {
            var name = sc["name"]!.ToString(); var source = sc["polls_from"] is { } from ? scenarios.First(s => s["name"]!.ToString() == from.ToString()) : sc;
            var tracker = Make((JsonObject)sc["params"]!); var pollList = ((JsonArray)source["polls"]!).Cast<JsonObject>().ToList(); var results = ((JsonArray)sc["results"]!).Cast<JsonObject>().ToList(); Assert.Equal(results.Count, pollList.Count);
            for (int i = 0; i < pollList.Count; i++)
            {
                var now = pollList[i]["now"]!.GetValue<double>(); if (pollList[i]["reset"]?.GetValue<bool>() == true) tracker.Reset();
                var events = tracker.Observe(now, ((JsonArray)pollList[i]["connections"]!).Select(Expand).ToList());
                var want = ((JsonArray)results[i]["events"]!).Cast<JsonObject>().ToList(); Assert.True(want.Count == events.Count, $"{name} poll {i}: {events.Count} events, Python {want.Count}");
                for (int k = 0; k < want.Count; k++)
                {
                    Assert.Equal(want[k]["kind"]!.ToString(), events[k].Kind); Assert.Equal(want[k]["cluster"]!.ToString(), events[k].Cluster); Assert.Equal(want[k]["flows"]!.GetValue<int>(), events[k].Flows); Assert.Equal(want[k]["span"]!.GetValue<double>(), events[k].SpanSec, 9);
                    kinds[events[k].Kind] = kinds.GetValueOrDefault(events[k].Kind) + 1;
                }
                Assert.True(((JsonArray)results[i]["active"]!).Select(x => x!.ToString()).SequenceEqual(tracker.ActiveDead(now)), $"{name} poll {i}: the active dead clusters differ"); polls++;
            }
        }
        Assert.True(polls > 3000 && kinds.GetValueOrDefault("dead") > 100 && kinds.GetValueOrDefault("recovered") > 20 && kinds.GetValueOrDefault("excused") > 100, $"{polls} polls, events {string.Join(",", kinds.Select(k => k.Key + "=" + k.Value))}");
    }

    [Fact]
    public void Cluster_names_and_the_excuse_texts_equal_Python()
    {
        foreach (var h in ((JsonArray)Golden["hosts"]!).Cast<JsonObject>()) Assert.Equal(h["cluster"]?.ToString(), DeadVideoClusterTracker.ClusterOf(h["host"]?.ToString()));
        foreach (var r in ((JsonArray)Golden["reasons"]!).Cast<JsonObject>()) Assert.Equal(r["text"]!.ToString(), DeadVideoClusterTracker.ExcuseReason(r["since"]!.GetValue<double>()));
    }
}
