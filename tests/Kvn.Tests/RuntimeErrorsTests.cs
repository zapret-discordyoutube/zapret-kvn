using System.Text.Json.Nodes;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The core error classifier, the bounded journal and the repeated-notice filter against the REAL Python module over 137 real core lines (taken from the repository's tests and sources) and a scripted journal with a controlled clock
/// (tools/golden_runtime_errors.py).
public class RuntimeErrorsTests
{
    static readonly JsonNode G = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!;

    [Fact]
    public void Every_real_core_line_gets_the_same_code_action_and_flags_as_Python()
    {
        int n = 0; var codes = new HashSet<string>();
        foreach (var row in (JsonArray)G["rows"]!)
        {
            var m = row!["m"]!.ToString(); var (code, action) = RuntimeErrors.Classify(m); var want = (JsonArray)row["c"]!; codes.Add(code);
            Assert.True(want[0]!.ToString() == code && want[1]!.ToString() == action, $"«{(m.Length > 100 ? m[..100] : m)}»: {code}/{action}, Python {want[0]}/{want[1]}");
            Assert.True((bool)row["err"]! == RuntimeErrors.IsCoreErrorLine(m), "error line: " + m); Assert.True((bool)row["dep"]! == RuntimeErrors.IsDeprecationNotice(m), "deprecation: " + m); n++;
        }
        Assert.True(n >= 140 && codes.Count >= 10, $"{n} lines, {codes.Count} codes");
    }

    /// A wrong password on OUR loopback SOCKS relay inbound is a local fact, never «the server refused the key» (vpnbot 2026-12-05: VLESS relay rows dapog carried core_code auth; a VLESS server never tells
    /// a client its key is wrong). The two lines are what the real Xray 26.11.9 (676eaf6, the shipped core) printed on win10 when curl came to its password inbound with a wrong password.
    [Fact]
    public void Xray_refusing_a_local_client_on_the_relay_inbound_is_a_local_code_not_a_key_verdict()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "corpus", "xray-socks-inbound-wrong-password.log")).Where(l => l.Contains("invalid username or password")).ToList();
        Assert.Equal(2, lines.Count);
        foreach (var l in lines) Assert.Equal(("LOCAL_RELAY_AUTH_REJECTED", "stop"), RuntimeErrors.Classify(l));
        Assert.Equal("", Kvn.Services.Reports.CoreErrClass.Of(lines));
        Assert.Equal("TARGET_AUTH_REJECTED", RuntimeErrors.Classify("[hysteria][attempt=1 stage=remote_handshake] ERROR authentication failed").Code);
    }

    [Fact]
    public void The_journal_groups_by_text_without_numbers_evicts_the_least_recently_seen_and_keeps_the_order_like_Python()
    {
        double clock = 1000.0; var journal = new RuntimeErrors.Journal(5, () => clock);
        foreach (var step in (JsonArray)G["journal"]!)
        {
            clock += 1.5; var kw = (JsonObject)step!["kw"]!; int I(string k) => kw[k]?.GetValue<int>() ?? 0;
            journal.Record(RuntimeErrors.CoreFailure(step["component"]!.ToString(), step["stage"]!.ToString(), step["message"]!.ToString(), I("session_generation"), I("target_generation"), kw["target_id"]?.ToString() ?? ""));
            Assert.Equal((int)step["len"]!, journal.Count);
            var got = journal.Snapshot().Select(x => $"{x.Failure.Component}|{x.Failure.Stage}|{x.Failure.Message}|{x.Failure.Code}|{x.Failure.Action}|{x.Failure.SessionGeneration}|{x.Failure.TargetGeneration}|{x.Failure.TargetId}|{x.FirstSeen.ToString(System.Globalization.CultureInfo.InvariantCulture)}|{x.LastSeen.ToString(System.Globalization.CultureInfo.InvariantCulture)}|{x.Occurrences}").ToList();
            var want = ((JsonArray)step["snap"]!).Select(x => string.Join('|', ((JsonArray)x!).Select(y => y is JsonValue v && v.TryGetValue<double>(out var d) && y.GetValueKind() == System.Text.Json.JsonValueKind.Number ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : y!.ToString()))).ToList();
            Assert.Equal(want, got);
        }
    }

    [Fact]
    public void The_repeated_notice_filter_lets_the_first_text_through_and_counts_the_rest_like_Python()
    {
        var f = G["filter"]!; var filter = new RuntimeErrors.RepeatedNoticeFilter(); var seq = new List<bool>();
        foreach (var l in (JsonArray)f["lines"]!) seq.Add(filter.FirstTime(l![0]!.ToString(), l[1]!.ToString()));
        Assert.Equal(((JsonArray)f["seq"]!).Select(x => (bool)x!), seq);
        var drain = f["drain"]!; Assert.Equal(((JsonArray)drain["xray"]!).Select(x => x!.ToString()), filter.DrainSummary("xray")); Assert.Equal(((JsonArray)drain["singbox"]!).Select(x => x!.ToString()), filter.DrainSummary("singbox"));
        Assert.Equal(((JsonArray)drain["again"]!).Select(x => x!.ToString()), filter.DrainSummary("xray")); Assert.Equal((bool)drain["after"]![0]!, filter.FirstTime("xray", "other 9"));
    }
}
