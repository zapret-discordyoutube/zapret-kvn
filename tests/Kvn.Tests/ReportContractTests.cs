using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The report contract against the REAL `xray_fluent.client_reports` (recorded by tools/golden_reports.py): validity of 280 records (the valid ones and every mutation), the batch text of every valid record, queue lines and their round trip,
/// the server-id header (zlib, base64url, bad shapes), the ingest's verdicts, the ingest names, the split delivery, the queue / token / host-cache files. What the receiver (vpnbot) does with a batch is not here: that stays unproven for Dev builds.
public class ReportContractTests
{
    static readonly JsonNode G = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "reports.golden.json")))!;
    static readonly AppIdentity App = new(G["app"]![0]!.ToString(), G["app"]![1]!.ToString(), G["app"]![2]!.ToString());
    static string Install => G["install"]!.ToString(); static long Now => (long)G["now"]!;

    static string? S(JsonNode? n) => n is null ? null : n.ToString();
    public static AttemptRecord Decode(JsonNode j)
    {
        var d = j["details"]!; ReportSettings? settings = d["settings"] is JsonObject so ? new ReportSettings(S(so["mode"]), S(so["dns"]), S(so["masking"]), so["quic_blocked"]?.GetValue<bool>(), so["ipv6"]?.GetValue<bool>(), so["warp_entry"]?.GetValue<bool>()) : null;
        int? Int(JsonNode? n) => n is null ? null : n.GetValueKind() == System.Text.Json.JsonValueKind.Number ? (int)n.GetValue<long>() : -1;   // a bool or a string is a wrong type: it drops out of `Cleaned`, which makes the record invalid like in Python
        var details = new AttemptDetails(S(d["server_ip"]), Int(d["port"]), S(d["transport"]), S(d["security"]), S(d["network_type"]), settings, ((JsonArray)d["versions"]!).Select(v => (v![0]!.ToString(), v[1]!.ToString())).ToList(), Int(d["warp_retries"]));
        var f = j["foreign"] as JsonObject; var checks = ((JsonArray)j["checks"]!).Select(c => (c![0]!.ToString(), new Check(c[1]!["r"]!.ToString(), (long)c[1]!["ms"]!, c[1]!["b"]?.GetValue<long>(), c[1]!["same"]?.GetValue<bool>()))).ToList();
        return new AttemptRecord(S(j["server_id"])!, S(j["product"])!, S(j["outcome"]) switch { "connected" => Outcome.Connected, "failed" => Outcome.Failed, _ => Outcome.Cancelled }, S(j["failed_step"])!, S(j["detail"])!, (long)j["elapsed_ms"]!, (long)j["attempted_at_ms"]!, S(j["network_token"])!,
            f is null ? null : new ForeignServer(S(f["host"])!, S(f["protocol"])!, S(f["name"])!), details, S(j["report_id"])!, S(j["via"])!, S(j["carrier"])!, S(j["core_code"])!, checks, j["complete"]?.GetValue<bool>());
    }

    [Fact]
    public void Validity_batch_text_queue_line_and_round_trip_of_every_record_equal_Python()
    {
        int valid = 0, n = 0;
        foreach (var c in (JsonArray)G["cases"]!)
        {
            var r = Decode(c!["rec"]!); string where = $"case {n++}: {c["rec"]!.ToJsonString()[..Math.Min(200, c["rec"]!.ToJsonString().Length)]}";
            Assert.True((bool)c["valid"]! == ReportContract.IsValid(r), where + " valid");
            if ((bool)c["valid"]!) Assert.Equal(c["queue"]!.ToString(), ReportContract.QueueLine(r));   // an invalid record is never queued, its line text is not compared
            var fresh = (JsonArray)c["fresh"]!; Assert.True((bool)fresh[0]! == ReportContract.IsFresh(r, Now), where + " fresh"); Assert.True((bool)fresh[1]! == ReportContract.IsFresh(r, Now + 7L * 24 * 3600 * 1000), where + " fresh later");
            if (!(bool)c["valid"]!) continue; valid++;
            Assert.Equal(c["batch"]!.ToString(), ReportContract.BatchJson(Install, App, new[] { r }, "direct", 90_000));
            Assert.Equal(c["batch_tunnel"]!.ToString(), ReportContract.BatchJson(Install, App, new[] { r }, "tunnel", 0, r.ReportId.Length > 0 ? new Dictionary<string, long> { [r.ReportId] = 120_000 } : null));
            var back = ReportContract.ParseQueueLine(c["queue"]!.ToString()); Assert.True((bool)c["roundtrip"]! == (back is not null && ReportContract.QueueLine(back) == ReportContract.QueueLine(r)), where + " round trip");
        }
        Assert.True(valid >= 30 && n >= 250, $"{valid} valid of {n}");
    }

    [Fact]
    public void Batches_the_size_limited_head_of_the_queue_and_hand_made_queue_lines_equal_Python()
    {
        var valid = ((JsonArray)G["cases"]!).Where(c => (bool)c!["valid"]!).Select(c => Decode(c!["rec"]!)).ToList();
        foreach (var b in (JsonArray)G["batches"]!)
        {
            int count = (int)b!["count"]!; var group = valid.Take(count).ToList(); Assert.Equal(b["text"]!.ToString(), ReportContract.BatchJson(Install, App, group, "direct"));
            var sizes = new[] { 500, 1500, 3000, 8192, 100000 }; var want = ((JsonArray)b["take"]!).Select(x => (int)x!).ToList();
            Assert.Equal(want, sizes.Select(s => ReportContract.TakeBatch(group, 50, s, part => Encoding.UTF8.GetByteCount(ReportContract.BatchJson(Install, App, part, "direct"))).Count).ToList());
        }
        foreach (var p in (JsonArray)G["queue_lines"]!)
        {
            var parsed = ReportContract.ParseQueueLine(p!["line"]!.ToString()); string line = p["line"]!.ToString();
            Assert.True((bool)p["ok"]! == (parsed is not null), "queue line " + line); if (parsed is not null) Assert.Equal(p["queue"]!.ToString(), ReportContract.QueueLine(parsed));
        }
    }

    [Fact]
    public void The_server_id_header_the_verdicts_the_ingest_names_and_the_helpers_equal_Python()
    {
        foreach (var kv in (JsonObject)G["ids"]!)
        {
            var value = kv.Value!["value"]?.ToString(); var got = ReportContract.ParseServerIds(value); var want = (JsonObject)kv.Value["out"]!;
            Assert.True(want.Count == got.Count, $"header {kv.Key}: {got.Count} entries, Python {want.Count}");   // (messages name the case: a header test fails far from its cause)
            foreach (var w in want) { Assert.True(got.TryGetValue(w.Key, out var r), $"header {kv.Key}: missing «{w.Key}»"); Assert.Equal(new[] { w.Value![0]!.ToString(), w.Value[1]!.ToString(), w.Value[2]!.ToString() }, new[] { r!.ServerId, r.Product, r.Via }); }
        }
        foreach (var r in (JsonArray)G["replies"]!)
        {
            var body = r!["body"] is null ? null : Encoding.UTF8.GetBytes(r["body"]!.ToString()); var got = ReportContract.ParseReply(body, (int)r["count"]!); var want = (JsonArray)r["out"]!;
            for (int i = 0; i < want.Count; i++) { if (want[i] is null) Assert.Null(got[i]); else { Assert.NotNull(got[i]); Assert.Equal(new[] { want[i]![0]!.ToString(), want[i]![1]!.ToString(), want[i]![2]!.ToString(), want[i]![3]!.ToString() }, new[] { got[i]!.Detail, got[i]!.Level, got[i]!.Confidence, got[i]!.Text }); } }
        }
        foreach (var f in (JsonArray)G["feeds"]!) Assert.Equal(((JsonArray)f!["out"]!).Select(x => x!.ToString()), IngestHosts.ParseFeed(f["text"]!.ToString()));
        foreach (var o in (JsonArray)G["orders"]!) Assert.Equal(((JsonArray)o!["out"]!).Select(x => x!.ToString()), IngestHosts.Order(((JsonArray)o["learned"]!).Select(x => x!.ToString()), ((JsonArray)o["failed"]!).Select(x => x!.ToString()).ToHashSet(), l => l.Reverse()));
        foreach (var m in (JsonArray)G["misc"]!["carrier"]!) Assert.Equal(m![3]!.ToString(), ReportChecks.CarrierOf(S(m[0]), S(m[1]), ((JsonArray)m[2]!).Select(x => x!.ToString())));
        foreach (var m in (JsonArray)G["misc"]!["core"]!) Assert.Equal(m![1]!.ToString(), ReportChecks.CoreCodeOf(S(m[0])));
        foreach (var m in (JsonArray)G["misc"]!["short"]!) Assert.Equal(S(m![1]), ReportContract.ShortVersion(S(m[0])));
        foreach (var m in (JsonArray)G["misc"]!["foreign"]!) { var got = ReportContract.ForeignOf(S(m![0]), S(m[1]), S(m[2])); if (m[3] is null) Assert.Null(got); else { Assert.NotNull(got); Assert.Equal(new[] { m[3]![0]!.ToString(), m[3]![1]!.ToString(), m[3]![2]!.ToString() }, new[] { got!.Host, got.Protocol, got.Name }); } }
        foreach (var m in (JsonArray)G["misc"]!["scheme"]!) Assert.Equal(((JsonArray)m![1]!).Select(x => x!.ToString()).OrderBy(x => x), ReportContract.ProductsForScheme(S(m[0])).OrderBy(x => x));
        foreach (var m in (JsonArray)G["misc"]!["iso"]!) Assert.Equal(m![1]!.ToString(), ReportContract.IsoUtc((long)m[0]!));
        foreach (var m in (JsonArray)G["misc"]!["ip"]!) Assert.True((bool)m![1]! == ReportContract.IsIpLiteral(S(m[0])), "ip " + m[0]);
    }

    [Fact]
    public void Delivery_splits_a_refused_batch_like_Python_the_clock_and_the_dates_too()
    {
        foreach (var d in (JsonArray)G["deliveries"]!)
        {
            var bad = ((JsonArray)d!["bad"]!).Select(x => (int)x!).ToHashSet(); int sends = 0; var done = new List<string>();
            var stopped = ReportContract.Deliver(Enumerable.Range(0, (int)d["n"]!).ToList(), part => { sends++; return part.Any(bad.Contains) ? SendAction.Drop : SendAction.Remove; }, (part, action) => done.Add($"{string.Join(',', part)}|{action.ToString().ToLowerInvariant()}"), d["budget"] is null ? null : new[] { (int)d["budget"]! });
            Assert.True((int)d["sends"]! == sends, $"delivery n={d["n"]} bad={d["bad"]!.ToJsonString()} budget={d["budget"]}: {sends} sends, Python {d["sends"]}"); Assert.Equal(((JsonArray)d["done"]!).Select(x => $"{string.Join(',', ((JsonArray)x![0]!).Select(y => y!.ToString()))}|{x[1]}"), done); Assert.Equal(d["stopped"]?.ToString(), stopped?.ToString().ToLowerInvariant());
        }
        int keeps = 0; var kept = ReportContract.Deliver(Enumerable.Range(0, 5).ToList(), _ => { keeps++; return SendAction.KeepAndStop; }, (_, _) => { }); Assert.Equal(G["keep"]!["stopped"]!.ToString(), kept == SendAction.KeepAndStop ? "keep" : "?"); Assert.True((int)G["keep"]!["sends"]! == keeps, $"keep: {keeps} sends, Python {G["keep"]!["sends"]}");
        foreach (var r in (JsonArray)G["responses"]!) { var got = ReportContract.AfterResponse(r![0] is null ? null : (int)r[0]!); Assert.Equal(r[1]!.ToString(), got switch { SendAction.Remove => "remove", SendAction.Drop => "drop", SendAction.KeepAndStop => "keep", _ => "other" }); }
        foreach (var d in (JsonArray)G["dates"]!) Assert.Equal(d![1] is null ? (long?)null : (long)d[1]!, ReportContract.DateHeaderMs(S(d[0])));
        var clock = new ReportContract.ReportClock(); var got2 = new List<long> { clock.Applied() }; clock.Learn(Now + 30_000, Now); got2.Add(clock.Applied()); clock.Learn(Now + 90_000, Now); got2.Add(clock.Applied()); clock.Learn(Now - 61_000, Now); got2.Add(clock.Applied()); clock.Learn(null, Now); got2.Add(clock.Applied()); clock.Learn(0, Now); got2.Add(clock.Applied());
        Assert.Equal(((JsonArray)G["clock"]!).Select(x => (long)x!), got2);
    }

    [Fact]
    public void The_queue_the_token_and_the_ingest_host_files_have_the_same_text_and_rules_as_Python()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-reports-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            var qf = G["queue_files"]!; var queue = new ReportQueue(Path.Combine(dir, "queue.jsonl"), 4); var steps = ((JsonArray)qf["steps"]!).Select(x => x!.ToString()).ToList(); string File_() => File.ReadAllText(Path.Combine(dir, "queue.jsonl"));
            foreach (var a in (JsonArray)qf["adds"]!) queue.Add(Decode(a!)); Assert.Equal(steps[0], File_());
            queue.Add(Decode(qf["extra"]!)); Assert.Equal(steps[1], File_());
            var pending = queue.Pending(Now); queue.Remove(pending.Take(1)); Assert.Equal(steps[2], File_());
            var old = Decode(qf["old"]!); File.AppendAllText(Path.Combine(dir, "queue.jsonl"), ReportContract.QueueLine(old) + "\n"); var fresh = queue.Pending(Now); Assert.Equal(steps[3], File_()); Assert.Equal((int)qf["pending"]!, fresh.Count); Assert.Equal((int)qf["size"]!, queue.Size());
            var t = G["token"]!; var cache = new ReportContract.NetworkTokenCache(Path.Combine(dir, "token")); Assert.Equal(t["current0"]!.ToString(), cache.Current(Now)); Assert.True((bool)t["refresh0"]! == cache.NeedsRefresh(Now));
            cache.Store(new ReportContract.NetworkToken("abc.DEF-1", Now)); Assert.Equal(t["file"]!.ToString(), File.ReadAllText(Path.Combine(dir, "token")));
            foreach (var p in (JsonArray)t["points"]!) { long dt = (long)p![0]!; Assert.Equal(p[1]!.ToString(), cache.Current(Now + dt)); Assert.True((bool)p[2]! == cache.NeedsRefresh(Now + dt), "refresh at " + dt); }
            cache.Store(new ReportContract.NetworkToken("bad token", Now)); Assert.Equal(t["after_bad"]!.ToString(), File.ReadAllText(Path.Combine(dir, "token"))); Assert.Equal(t["reload"]!.ToString(), new ReportContract.NetworkTokenCache(Path.Combine(dir, "token")).Current(Now + 5));
            var ing = G["ingest"]!; var hosts = new IngestHostCache(Path.Combine(dir, "hosts")); Assert.Empty(hosts.Hosts()); Assert.Equal(((JsonArray)ing["due0"]!).Select(x => (bool)x!), new[] { hosts.FeedDue(Now, false), hosts.FeedDue(Now, true) });
            var learned = new[] { "a.b.net", "c.d.net" }.Concat(Enumerable.Range(0, 10).Select(i => $"h{i}.x.org")).ToList(); hosts.Store(learned, Now); Assert.Equal(ing["file"]!.ToString(), File.ReadAllText(Path.Combine(dir, "hosts"))); Assert.Equal(((JsonArray)ing["hosts"]!).Select(x => x!.ToString()), hosts.Hosts());
            foreach (var d in (JsonArray)ing["due"]!) { long dt = (long)d![0]!; Assert.Equal(new[] { (bool)d[1]!, (bool)d[2]! }, new[] { hosts.FeedDue(Now + dt, false), hosts.FeedDue(Now + dt, true) }); }
            hosts.NoteFeedAttempt(Now + 24L * 3600 * 1000); foreach (var d in (JsonArray)ing["due_after_attempt"]!) Assert.True((bool)d![1]! == hosts.FeedDue(Now + 24L * 3600 * 1000 + (long)d[0]!, true), "after attempt " + d[0]);
            Assert.Equal(((JsonArray)ing["reload"]!).Select(x => x!.ToString()), new IngestHostCache(Path.Combine(dir, "hosts")).Hosts());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_product_the_app_has_never_seen_goes_into_the_report_as_the_header_names_it_naive_included()
    {
        // the header as vpnbot's subscription_core/server_ids.py encodes it: unpadded base64url of zlib JSON {name: {server_id, product}}; vpnbot sends product "naive" for every /naive/ line
        var json = Encoding.UTF8.GetBytes("{\"Hipnl Naive\": {\"server_id\": \"hipnl\", \"product\": \"naive\"}, \"Hipnl AWG\": {\"server_id\": \"hipnl\", \"product\": \"awg3\"}, \"Later\": {\"server_id\": \"x1\", \"product\": \"newproto\"}, \"Bad\": {\"server_id\": \"x2\", \"product\": \"New Proto\"}}");
        using var packed = new MemoryStream(); using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) z.Write(json);
        var map = ReportContract.ParseServerIds(Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        Assert.Equal(new[] { "Hipnl AWG", "Hipnl Naive", "Later" }, map.Keys.OrderBy(k => k, StringComparer.Ordinal));   // only the shape is checked: «New Proto» is not a product word
        Assert.Equal(("hipnl", "naive"), (map["Hipnl Naive"].ServerId, map["Hipnl Naive"].Product)); Assert.Equal("awg3", map["Hipnl AWG"].Product); Assert.Equal("newproto", map["Later"].Product);
        Assert.Equal(new[] { "naive" }, ReportContract.ProductsForScheme("naive"));
        Assert.True(ReportContract.IsProduct("newproto")); Assert.False(ReportContract.IsProduct("New Proto")); Assert.False(ReportContract.IsProduct(""));
    }
}
