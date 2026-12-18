using Kvn.Core;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The protocol cell says the FULL type of a line (owner 2026-11-30): VLESS with its transport, security and flow, Hysteria2 with its obfuscation. The labels of the real subscription are the proof: what the test person's panel really serves.
public class ServerLabelTests
{
    [RealDataFact]
    public async Task The_real_lines_carry_their_full_type_in_the_protocol_cell()
    {
        var lib = new Library(new StateStore(Path.Combine(Path.GetTempPath(), "kvn-lbl-" + Guid.NewGuid().ToString("N")[..8] + ".dat")), new SubscriptionService());
        // the owner deleted Hiphopgen, the only salamander server, on 2026-12-18: its last real answer (2026-12-17) keeps the salamander label proven
        var sources = new List<string> { "vless", "hysteria2" }; if (File.Exists(Path.Combine(RealData.Dir, "hysteria2-salamander.body"))) sources.Add("hysteria2-salamander");
        foreach (var source in sources) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        var labels = lib.State.Servers.Select((s, i) => ServerMapper.From(s, "g", i + 1).Proto).Distinct().OrderBy(x => x).ToList();
        // the kinds the real test subscription serves: since the 2026-12-10 refresh of the VLESS answer (keys rotated by vpnbot) it has no VLESS TCP Reality Vision line any more
        Assert.Equal(new[] { "Hysteria2 Gecko", "Hysteria2 Salamander", "VLESS gRPC TLS", "VLESS WS TLS" }, labels);
        Assert.DoesNotContain(labels, l => l == "VLESS" || l == "Hysteria2");   // no bare name is left where the line says more
    }
}
