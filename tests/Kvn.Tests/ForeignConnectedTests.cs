using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// A server of the person's own that works (owner 2026-12-26: «только без адреса и имени сервера»): what proves it, how often it is said and what leaves the PC. The two lists of connections are real answers of the core (2026-12-26, AmneziaWG):
/// a server that answers, and the same one asked on a port where nobody listens. The core is «connected» in both.
public class ForeignConnectedTests
{
    const string Alive = """{"connections":[{"chains":["awg","proxy"],"download":129923,"id":"0118b0d2-4ba5-428a-992c-ce4acbdfdbb6","metadata":{"destinationIP":"","destinationPort":"443","dnsMode":"normal","host":"dl.google.com","network":"tcp","sourceIP":"127.0.0.1","sourcePort":"52684","type":"mixed/in"},"rule":"final","rulePayload":"","start":"2026-12-26T13:40:52.611156349Z","times":{"hello":1573,"hs":335,"moved":127467,"active":4650,"req":0,"ans":0},"upload":2008},{"chains":["awg","proxy"],"download":128897,"id":"7b9b1d89-6d40-4d76-9857-d87685c2cc91","metadata":{"destinationIP":"","destinationPort":"443","dnsMode":"normal","host":"dl.google.com","network":"tcp","sourceIP":"127.0.0.1","sourcePort":"52692","type":"mixed/in"},"rule":"final","rulePayload":"","start":"2026-12-26T13:40:52.611177709Z","times":{"hello":1573,"hs":334,"moved":123985,"active":4603,"req":0,"ans":0},"upload":2008}]}""";
    const string Silent = """{"connections":[{"chains":["awg","proxy"],"download":0,"id":"84b0c858-760f-4df0-a169-b5e63a7e8214","metadata":{"destinationIP":"","destinationPort":"443","dnsMode":"normal","host":"dl.google.com","network":"tcp","sourceIP":"127.0.0.1","sourcePort":"48432","type":"mixed/in"},"rule":"final","rulePayload":"","start":"2026-12-26T13:41:08.635385468Z","times":{"hello":0,"hs":-1,"moved":0,"active":0,"req":0,"ans":0},"upload":0},{"chains":["awg","proxy"],"download":0,"id":"8cd8a4e9-371f-446d-a219-7caab06432e6","metadata":{"destinationIP":"","destinationPort":"443","dnsMode":"normal","host":"dl.google.com","network":"tcp","sourceIP":"127.0.0.1","sourcePort":"48458","type":"mixed/in"},"rule":"final","rulePayload":"","start":"2026-12-26T13:41:08.635385478Z","times":{"hello":0,"hs":-1,"moved":0,"active":0,"req":0,"ans":0},"upload":0}]}""";
    static readonly long AliveSince = 1798292452606, SilentSince = 1798292468631;
    static JsonElement Read(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void Only_data_that_came_back_through_the_server_proves_it_and_only_once()
    {
        var proof = new ServerProof(); Assert.Null(proof.Observe(Read(Alive), _ => true));   // nobody waits for a proof
        proof.Wait("awg", SilentSince); Assert.Null(proof.Observe(Read(Silent), _ => true));   // two connections, not a byte back
        proof.Wait("awg", AliveSince); Assert.Null(proof.Observe(Read(Alive), _ => false));   // the server of a service carried them, not the main one
        Assert.Equal("awg", proof.Observe(Read(Alive), chain => chain.Contains("awg"))); Assert.Null(proof.Observe(Read(Alive), _ => true));
        proof.Wait("awg", AliveSince + 60_000); Assert.Null(proof.Observe(Read(Alive), _ => true));   // the connections of the server before
        proof.Wait("awg", AliveSince); proof.Stop(); Assert.Null(proof.Observe(Read(Alive), _ => true));
    }

    [Fact]
    public void The_record_has_exactly_the_keys_of_the_contract_and_no_place_for_the_server()
    {
        var record = new ForeignConnectedRecord(ReportContract.NewReportId(), "awg", 1_798_292_400_000, "1.0.26"); Assert.True(record.IsValid);
        var item = record.Json("fedcba9876543210fedcba9876543210", "zapret-kvn-next", "windows", "tunnel");
        Assert.Equal(new[] { "app", "install_id", "kind", "observed_at", "protocol", "report_id", "schema", "sent_via" }, item.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal)); Assert.Equal("awg", item["protocol"]!.ToString());
        foreach (var wrong in new[] { "", "nl.node.example", "203.0.113.7", "NL Amsterdam", "awg\n" }) Assert.False((record with { Protocol = wrong }).IsValid);
    }

    /// The live intake (KVN_LIVE_FOREIGN=1, by hand, only after its owner said it takes the kind): the record through the app's own reporter must be taken. The protocol is «test», so it never mixes with a real one.
    [Fact]
    public async Task Live_the_record_is_taken_by_the_intake()
    {
        if (Environment.GetEnvironmentVariable("KVN_LIVE_FOREIGN") != "1") return;
        var root = Path.Combine(Path.GetTempPath(), "kvn-live-foreign-" + Guid.NewGuid().ToString("N")[..8]); var log = new List<string>(); string Said() { lock (log) return string.Join(Environment.NewLine, log); } ReportChecks.ForeignConnectedLive = true;
        try
        {
            var reporter = new ClientReporter(root, "1.0.26", () => null, enabled: true, log: s => { lock (log) log.Add(s); }); reporter.OnForeignConnected("test");
            for (int i = 0; i < 600 && !Said().Contains("-> HTTP"); i++) await Task.Delay(100);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "kvn-live-foreign.log"), Said()); Assert.Contains("HTTP 202", Said()); Assert.DoesNotContain("refused", Said());
        }
        finally { ReportChecks.ForeignConnectedLive = false; try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void Once_an_hour_per_protocol_and_at_once_after_a_failure()
    {
        var gate = new ForeignConnectedGate(); Assert.True(gate.Take("awg", 1_000)); Assert.False(gate.Take("awg", 60_000)); Assert.True(gate.Take("vless", 60_000));
        gate.Failed("awg"); Assert.True(gate.Take("awg", 61_000)); Assert.False(gate.Take("awg", 61_000 + ForeignConnectedGate.RepeatMs - 1)); Assert.True(gate.Take("awg", 61_000 + ForeignConnectedGate.RepeatMs)); Assert.True(gate.Take("awg", 5_000));   // a clock set back does not silence it
    }
}
