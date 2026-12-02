using System.Text.Json.Nodes;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_warp_account.py): the hop health on the REAL core lines captured on win10 (kept in the Python tests) and on the forms built from them, and the delivery of the account in the subscription header.
public class WarpAccountTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "warp-account.golden.json")))!;

    [Fact]
    public void The_hop_health_counts_warns_and_summarises_like_Python_on_real_core_lines()
    {
        foreach (var rec in ((JsonArray)Golden["health"]!).Cast<JsonObject>())
        {
            var h = new WarpHopHealth(); var lines = ((JsonArray)rec["lines"]!).Select(x => x!.ToString()).ToList(); var outputs = ((JsonArray)rec["outputs"]!).Select(x => x?.ToString()).ToList(); var name = rec["name"]!.ToString();
            for (int i = 0; i < lines.Count; i++) Assert.True(outputs[i] == h.Observe(lines[i]), $"{name} line {i}");
            var c = (JsonArray)rec["counts"]!; Assert.True(c[0]!.GetValue<int>() == h.HandshakeRetries && c[2]!.GetValue<int>() == h.NotInitialized && c[3]!.GetValue<int>() == h.LookupTimeouts && c[4]!.GetValue<int>() == h.RegistrationErrors && c[5]!.GetValue<int>() == h.CandidatesFailed, $"{name}: counts");
            Assert.Equal(((JsonArray)c[1]!).Select(x => x!.GetValue<int>()), h.PortsTried); Assert.Equal(rec["summary"]!.ToString(), h.Summary(37)); Assert.Equal(rec["tunnel"]!.ToString(), h.TunnelResult());
        }
        foreach (var rec in ((JsonArray)Golden["timeline"]!).Cast<JsonObject>()) Assert.Equal(rec["text"]?.ToString(), new WarpHopHealth().Timeline(rec["line"]!.ToString(), rec["seconds"]!.GetValue<double>()));
        foreach (var rec in ((JsonArray)Golden["registration"]!).Cast<JsonObject>()) Assert.Equal(rec["word"]!.ToString(), WarpHopHealth.RegistrationResult(rec["ok"]!.GetValue<bool>(), rec["detail"]!.ToString()));
        Assert.Contains(((JsonArray)Golden["health"]!).Cast<JsonObject>(), r => ((JsonArray)r["outputs"]!).Any(o => o is not null));   // a warning was really given
    }

    [Fact]
    public void The_delivered_account_is_checked_written_kept_and_replaced_once_like_in_Python()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-warpacc-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "warp-entry-profile.json.edge"), "edge");
        try
        {
            foreach (var rec in ((JsonArray)Golden["delivery"]!).Cast<JsonObject>())
            {
                var headers = rec["headers"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); var name = rec["name"]!.ToString(); var o = WarpDelivery.Apply(headers, dir);
                Assert.True(o.Status == rec["status"]!.ToString() && o.Detail == rec["detail"]!.ToString() && o.WroteWireGuard == rec["wg"]!.GetValue<bool>() && o.WroteMasque == rec["mq"]!.GetValue<bool>(), $"{name}: {o}");
                var files = Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal).ToDictionary(f => Path.GetFileName(f), f => File.ReadAllText(f)); var want = rec["files"]!.AsObject();
                Assert.True(files.Count == want.Count && want.All(kv => files.TryGetValue(kv.Key, out var t) && t == kv.Value!.ToString()), $"{name}: files {string.Join(",", files.Keys)}");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
