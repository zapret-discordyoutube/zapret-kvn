using System.Text.Json.Nodes; using Kvn.Runtime; using Xunit;
namespace Kvn.Tests;

[Collection("RealCores")]
public class StaleDnsTests
{
    [Fact]
    public void Every_plan_of_the_corpus_gets_the_word_once_and_nothing_else_changes()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!; int with = 0;
        foreach (var rec in golden["records"]!.AsArray().Where(r => r!["error"] is null))
        {
            var config = (JsonObject)rec!["plan"]!["singbox_config"]!; var before = config.ToJsonString(); if (!StaleDns.Apply(config)) { Assert.Equal(before, config.ToJsonString()); continue; }
            with++; Assert.False(StaleDns.Apply(config)); Assert.Equal("24h", config["dns"]!["optimistic"]!["timeout"]!.ToString()); ((JsonObject)config["dns"]!).Remove("optimistic"); Assert.Equal(before, config.ToJsonString());
        }
        Assert.True(with > 10, $"{with} plans");
    }

    /// The real core on a real line: an answer whose time is over comes at once, and the next question already has the new one.
    [RealCoreFact]
    public async Task A_name_asked_before_is_answered_at_once_after_its_time_is_over()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-stale-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var paths = new Kvn.Services.AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json")); var lib = new Kvn.Services.Library(new Kvn.Services.StateStore(paths.StateFile), new Kvn.Services.SubscriptionService());
        var server = lib.AddLink(RealData.ImportAll().First(x => x.source == "vless").node.Link); await using var svc = new Kvn.Services.ConnectionService(paths) { ApplySystemProxy = false }; using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); await svc.ConnectAsync(server, Kvn.Services.TunnelMode.Proxy, cts.Token);
        using var api = new HttpClient(new HttpClientHandler { UseProxy = false }); async Task<(double Ms, int Ttl)> Ask() { var clock = System.Diagnostics.Stopwatch.StartNew(); var reply = JsonNode.Parse(await api.GetStringAsync($"http://127.0.0.1:{svc.ClashApiPort}/dns/query?name=api.github.com&type=A", cts.Token))!; return (clock.Elapsed.TotalMilliseconds, reply["Answer"]!.AsArray().Min(a => a!["TTL"]!.GetValue<int>())); }
        var first = await Ask(); Assert.InRange(first.Ttl, 1, 90); await Task.Delay(TimeSpan.FromSeconds(first.Ttl + 3), cts.Token); var stale = await Ask();
        // the new answer is fetched behind: it is there as soon as the line brings it, which took more than a second and a half on a loaded PC (gate of 1.1.4, 2027-01-01); until then the old one goes on coming at once
        var fresh = stale; for (var wait = System.Diagnostics.Stopwatch.StartNew(); fresh.Ttl <= 1 && wait.Elapsed < TimeSpan.FromSeconds(60);) { await Task.Delay(500, cts.Token); fresh = await Ask(); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"stale dns: first {first.Ms:0} ms (ttl {first.Ttl}), after its time {stale.Ms:0} ms (ttl {stale.Ttl}), then {fresh.Ms:0} ms (ttl {fresh.Ttl})\n");
        Assert.True(stale.Ttl <= 1 && stale.Ms < first.Ms, $"{first} {stale}"); Assert.True(fresh.Ttl > 1, $"{fresh}");
    }

    [Theory]
    [InlineData("""{"dns":{"disable_cache":true}}""")]
    [InlineData("""{"dns":{"disable_expire":true}}""")]
    [InlineData("""{"dns":{"optimistic":false}}""")]
    [InlineData("""{"route":{}}""")]
    public void What_the_person_wrote_himself_stays(string text) { var config = (JsonObject)JsonNode.Parse(text)!; Assert.False(StaleDns.Apply(config)); Assert.Equal(JsonNode.Parse(text)!.ToJsonString(), config.ToJsonString()); }
}
