using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The reporter's flow: what is written, what is sent, to which name, by which route, in which shape and in which order; the split of a refused batch, the clock correction, the feed of ingest names, the rarity of the path check, the app errors. The ingest
/// here is a test double (the real one is vpnbot's production service, which a Dev build must not talk to): this proves the sender's behaviour and the body shape (checked against the Python-equal `ReportContract`), not that vpnbot accepts a report.
public class ClientReporterTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "kvn-reporter-" + Guid.NewGuid().ToString("N")[..8]); long _now = 1_800_000_000_000;
    readonly List<string> _log = new();   // what the reporter says: shown when a wait times out, so a failure explains itself
    public ClientReporterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    sealed class FakeIngest : IReportTransport
    {
        public readonly List<(string Host, JsonNode Body, int? Proxy)> Posts = new(); public readonly List<string> Gets = new(); public Func<string, JsonNode, int, (int? Status, byte[]? Body, string? Date)> OnPost = (h, b, i) => (202, null, null);
        public Func<string, byte[]?> OnGet = url => url.Contains("/v1/network") ? Encoding.UTF8.GetBytes("{\"network_token\":\"net.tok-1\"}") : null;
        public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct) { var json = JsonNode.Parse(body)!; int index; lock (Posts) { index = Posts.Count; Posts.Add((host, json, proxyPort)); } var reply = OnPost(host, json, index); if (reply.Status == 202 && reply.Body is null) reply = (202, VerdictsFor(json), reply.Date); return Task.FromResult(reply); }
        public Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct) { lock (Gets) Gets.Add(url); return Task.FromResult(OnGet(url)); }
        /// The small question that finds the way: null = this name does not answer on this road.
        public Func<string, int?, int?> OnLines = (host, port) => 304; public readonly List<string> Asked = new();
        public Task<(int? Status, byte[]? Body, string? Etag)> GetLinesAsync(string host, string? etag, int? proxyPort, CancellationToken ct) { lock (Asked) Asked.Add(host); return Task.FromResult<(int?, byte[]?, string?)>((OnLines(host, proxyPort), null, null)); }
        static byte[] VerdictsFor(JsonNode body) => Encoding.UTF8.GetBytes(new JsonObject { ["verdicts"] = new JsonArray(((JsonArray)body["reports"]!).Select(_ => (JsonNode)new JsonObject { ["detail"] = "path_blocked", ["level"] = "warning", ["confidence"] = "high", ["text"] = "Сервер недоступен из вашей сети" }).ToArray()) }.ToJsonString());
    }

    ClientReporter Make(FakeIngest ingest, bool enabled = true, Func<bool>? direct = null, int? tunnelPort = null, BlockProbe? probe = null, Func<int?, Task<Check?>>? flow = null, Action<FailureReport?>? onFailure = null, NoDataProbe? noData = null)
    {
        var r = new ClientReporter(_dir, "0.9.0.3", () => tunnelPort, direct, l => { lock (_log) _log.Add(l); }, () => _now, ingest, probe, flow ?? (_ => Task.FromResult<Check?>(null)), noData, enabled: enabled, random: new Random(3), context: () => new AttemptDetails(null, null, null, null, "wifi", new ReportSettings("proxy", null, "off"), new[] { ("os", "10.0.1") }));
        if (onFailure is not null) r.FailureChanged += onFailure; return r;
    }

    static readonly ServerRef Own = new("srv-1", "vless"); static ProbeTarget Target(string host = "203.0.113.9", int port = 8443, string carrier = "tcp") => new(host, port, "srv.test", true, carrier == "udp", "vless", "tcp", "reality", carrier);
    async Task Until(Func<bool> condition, int ms = 60_000) { var end = Environment.TickCount64 + ms; while (!condition() && Environment.TickCount64 < end) await Task.Delay(20); string[] said; lock (_log) said = _log.ToArray(); Assert.True(condition(), "the condition did not come true in time; the reporter said: " + string.Join(" | ", said) + $" (thread pool: {System.Threading.ThreadPool.ThreadCount} threads, {System.Threading.ThreadPool.PendingWorkItemCount} waiting)"); }

    [Fact]
    public async Task A_disabled_reporter_writes_and_sends_nothing_but_the_notice_still_works()
    {
        var ingest = new FakeIngest(); var seen = new List<FailureReport?>(); var r = Make(ingest, enabled: false, onFailure: seen.Add);
        await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT"), 1500, _now - 2000, target: Target());
        Assert.Empty(ingest.Posts); Assert.Empty(ingest.Gets); Assert.False(File.Exists(Path.Combine(_dir, "queue.jsonl"))); Assert.NotEmpty(seen); Assert.Equal(SendStatus.Available, seen[^1]!.Status);   // the failure is shown, nothing is kept or sent
    }

    [Fact]
    public async Task A_success_of_an_own_server_is_sent_directly_with_the_token_the_install_id_and_the_flow_fact()
    {
        var ingest = new FakeIngest(); var r = Make(ingest, probe: new BlockProbe(() => new[] { "front.test" }), flow: _ => Task.FromResult<Check?>(new Check("answered", 800, 65536)), tunnelPort: 7777);
        await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 1000, target: Target()); await Until(() => ingest.Posts.Count >= 1);
        var report = (JsonObject)((JsonArray)ingest.Posts[0].Body["reports"]!)[0]!; Assert.Equal(3, (int)report["schema"]!); Assert.Equal("srv-1", report["server_id"]!.ToString()); Assert.Equal("vless", report["product"]!.ToString()); Assert.Equal("connected", report["outcome"]!.ToString()); Assert.Equal("tcp", report["carrier"]!.ToString());
        Assert.Equal("direct", report["sent_via"]!.ToString()); Assert.Equal("net.tok-1", report["network_token"]!.ToString()); Assert.Equal(File.ReadAllText(Path.Combine(_dir, "install-id")).Trim(), report["install_id"]!.ToString()); Assert.Equal("zapret-kvn-next", report["app"]!["name"]!.ToString());
        Assert.Equal(65536, (int)report["checks"]!["flow"]!["b"]!); Assert.Equal("wifi", report["network_type"]!.ToString()); Assert.Equal("203.0.113.9", report["server_ip"]!.ToString()); Assert.Equal(8443, (int)report["port"]!); Assert.Equal("proxy", report["settings"]!["mode"]!.ToString());
        Assert.Matches("^[0-9a-f]{32}$", report["report_id"]!.ToString()); Assert.Null(ingest.Posts[0].Proxy); Assert.Contains(ingest.Gets, g => g.Contains("/v1/network?install_id=")); await Until(() => !File.Exists(Path.Combine(_dir, "queue.jsonl")));   // accepted: gone from the queue
        Assert.True(IngestHosts.Seed.Contains(ingest.Posts[0].Host));
    }

    [Fact]
    public async Task A_foreign_server_that_works_is_said_by_protocol_alone_and_again_right_after_its_failure()
    {
        ReportChecks.ForeignConnectedLive = true;
        try
        {
            var ingest = new FakeIngest(); var r = Make(ingest); List<string> Worked() { lock (ingest.Posts) return ingest.Posts.Select(p => p.Body.ToJsonString()).Where(b => b.Contains("foreign_connected")).ToList(); }
            r.OnForeignConnected("awg"); await Until(() => Worked().Count == 1); r.OnForeignConnected("awg");
            var item = JsonNode.Parse(Worked()[0])!["reports"]!.AsArray().Single()!.AsObject(); Assert.Equal(new[] { "app", "install_id", "kind", "observed_at", "protocol", "report_id", "schema", "sent_via" }, item.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));
            await r.OnAttempt(null, "awg", new ReportContract.AttemptFacts(TrafficFailed: true), 15000, _now - 15000, target: new ProbeTarget("203.0.113.7", 51820, null, false, true, "awg", "udp", "none", "udp"), name: "Мой дом NL");
            r.OnForeignConnected("awg"); await Until(() => Worked().Count == 2); await Task.Delay(200); Assert.Equal(2, Worked().Count);
            Assert.All(Worked(), b => { foreach (var secret in new[] { "203.0.113.7", "51820", "дом", "server_ip", "host", "network_token" }) Assert.DoesNotContain(secret, b); });
            ReportChecks.ForeignConnectedLive = false; r.OnForeignConnected("vless"); await Task.Delay(200); Assert.Equal(2, Worked().Count);
        }
        finally { ReportChecks.ForeignConnectedLive = false; }
    }

    [Fact]
    public async Task A_failure_goes_at_once_as_a_first_copy_and_whole_after_the_path_check_with_the_same_report_id_and_vpnbots_verdict_on_the_notice()
    {
        var ingest = new FakeIngest(); var seen = new List<FailureReport?>();
        var probe = new BlockProbe(() => new[] { "front.test" }, new Random(1), connect: (a, p, t) => { var end = Environment.TickCount64 + 10000; while (Environment.TickCount64 < end) { lock (ingest.Posts) if (ingest.Posts.Count >= 1) break; Thread.Sleep(5); } throw new SocketException((int)SocketError.ConnectionRefused); }   /* a real probe takes seconds, the first copy is sent within milliseconds: the test probe waits for it, so the order does not depend on the machine's load */, systemLookup: _ => Task.FromResult(new HashSet<string> { "198.51.100.1" }), hello: (s, n) => Task.FromResult("answered"), pause: _ => Task.CompletedTask);
        var r = Make(ingest, probe: probe, onFailure: seen.Add);
        await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT"), 4000, _now - 5000, target: Target(), attempt: 1); await Until(() => ingest.Posts.Count >= 2);
        var first = (JsonObject)((JsonArray)ingest.Posts[0].Body["reports"]!)[0]!; var second = (JsonObject)((JsonArray)ingest.Posts[1].Body["reports"]!)[0]!;
        Assert.False((bool)first["complete"]!); Assert.True((bool)second["complete"]!); Assert.Equal(first["report_id"]!.ToString(), second["report_id"]!.ToString()); Assert.Equal("failed", first["outcome"]!.ToString()); Assert.Equal("TARGET_NETWORK_TIMEOUT", first["core_code"]!.ToString());
        Assert.Null(first["checks"]); Assert.Equal("refused", second["checks"]!["control_front"]!["r"]!.ToString()); Assert.Equal("refused", second["checks"]!["control_neutral"]!["r"]!.ToString()); Assert.Null(second["checks"]!["tcp_target"]);   // the front is cut: the neutral site is asked (a connect error counts there too), the server is never touched
        Assert.Equal(first["attempted_at"]!.ToString(), second["attempted_at"]!.ToString()); await Until(() => seen.Any(f => f?.DiagnosisText == "Сервер недоступен из вашей сети")); Assert.Contains(seen, f => f is { Checking: true }); Assert.Equal(1, seen.First(f => f is not null)!.Attempt);
        r.BeginAttempt(2); Assert.Null(seen[^1]);   // a new attempt: the old failure leaves the notice
    }

    [Fact]
    public async Task A_refused_batch_is_split_until_the_bad_report_stands_alone_and_only_that_one_is_dropped()
    {
        var ingest = new FakeIngest(); int refusals = 0; ingest.OnPost = (h, body, i) => { var bad = ((JsonArray)body["reports"]!).Any(x => x!["server_id"]!.ToString() == "bad-one"); if (bad) refusals++; return (bad ? 400 : 202, null, null); };
        var r = Make(ingest); _ = r;   // five reports are queued first, then sent in one go
        var queue = new ReportQueue(Path.Combine(_dir, "queue.jsonl")); string[] ids = { "srv-a", "srv-b", "bad-one", "srv-d", "srv-e" };
        foreach (var id in ids) queue.Add(new AttemptRecord(id, "vless", Outcome.Connected, "", "", 100, _now - 1000, "", null, null, ReportContract.NewReportId(), "", "tcp", "", null, null));
        await r.Flush(); await Until(() => !File.Exists(Path.Combine(_dir, "queue.jsonl"))); var delivered = ingest.Posts.Where(p => !((JsonArray)p.Body["reports"]!).Any(x => x!["server_id"]!.ToString() == "bad-one")).SelectMany(p => ((JsonArray)p.Body["reports"]!).Select(x => x!["server_id"]!.ToString())).ToList();
        Assert.Equal(new[] { "srv-a", "srv-b", "srv-d", "srv-e" }.OrderBy(x => x), delivered.OrderBy(x => x)); Assert.True(refusals >= 2);   // the whole batch was refused, then halves, until the bad one was alone
    }

    [Fact]
    public async Task In_a_TUN_session_a_closed_straight_road_leaves_the_tunnel_and_a_busy_ingest_keeps_the_queue()
    {
        var ingest = new FakeIngest { OnLines = (_, port) => port is null ? null : 304 }; var r = Make(ingest, direct: () => false, tunnelPort: 7777);
        await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 1000, target: Target()); await Until(() => ingest.Posts.Count >= 1);
        Assert.All(ingest.Posts, p => { Assert.Equal(7777, p.Proxy); Assert.Equal("tunnel", ((JsonArray)p.Body["reports"]!)[0]!["sent_via"]!.ToString()); }); await Until(() => { lock (ingest.Gets) return ingest.Gets.Any(g => g.Contains("/v1/network")); });   // the token is asked straight, past our own TUN (owner 2026-12-25), beside the report, which does not wait for it
        var busy = new FakeIngest { OnPost = (h, b, i) => (429, null, null) }; var r2 = Make(busy, direct: () => true);
        await r2.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 500, target: Target("203.0.113.10")); await Until(() => busy.Posts.Count >= 1); await Task.Delay(300); Assert.Single(busy.Posts); Assert.True(File.Exists(Path.Combine(_dir, "queue.jsonl")));   // 429: kept, one try, no hammering
    }

    [Fact]
    public async Task When_no_name_answers_the_feed_of_names_is_asked_and_the_send_goes_on_with_the_learnt_ones()
    {
        var ingest = new FakeIngest(); bool feedAsked = false; var learnt = "{\"domains\":[\"learn.test\"],\"services\":{\"reports\":{\"hosts\":[\"a1.learn.test\",\"b2.learn.test\"]}}}";
        ingest.OnGet = url => url.Contains("/v1/network") ? null : IngestHosts.Feeds.Contains(url) ? Task.FromResult(feedAsked = true).Result ? Encoding.UTF8.GetBytes(learnt) : null : null; ingest.OnLines = (h, _) => h.EndsWith(".learn.test") ? 304 : null;
        var r = Make(ingest); await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 1000, target: Target()); await Until(() => ingest.Posts.Any(p => p.Host.EndsWith(".learn.test")));
        Assert.True(feedAsked); Assert.Equal(IngestHosts.TriesPerPath * 2 > 0, true); Assert.Contains(IngestHosts.Seed, h => ingest.Asked.Contains(h)); Assert.Single(ingest.Posts);   // the seed names were tried first and were silent; the report itself went once
        Assert.True(File.Exists(Path.Combine(_dir, "ingest-hosts")));
    }

    [Fact]
    public async Task A_clock_running_ahead_is_corrected_from_the_ingests_date_and_the_batch_is_sent_once_more_in_its_time()
    {
        var ingest = new FakeIngest(); long serverNow = _now - 10 * 60 * 1000;   // the PC runs ten minutes ahead of the ingest
        ingest.OnPost = (h, b, i) => i == 0 ? (400, null, DateTimeOffset.FromUnixTimeMilliseconds(serverNow).ToString("r")) : (202, null, DateTimeOffset.FromUnixTimeMilliseconds(serverNow).ToString("r"));
        var r = Make(ingest); await r.OnAttempt(Own, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 1000, target: Target()); await Until(() => ingest.Posts.Count >= 2);
        var t1 = DateTimeOffset.Parse(((JsonArray)ingest.Posts[0].Body["reports"]!)[0]!["attempted_at"]!.ToString()); var t2 = DateTimeOffset.Parse(((JsonArray)ingest.Posts[1].Body["reports"]!)[0]!["attempted_at"]!.ToString());
        Assert.InRange((t1 - t2).TotalMinutes, 9.5, 10.5);   // the second copy carries the ingest's time
    }

    [Fact]
    public async Task The_path_check_is_rare_one_per_install_in_ten_minutes_and_one_per_server_a_day()
    {
        var ingest = new FakeIngest(); int probes = 0;
        var probe = new BlockProbe(() => new[] { "front.test" }, new Random(1), connect: (a, p, t) => { probes++; throw new SocketException((int)SocketError.ConnectionRefused); }, systemLookup: _ => Task.FromResult(new HashSet<string> { "198.51.100.1" }), hello: (s, n) => Task.FromResult("answered"), pause: _ => Task.CompletedTask);
        var r = Make(ingest, probe: probe); var facts = new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT");
        await r.OnAttempt(Own, "vless", facts, 4000, _now - 5000, target: Target(), attempt: 1); await Until(() => { lock (ingest.Posts) return ingest.Posts.Any(x => ((JsonArray)x.Body["reports"]!).Any(rep => rep?["checks"] is JsonObject c && c.Count > 0)); }, 20000); int after = probes; Assert.True(after > 0);   // the whole report with the check results; the first copy may never be sent at all: a completion that comes before the first send replaces it (one record per attempt)
        int sent; lock (ingest.Posts) sent = ingest.Posts.Count;
        _now += 5 * 60 * 1000; await r.OnAttempt(Own, "vless", facts, 4000, _now - 5000, target: Target("203.0.113.20"), attempt: 2); await Until(() => { lock (ingest.Posts) return ingest.Posts.Count > sent; }, 20000); await Task.Delay(300); Assert.Equal(after, probes);   // another server, but within ten minutes of the last check: no probe
        _now += 6 * 60 * 1000; await r.OnAttempt(Own, "vless", facts, 4000, _now - 5000, target: Target(), attempt: 3); await Task.Delay(500); Assert.Equal(after, probes);   // the first server again, a day has not passed
        _now += 25L * 3600 * 1000; await r.OnAttempt(Own, "vless", facts, 4000, _now - 5000, target: Target(), attempt: 4); await Until(() => probes > after, 20000);
    }

    [Fact]
    public async Task An_app_error_goes_after_the_reports_once_a_day_with_its_count()
    {
        var ingest = new FakeIngest(); var r = Make(ingest);
        r.OnAppError(new AppError("update", "update:failed")); await Until(() => ingest.Posts.Count >= 1);
        var item = (JsonObject)((JsonArray)ingest.Posts[0].Body["reports"]!)[0]!; Assert.Equal("app_error", item["kind"]!.ToString()); Assert.Equal("update:failed", item["code"]!.ToString()); Assert.Equal(1, (int)item["count"]!); Assert.Equal("direct", item["sent_via"]!.ToString());
        r.OnAppError(new AppError("update", "update:failed")); await Task.Delay(400); Assert.Single(ingest.Posts);   // the same code and version waits a day: counted, not sent
        _now += 25L * 3600 * 1000; r.OnAppError(new AppError("update", "update:failed")); await Until(() => ingest.Posts.Count >= 2); Assert.Equal(2, (int)((JsonArray)ingest.Posts[1].Body["reports"]!)[0]!["count"]!);
    }

    [Fact]
    public async Task A_flush_requested_while_another_runs_is_repeated_not_dropped_even_when_it_comes_after_the_last_read_of_the_queue()
    {
        // the race that made the path-check completion wait for an unrelated flush: the second request arrives after the running pass looked at the queue for the last time
        var gate = new FlushGate(); int passes = 0; int inside = 0, maxInside = 0;
        async Task Pass()
        {
            int n = Interlocked.Increment(ref passes); int now = Interlocked.Increment(ref inside); maxInside = Math.Max(maxInside, now); await Task.Yield();
            if (n == 1) await gate.RunAsync(Pass);   // a request made from inside the running pass: the pass is already past its read, so only a repeat can carry it
            Interlocked.Decrement(ref inside);
        }
        await gate.RunAsync(Pass);
        Assert.Equal(2, passes); Assert.Equal(1, maxInside);   // repeated once, never two at a time
        await gate.RunAsync(Pass); Assert.Equal(3, passes);    // and an idle gate runs at once
        var many = Enumerable.Range(0, 200).Select(_ => Task.Run(() => gate.RunAsync(Pass))).ToArray(); await Task.WhenAll(many);
        Assert.Equal(1, maxInside); Assert.InRange(passes, 4, 3 + 200 * 2);
    }
}
