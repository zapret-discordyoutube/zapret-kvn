using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The live flows of the dashboard on the REAL recorded answers of the clash API (27 readings of a real sing-box session with a real VLESS server, up to 11 connections, tunnel and direct).
/// The expected numbers are computed here from the raw answers by a separate, plainer calculation, not by the tracker's own code.
public class LiveFlowsTests
{
    static readonly JsonArray Recorded = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "clash.recorded.json")))!;
    static JsonElement Payload(int i) => JsonDocument.Parse(Recorded[i]!["payload"]!.ToJsonString()).RootElement;
    static double At(int i) => Recorded[i]!["at"]!.GetValue<double>();
    static IEnumerable<JsonObject> Conns(int i) => ((JsonArray)Recorded[i]!["payload"]!["connections"]!).Cast<JsonObject>();
    static long Bytes(JsonObject c) => c["upload"]!.GetValue<long>() + c["download"]!.GetValue<long>();

    [Fact]
    public void Speed_is_the_change_of_the_byte_counters_over_the_time_between_two_readings()
    {
        var t = new LiveFlowTracker(); int checkedFlows = 0, moving = 0;
        for (int i = 0; i < Recorded.Count; i++)
        {
            var flows = t.Observe(Payload(i), At(i), max: 100);
            if (i == 0) continue;
            var before = Conns(i - 1).ToDictionary(c => c["id"]!.GetValue<string>(), Bytes);
            foreach (var f in flows)
            {
                if (!before.TryGetValue(f.Id, out var prev)) { Assert.Equal(0, f.BytesPerSecond); continue; }
                var now = Conns(i).First(c => c["id"]!.GetValue<string>() == f.Id); double want = Math.Max(0, (Bytes(now) - prev) / (At(i) - At(i - 1)));
                Assert.Equal(want, f.BytesPerSecond, 3); checkedFlows++; if (f.BytesPerSecond > 0) moving++;
            }
        }
        Assert.True(checkedFlows > 20, $"only {checkedFlows} flows were compared");
        Assert.True(moving > 0, "the recording has traffic, some flow must move");
    }

    [Fact]
    public void The_route_matches_the_chain_of_every_connection_and_the_core_processes_are_left_out()
    {
        var t = new LiveFlowTracker(); bool sawTunnel = false, sawDirect = false;
        for (int i = 0; i < Recorded.Count; i++)
        {
            var flows = t.Observe(Payload(i), At(i), max: 100); var raw = Conns(i).ToList();
            int own = raw.Count(c => { var p = c["metadata"]!["processPath"]?.GetValue<string>() ?? ""; var n = p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1).ToLowerInvariant(); return n is "xray.exe" or "sing-box.exe" or "tun2socks.exe"; });
            Assert.Equal(raw.Count - own, flows.Count);
            foreach (var f in flows)
            {
                var c = raw.First(x => x["id"]!.GetValue<string>() == f.Id); bool proxied = ((JsonArray)c["chains"]!).Any(x => x!.GetValue<string>().ToLowerInvariant().Contains("proxy"));
                Assert.Equal(proxied, f.Tunnel); if (f.Tunnel) sawTunnel = true; else sawDirect = true;
            }
        }
        Assert.True(sawTunnel && sawDirect, "the recording holds both tunnel and direct connections");
    }

    [Fact]
    public void Only_the_busiest_are_kept_and_a_flow_keeps_its_id_and_ages_between_readings()
    {
        var t = new LiveFlowTracker(); IReadOnlyList<LiveFlow> prev = Array.Empty<LiveFlow>(); int last = Recorded.Count - 1;
        for (int i = 0; i <= last; i++)
        {
            var flows = t.Observe(Payload(i), At(i), max: 3); Assert.True(flows.Count <= 3);
            for (int k = 1; k < flows.Count; k++) Assert.True(flows[k - 1].BytesPerSecond >= flows[k].BytesPerSecond);
            foreach (var f in flows) if (prev.FirstOrDefault(p => p.Id == f.Id) is { } p) Assert.True(f.AgeSeconds >= p.AgeSeconds);
            prev = flows;
        }
        t.Reset(); var all = t.Observe(Payload(last), At(last), max: 100); Assert.All(all, f => Assert.Equal(0, f.AgeSeconds));   // after Reset every flow is new again
    }
}
