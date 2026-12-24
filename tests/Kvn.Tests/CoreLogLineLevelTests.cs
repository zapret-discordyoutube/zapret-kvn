using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-11-30 («fixing the error», a screenshot of the journal): the red ERROR rows «use of closed network connection» of the local proxy were a program on the PC closing its own connection, not a failure.
public class CoreLogLineLevelTests
{
    [Fact]
    public void The_real_row_of_the_owners_journal_is_no_longer_an_error()
    {
        var (level, text) = CoreLogLine.Parse("-0500 2026-11-30 02:09:22 ERROR inbound/http[http-in]: process connection from 127.0.0.1:13857: read http request: read tcp4 127.0.0.1:1391->127.0.0.1:13857: use of closed network connection");
        Assert.Equal("INFO", level); Assert.StartsWith("inbound/http[http-in]:", text);
        Assert.Equal(("LOCAL_CLIENT_CONNECTION_CLOSED", "record_only"), RuntimeErrors.Classify(text));   // the shared catalog says what it is; the evidence journal still records it
    }

    /// The most frequent «error» of Windows in the counts of 2026-12-23 (258 installs of 1.0.8, 138 of 1.0.11): a program (often our own look whether the port is open) connects to the local proxy and leaves without a request. Real lines of the
    /// owner's journal, addresses as they were (loopback). A request that got no answer stays an error.
    [Theory]
    [InlineData("-0500 2026-12-22 08:58:23 ERROR inbound/http[http-in]: process connection from 127.0.0.1:13857: read http request: EOF", "INFO")]
    [InlineData("-0500 2026-12-22 08:58:23 ERROR inbound/http[http-in]: process connection from 127.0.0.1:13857: (Get \"http://cp.cloudflare.com/generate_204\": EOF | write tcp4 127.0.0.1:1391->127.0.0.1:13857: wsasend: An established connection was aborted by the software in your host machine.)", "INFO")]
    [InlineData("-0500 2026-12-22 08:58:23 ERROR inbound/http[http-in]: process connection from 127.0.0.1:13857: Get \"http://cp.cloudflare.com/generate_204\": EOF", "ERROR")]
    public void A_program_that_left_the_local_proxy_is_not_an_error_and_a_request_without_an_answer_is(string line, string level) => Assert.Equal(level, CoreLogLine.Parse(line).Level);

    /// Our own rules at work, counted as failures of the core by the intake of 1.0.12 (2026-12-24): what the «block» rule stopped and UDP on the way to a server that carries TCP only. A refused password of a real server stays an error.
    [Theory]
    [InlineData("-0500 2026-12-24 08:58:23 ERROR connection: open connection to 192.0.2.1:443 using outbound/block[block]: operation not permitted", "INFO")]
    [InlineData("-0500 2026-12-24 08:58:23 ERROR router: UDP is not supported by outbound: proxy", "INFO")]
    [InlineData("-0500 2026-12-24 08:58:23 ERROR connection: open connection to 192.0.2.1:443 using outbound/shadowsocks[proxy]: operation not permitted", "ERROR")]
    public void What_our_own_rules_refused_is_not_an_error(string line, string level) => Assert.Equal(level, CoreLogLine.Parse(line).Level);

    [Fact]
    public void Over_every_recorded_core_line_a_record_only_failure_is_never_shown_as_an_error_and_every_other_error_still_is()
    {
        var rows = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!["rows"]!.AsArray(); int demoted = 0, kept = 0;
        foreach (var row in rows)
        {
            var m = row!["m"]!.ToString(); var (level, text) = CoreLogLine.Parse(m); var (code, action) = RuntimeErrors.Classify(text);
            if (action == "record_only") { Assert.NotEqual("ERROR", level); demoted++; }
            else if (System.Text.RegularExpressions.Regex.IsMatch(m, @"^(?:[+-]\d{4} )?\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} ERROR ")) { Assert.Equal("ERROR", level); kept++; }
        }
        Assert.True(demoted >= 4, $"only {demoted} record-only rows in the corpus"); Assert.True(kept >= 1, "no sing-box ERROR row stays an error in the corpus");
    }
}
