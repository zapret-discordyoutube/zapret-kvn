using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-03: a line whose own DNS does not answer is a dead line (switch), not a live one; the probe used to hand its NAME to the server and never touched the core's DNS. Proven on a REAL session
/// (real VLESS server of the test subscription, real template, real cores): the probe passes with the template's DNS; with the DNS through the server pointed at an address that never answers (exactly
/// what the field journal showed: the server's DNS silent while TCP to sites worked), the probe fails and says why. The switch off gives the old probe back.
[Collection("RealCores")]
public class DnsProbeTests
{
    static PlanNode Vless() => PlanNode.From(RealData.ImportAll().First(x => x.source == "vless").node, "dnsprobe-vless");

    static async Task<string?> ProbeOnce(Action<JsonObject> edit, bool probeDns = true)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-dnsprobe-" + Guid.NewGuid().ToString("N")[..8]);
        var template = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; edit(template);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", template.ToJsonString()), Vless(), new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await session.StartAsync(plan, cts.Token); Assert.True(session.ClashApiPort > 0, "the plan has the core's control API"); await RealLine.AnswersAsync(session, cts.Token);   // a site request alone, by name through the exit: it answers with the DNS of the server dead too
        bool before = ConnectionSession.ProbeDns; ConnectionSession.ProbeDns = probeDns;
        try { await session.ProbeAsync(timeout: TimeSpan.FromSeconds(15), ct: cts.Token); return null; }
        catch (SessionException e) { return e.Message; }
        finally { ConnectionSession.ProbeDns = before; await session.StopAsync(); }
    }

    /// The DNS through the server goes to an address on the other side that never answers (a reserved, unrouted one): the same server, its TCP still carries sites.
    static void SilenceNodeDns(JsonObject template)
    {
        foreach (var s in template["dns"]!["servers"]!.AsArray().OfType<JsonObject>().Where(s => s["detour"]?.ToString() == "proxy")) s["server"] = "192.0.2.53";
    }

    [RealCoreFact]
    public async Task A_line_whose_DNS_answers_passes_the_probe()
    {
        Assert.Null(await ProbeOnce(_ => { }));
    }

    [RealCoreFact]
    public async Task A_line_whose_DNS_is_silent_fails_the_probe_and_the_old_probe_did_not_notice()
    {
        var failure = await ProbeOnce(SilenceNodeDns);
        Assert.NotNull(failure); Assert.Contains("DNS", failure);
        Assert.Null(await ProbeOnce(SilenceNodeDns, probeDns: false));   // the probe before 0.9.12: the site request alone passes, the dead DNS is not seen (the field failure)
    }
}
