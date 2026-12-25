using System.Text.Json.Nodes;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The real plans of the corpus: what the core is started with differs from the plan only by the marks of the gate.
public class ServerGateTests
{
    [Fact]
    public void Every_plan_of_the_corpus_marks_what_reaches_a_server_and_nothing_else()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!; int hybrid = 0, native = 0;
        foreach (var rec in golden["records"]!.AsArray().Where(r => r!["error"] is null))
        {
            var config = (JsonObject)rec!["plan"]!["singbox_config"]!; var before = config.ToJsonString(); var marked = ServerGate.Mark(config); Assert.Equal(before, config.ToJsonString());
            var outbounds = marked["outbounds"]!.AsArray().OfType<JsonObject>().ToList(); var gated = outbounds.Where(o => o.ContainsKey(ServerGate.Field)).ToList();
            Assert.DoesNotContain(gated, o => o["tag"]?.ToString() == "direct" || o["server"]?.ToString() == "127.0.0.1");
            if (rec["plan"]!["outcome"]!.ToString() == "hybrid_xray_sidecar")
            {
                hybrid++; Assert.Equal(ServerGate.DirectTag, Assert.Single(gated)["tag"]!.ToString());
                Assert.Single(marked["route"]!["rules"]!.AsArray().OfType<JsonObject>(), r => r["outbound"]?.ToString() == ServerGate.DirectTag);
                foreach (var r in marked["route"]!["rules"]!.AsArray().OfType<JsonObject>()) if (r["outbound"]?.ToString() == ServerGate.DirectTag) r["outbound"] = "direct";
                marked["outbounds"]!.AsArray().Remove(marked["outbounds"]!.AsArray().First(o => o!["tag"]?.ToString() == ServerGate.DirectTag)); Assert.Equal(before, marked.ToJsonString());
            }
            else { if (gated.Count > 0) native++; foreach (var o in gated) o.Remove(ServerGate.Field); Assert.Equal(before, marked.ToJsonString()); }
        }
        Assert.True(hybrid > 10, "the corpus has Xray plans"); Assert.True(native > 5, $"the corpus has native TCP servers ({native})");
    }
}
