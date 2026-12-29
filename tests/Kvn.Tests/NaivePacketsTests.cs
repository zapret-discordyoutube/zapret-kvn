using System.Text.Json.Nodes;
using Kvn.Cores; using Kvn.Import; using Kvn.Routing; using Kvn.Runtime; using Xunit;
namespace Kvn.Tests;

/// UDP of a NaiveProxy line (owner 2026-12-28): the real plan of the real key, both words of the service, the real `sing-box check`.
public class NaivePacketsTests
{
    [RealNaiveSlotFact(needCore: true)]
    public async Task A_line_refuses_packets_until_the_service_says_that_its_exit_takes_them()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-packets-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var takes in new[] { false, true })
        {
            var plan = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-packets"), new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
            Assert.True(NaivePackets.Apply(plan, takes, 40124)); Assert.True(NaiveTwin.Apply(plan, 40123));   // both places of the client follow the same word
            var config = (JsonObject)plan["singbox_config"]!; var clients = config["outbounds"]!.AsArray().OfType<JsonObject>().Where(o => NaiveTwin.Tags.Contains(o["tag"]?.ToString())).ToList(); Assert.Equal(2, clients.Count);
            Assert.All(clients, c =>
            {
                Assert.Equal(takes ? null : "tcp", c["network"]?.ToString()); Assert.Equal(takes, c["udp_over_tcp"]?["version"]?.GetValue<int>() == 2);
                Assert.Equal(takes ? 40124 : null, c["udp_server_port"]?.GetValue<int>());   // the packets stay with their client when the requests move to the other place
                Assert.Equal(takes ? "53 443" : "", string.Join(' ', (c["udp_refused_ports"] as JsonArray ?? new()).Select(p => p!.GetValue<int>())));
            });
            var (level, message) = await ConfigCheck.CheckTextAsync(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"), config.ToJsonString(), work); Assert.True(level == "success", message);
        }
    }
}
