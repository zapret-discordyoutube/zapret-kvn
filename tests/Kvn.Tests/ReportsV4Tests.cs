using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

[CollectionDefinition("ReportsV4", DisableParallelization = true)]
public sealed class ReportsV4Collection { }

/// Reports v4 (owner order 2026-12-03 via the vpnbot coordinator; fields agreed with the vpnbot reports chat): `key_fp`, `ip_family`, `prev_report_id`, `core_err` and the probes `tunnel_c`, `tunnel_dns`. They stay off until vpnbot's ingest
/// admits them, so every test that turns them on runs alone and turns them off again.
[Collection("ReportsV4")]
public class ReportsV4Tests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "kvn-reports-v4-" + Guid.NewGuid().ToString("N")[..8]); long _now = 1_800_000_000_000;
    public ReportsV4Tests() { Directory.CreateDirectory(_dir); ReportChecks.V4Live = false; }
    public void Dispose() { ReportChecks.V4Live = false; try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_key_fingerprint_is_the_agreed_formula()
    {
        // the vector vpnbot and the Android app check too: first 12 hex of SHA-256("zapret-key-fp-v1:" + credential)
        Assert.Equal("2b490e866ec4", KeyFingerprint.Of("test")); Assert.Equal("", KeyFingerprint.Of(""));
    }

    [RealDataFact]
    public void Every_real_node_yields_the_credential_its_share_link_carries()
    {
        // two independent routes to the same key: the outbound the importer built and the userinfo of the link the subscription sent
        int checkedNodes = 0; var fps = new HashSet<string>(); var creds = new HashSet<string>(); var problems = new List<string>();
        foreach (var (source, node) in RealData.ImportAll())
        {
            if (node.Scheme is not ("vless" or "hysteria2" or "hy2" or "trojan")) continue;
            var link = new Uri(node.Link); var userinfo = Uri.UnescapeDataString(link.UserInfo); var credential = KeyFingerprint.CredentialOf(node.Outbound.ToJsonString());
            if (credential != userinfo) problems.Add($"{source} #{checkedNodes}: the outbound's credential is not the link's");
            var fp = KeyFingerprint.ForNode(node.Outbound.ToJsonString()); if (!System.Text.RegularExpressions.Regex.IsMatch(fp, "^[0-9a-f]{12}$")) problems.Add($"{source} #{checkedNodes}: fingerprint shape");
            fps.Add(fp); creds.Add(credential); checkedNodes++;
        }
        Assert.True(checkedNodes > 0, "no real node with a credential"); Assert.True(problems.Count == 0, string.Join("\n", problems)); Assert.Equal(creds.Count, fps.Count);   // distinct keys, distinct fingerprints
    }

    [Fact]
    public void The_core_error_class_follows_the_runtime_catalogue_on_its_real_corpus()
    {
        // the lines are the recorded core and app messages the runtime classifier is proven on (corpus/runtime_errors.golden.json); each must land in the class its catalogue code means
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!["rows"]!.AsArray(); var problems = new List<string>(); int classified = 0;
        foreach (var row in rows)
        {
            var message = row!["m"]!.GetValue<string>(); var code = row["c"]![0]!.GetValue<string>(); var got = CoreErrClass.OfLine(message); var text = message.ToLowerInvariant();
            string expected = code switch
            {
                "TARGET_NETWORK_TIMEOUT" => "timeout", "TARGET_CONNECTION_REFUSED" => "refused", "TARGET_AUTH_REJECTED" or "TARGET_OBFS_REJECTED" => "auth",
                "TARGET_TLS_INTERNAL" or "TARGET_TLS_REJECTED" or "TARGET_TLS_UNKNOWN_AUTHORITY" or "TARGET_PIN_MISMATCH" => "tls", "CORE_STREAM_CANCELED" => "closed",
                "TARGET_CONNECTION_CLOSED" => text.Contains("reset") || text.Contains("forcibly closed") ? "reset" : text.Contains("eof") ? "eof" : "closed",
                "TARGET_DESTINATION_UNREACHABLE" => text.Contains("no such host") ? "dns" : "other",
                _ => got,   // unclassified and LOCAL_*: checked below
            };
            if (code.StartsWith("LOCAL_", StringComparison.Ordinal) && got.Length > 0) problems.Add($"a LOCAL line got '{got}'");
            if (got != expected) problems.Add($"{code}: '{got}' instead of '{expected}'");
            if (got.Length > 0) { classified++; Assert.Contains(got, ReportChecks.CoreErrs); }
        }
        Assert.True(classified >= 20, $"only {classified} real lines classified"); Assert.True(problems.Count == 0, string.Join("\n", problems.Take(20)));
        // the split the catalogue does not make: a reset and an EOF are told apart
        var closed = rows.Select(r => r!["m"]!.GetValue<string>()).Where(m => RuntimeErrorsCode(m) == "TARGET_CONNECTION_CLOSED").Select(CoreErrClass.OfLine).ToHashSet();
        Assert.Contains("reset", closed); Assert.Contains("eof", closed);
        // the newest line on the server's path decides
        var lines = rows.Select(r => r!["m"]!.GetValue<string>()).ToList(); var lastTimeout = lines.Last(m => CoreErrClass.OfLine(m) == "timeout"); var firstRefused = lines.First(m => CoreErrClass.OfLine(m) == "refused");
        Assert.Equal("timeout", CoreErrClass.Of(new[] { firstRefused, lastTimeout })); Assert.Equal("refused", CoreErrClass.Of(new[] { lastTimeout, firstRefused }));
    }

    static string RuntimeErrorsCode(string m) => Kvn.Cores.RuntimeErrors.Classify(m).Code;

    static AttemptRecord Failed(LineFacts? line, string reportId = "") => new("srv-1", "vless", Outcome.Failed, "", "", 4000, 1_800_000_000_000 - 5000, "net.tok-1", null, null, reportId.Length > 0 ? reportId : ReportContract.NewReportId(), "", "tcp", "TARGET_NETWORK_TIMEOUT", null, null, line);

    [Fact]
    public void The_fields_go_out_only_while_vpnbot_admits_them()
    {
        var line = new LineFacts("2b490e866ec4", "v6", ReportContract.NewReportId(), "eof");
        Assert.False(ReportContract.IsValid(Failed(line)));   // off: the record would be refused whole, so it is not valid here
        ReportChecks.V4Live = true;
        var record = Failed(line); Assert.True(ReportContract.IsValid(record));
        var body = JsonNode.Parse(ReportContract.BatchJson(new string('a', 32), new AppIdentity("zapret-kvn-windows", "0.9.14.0", "windows"), new[] { record }, ReportContract.SentDirect))!;
        var r = body["reports"]![0]!; Assert.Equal("2b490e866ec4", r["key_fp"]!.ToString()); Assert.Equal("v6", r["ip_family"]!.ToString()); Assert.Equal(line.PrevReportId, r["prev_report_id"]!.ToString()); Assert.Equal("eof", r["core_err"]!.ToString());
        // the closed vocabulary and the shapes
        Assert.False(ReportContract.IsValid(Failed(line with { CoreErr = "broken" }))); Assert.False(ReportContract.IsValid(Failed(line with { IpFamily = "4" }))); Assert.False(ReportContract.IsValid(Failed(line with { KeyFp = "XYZ" })));
        var self = ReportContract.NewReportId(); Assert.False(ReportContract.IsValid(Failed(line with { PrevReportId = self }, self)));
        // a queue line written while live survives a build where the fields are off: the fields go, the report stays
        var queued = ReportContract.QueueLine(record); Assert.Equal(line, ReportContract.ParseQueueLine(queued)!.Line);
        ReportChecks.V4Live = false; var back = ReportContract.ParseQueueLine(queued); Assert.NotNull(back); Assert.Null(back!.Line);
        Assert.DoesNotContain("tunnel_c", ReportChecks.Probes); ReportChecks.V4Live = true; Assert.Contains("tunnel_c", ReportChecks.Probes); Assert.Contains("tunnel_dns", ReportChecks.Probes);
        Assert.True(ReportChecks.IsValidCheck("tunnel_c", new Check("answered", 300, 0))); Assert.True(ReportChecks.IsValidCheck("tunnel_dns", new Check("nxdomain", 40))); Assert.False(ReportChecks.IsValidCheck("tunnel_dns", new Check("answered", 40, 5)));
    }

    /// Schema 6 (intake 2026-12-23): the rules the intake wrote down, both ways through the queue; same cases as Android `LineFactsTest`.
    [Fact]
    public void The_phase_goes_as_schema_6_only_while_the_intake_takes_it()
    {
        bool phase = ReportChecks.PhaseLive;
        try
        {
            ReportChecks.V4Live = true; ReportChecks.PhaseLive = false; var died = Failed(new LineFacts("2b490e866ec4", "v4", Phase: LineFacts.Running));
            Assert.False(ReportContract.IsValid(died)); Assert.Equal(ReportContract.SchemaV4, Failed(new LineFacts("2b490e866ec4", "v4")).Schema);
            ReportChecks.PhaseLive = true; Assert.True(ReportContract.IsValid(died));
            Assert.False(ReportContract.IsValid(died with { Outcome = Outcome.Connected })); Assert.False(ReportContract.IsValid(died with { Outcome = Outcome.Cancelled }));
            Assert.True(ReportContract.IsValid(died with { Outcome = Outcome.Connected, Line = died.Line! with { Phase = LineFacts.Start } })); Assert.False(ReportContract.IsValid(Failed(new LineFacts(Phase: "later"))));
            var queued = ReportContract.QueueLine(died); var back = ReportContract.ParseQueueLine(queued)!; Assert.Equal(LineFacts.Running, back.Line!.Phase);
            var r = JsonNode.Parse(ReportContract.BatchJson(new string('a', 32), new AppIdentity("zapret-kvn-windows", "1.0.11.0", "windows"), new[] { back }, ReportContract.SentDirect))!["reports"]![0]!;
            Assert.Equal(6, (int)r["schema"]!); Assert.Equal("running", (string)r["phase"]!);
            ReportChecks.PhaseLive = false; var older = ReportContract.ParseQueueLine(queued)!; Assert.Equal(new LineFacts("2b490e866ec4", "v4"), older.Line); Assert.Equal(ReportContract.SchemaV4, older.Schema);
        }
        finally { ReportChecks.PhaseLive = phase; }
    }

    /// Every report waits in the queue file before it is sent, and the queue line had no place for `shared_devices`: the record read back went out as schema 4 without the field (intake m0ioo
    /// 2026-12-19: 0 schema-5 rows in 39 h; the win10 e2e with a paired phone that really used the PC sent four schema-4 reports). The field must survive the queue, and the batch must say schema 5.
    [Fact]
    public void Shared_devices_survives_the_queue_and_the_batch_goes_as_schema_5()
    {
        bool shared = ReportChecks.SharedDevicesLive;
        try
        {
            ReportChecks.V4Live = true; ReportChecks.SharedDevicesLive = true;
            foreach (var count in new[] { 0, 1, ReportContract.MaxSharedDevices })
            {
                var record = Failed(new LineFacts("2b490e866ec4", "v4", SharedDevices: count));
                var back = ReportContract.ParseQueueLine(ReportContract.QueueLine(record))!;
                Assert.Equal(count, back.Line!.SharedDevices); Assert.Equal(ReportContract.SchemaV5, back.Schema);
                var r = JsonNode.Parse(ReportContract.BatchJson(new string('a', 32), new AppIdentity("zapret-kvn-windows", "0.9.54.0", "windows"), new[] { back }, ReportContract.SentDirect))!["reports"]![0]!;
                Assert.Equal(ReportContract.SchemaV5, r["schema"]!.GetValue<int>()); Assert.Equal(count, r["shared_devices"]!.GetValue<int>());
            }
            // a line without sharing stays schema 4 and its queue line is byte for byte what older builds wrote
            var plain = Failed(new LineFacts("2b490e866ec4", "v4")); var queued = ReportContract.QueueLine(plain);
            Assert.DoesNotContain("\"sd\"", queued); Assert.Equal(ReportContract.SchemaV4, ReportContract.ParseQueueLine(queued)!.Schema);
            // a value out of range in the file is dropped, the report stays
            var edited = JsonNode.Parse(ReportContract.QueueLine(Failed(new LineFacts("2b490e866ec4", "v4", SharedDevices: 1))))!.AsObject(); edited["l"]!["sd"] = 999;
            var read = ReportContract.ParseQueueLine(edited.ToJsonString())!; Assert.Null(read.Line!.SharedDevices); Assert.Equal("2b490e866ec4", read.Line.KeyFp);
        }
        finally { ReportChecks.SharedDevicesLive = shared; }
    }

    [Fact]
    public async Task The_no_data_probe_asks_the_other_provider_and_the_cores_resolver_only_while_live()
    {
        foreach (var live in new[] { false, true })
        {
            ReportChecks.V4Live = live; var asked = new List<(string Target, string Name)>(); int dnsAsked = 0;
            var probe = new NoDataProbe(new Random(5), dohLookup: _ => Task.FromResult(new HashSet<string> { "192.0.2.1" }), throughRelay: (r, t, n, p, to) => { lock (asked) asked.Add((t, n)); return Task.CompletedTask; },
                direct: (t, n, p, to) => Task.CompletedTask, pause: _ => Task.CompletedTask, tunnelDns: () => { dnsAsked++; return Task.FromResult("timeout"); });
            var found = await probe.RunAsync(new Relay(1080, "u", "p"), directAllowed: false);
            if (!live) { Assert.False(found.ContainsKey("tunnel_c")); Assert.False(found.ContainsKey("tunnel_dns")); Assert.Equal(0, dnsAsked); continue; }
            Assert.Equal("answered", found["tunnel_c"].R); Assert.Equal("timeout", found["tunnel_dns"].R); Assert.Equal(1, dnsAsked);
            var names = asked.Select(a => a.Name).Distinct().ToList(); Assert.Equal(2, names.Count);   // the picked provider and the other one
            Assert.True(names.Count(n => n.EndsWith("cloudflare.com", StringComparison.Ordinal)) == 1, "exactly one Cloudflare name: tunnel_c is on the other provider's network");
        }
        Assert.Equal(("cp.cloudflare.com", "/generate_204"), NoDataProbe.OtherProvider("www.google.com")); Assert.Equal(("cp.cloudflare.com", "/generate_204"), NoDataProbe.OtherProvider("connectivitycheck.gstatic.com"));
        Assert.Equal(("www.gstatic.com", "/generate_204"), NoDataProbe.OtherProvider("cp.cloudflare.com"));
    }


    [Fact]
    public void The_notice_names_only_the_safe_causes_itself_on_the_real_corpus()
    {
        // every recorded core line as the start's code: the app names at once only «no internet», «core failed», «key refused»; everything on the server's path waits for vpnbot's verdict
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!["rows"]!.AsArray().Select(r => r!["m"]!.GetValue<string>()).ToList();
        var seen = new HashSet<string>();
        foreach (var m in rows)
        {
            var code = RuntimeErrorsCode(m); var facts = new ReportContract.AttemptFacts(CoreCode: code); var n = FailureNotice.Of("GB 4uka V5", facts, new Dictionary<string, Check>(), null); seen.Add(n.Code);
            Assert.StartsWith("«GB 4uka V5»: ", n.Text); Assert.Contains(n.Code, FailureNotice.Codes);
            if (code.StartsWith("LOCAL_", StringComparison.Ordinal)) Assert.Equal(FailureNotice.CoreFailed, n.Code);
            else if (code == "TARGET_AUTH_REJECTED") Assert.Equal(FailureNotice.KeyRefused, n.Code);
            else { Assert.Equal(FailureNotice.ServerSilent, n.Code); Assert.Contains("Проверяем на сервере", n.Text); }
            if (code.StartsWith("TARGET_TLS", StringComparison.Ordinal)) Assert.Equal("handshake", n.Stage);
            if (code is "TARGET_NETWORK_TIMEOUT" or "TARGET_CONNECTION_REFUSED") Assert.Equal("connect", n.Stage);
        }
        Assert.Contains(FailureNotice.CoreFailed, seen); Assert.Contains(FailureNotice.KeyRefused, seen); Assert.Contains(FailureNotice.ServerSilent, seen);
        // the person's own internet: a lost network, or the neutral site of the path check silent too
        Assert.Equal(FailureNotice.NoInternet, FailureNotice.Of("x", new ReportContract.AttemptFacts(NetworkLost: true), new Dictionary<string, Check>(), null).Code);
        Assert.Equal(FailureNotice.NoInternet, FailureNotice.Of("x", new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT"), new Dictionary<string, Check> { ["control_front"] = new("timeout", 8000), ["control_neutral"] = new("timeout", 8000) }, null).Code);
        // a check that did not run proves nothing: the facts of the owner's report of 2026-12-25 22:57 (both checks «unknown», 0 ms) must not become «no internet»
        var unchecked_ = FailureNotice.Of("x", new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT"), new Dictionary<string, Check> { ["control_front"] = new("unknown", 0), ["control_neutral"] = new("unknown", 0) }, null);
        Assert.Equal(FailureNotice.ServerSilent, unchecked_.Code); Assert.Contains("Проверить вашу сеть не удалось", unchecked_.Text); Assert.DoesNotContain("нет интернета", unchecked_.Text);
        // vpnbot's verdict replaces the neutral line with the full text; the stage stays
        var silent = FailureNotice.Of("x", new ReportContract.AttemptFacts(TrafficFailed: true, HandshakeSilent: true), new Dictionary<string, Check>(), null);   // an AmneziaWG server that never answered is told apart from one that answered and carried nothing
        Assert.Equal((FailureNotice.ServerSilent, "handshake"), (silent.Code, silent.Stage)); Assert.Contains("рукопожатие с сервером WireGuard", silent.Text); Assert.DoesNotContain("TLS", silent.Text);
        Assert.Contains(Kvn.Cores.ConnectionSession.AmneziaHandshake, new Kvn.Cores.ReadinessTimeoutException(Kvn.Cores.ConnectionSession.AmneziaHandshake, TimeSpan.FromSeconds(12)).Message);
        var v = FailureNotice.Of("x", new ReportContract.AttemptFacts(CoreCode: "TARGET_TLS_REJECTED"), new Dictionary<string, Check>(), "Сервер недоступен из вашей сети.");
        Assert.Equal(FailureNotice.Verdict, v.Code); Assert.Equal("handshake", v.Stage); Assert.EndsWith("Сервер недоступен из вашей сети.", v.Text);
        // no data through a live tunnel: the request stage
        Assert.Equal("request", FailureNotice.Of("x", new ReportContract.AttemptFacts(TrafficFailed: true), new Dictionary<string, Check>(), null).Stage);
    }

    [Fact]
    public void The_notice_goes_into_schema_4_reports_with_its_stage()
    {
        ReportChecks.V4Live = true;
        var record = Failed(new LineFacts(Notice: FailureNotice.ServerSilent, NoticeStage: "handshake"));
        Assert.True(ReportContract.IsValid(record)); Assert.Equal(4, record.Schema);
        var r = JsonNode.Parse(ReportContract.BatchJson(new string('a', 32), new AppIdentity("zapret-kvn-windows", "0.9.14.0", "windows"), new[] { record }, ReportContract.SentDirect))!["reports"]![0]!;
        Assert.Equal(4, (int)r["schema"]!); Assert.Equal("server_silent", r["notice"]!.ToString()); Assert.Equal("handshake", r["notice_stage"]!.ToString());
        Assert.False(ReportContract.IsValid(Failed(new LineFacts(Notice: "blocked")))); Assert.False(ReportContract.IsValid(Failed(new LineFacts(Notice: FailureNotice.None, NoticeStage: "connect"))));
        Assert.False(ReportContract.IsValid(Failed(new LineFacts(NoticeStage: "connect")))); Assert.False(ReportContract.IsValid(Failed(new LineFacts(Notice: FailureNotice.ServerSilent, NoticeStage: "tls"))));
        Assert.Equal(new LineFacts(Notice: FailureNotice.ServerSilent, NoticeStage: "handshake"), ReportContract.ParseQueueLine(ReportContract.QueueLine(record))!.Line);
        ReportChecks.V4Live = false; Assert.Equal(3, Failed(null).Schema);
    }

    [Fact]
    public async Task During_an_automatic_switch_the_failure_stays_and_the_verdict_replaces_the_neutral_line()
    {
        var ingest = new Ingest(); var seen = new List<FailureReport?>();
        var r = new ClientReporter(_dir, "0.9.14.0", () => null, () => true, _ => { }, () => _now, ingest, enabled: true, random: new Random(3));
        r.FailureChanged += f => { lock (seen) seen.Add(f); };
        var target = new ProbeTarget("a.test", 443, "srv.test", true, false, "vless", "grpc", "tls", "tcp");
        await r.OnAttempt(new ServerRef("srv-a", "vless"), "vless", new ReportContract.AttemptFacts(CoreCode: "TARGET_NETWORK_TIMEOUT"), 3000, _now - 9000, target: target, attempt: 1, name: "GB 4uka · VLESS gRPC · TLS · V5");
        r.BeginAttempt(2, keepPrevious: true);   // the app left the line by itself
        var end = Environment.TickCount64 + 60_000; while (!SeenVerdict() && Environment.TickCount64 < end) await Task.Delay(20);
        bool SeenVerdict() { lock (seen) return seen.Any(f => f?.Notice?.Code == FailureNotice.Verdict); }
        List<FailureReport?> all; lock (seen) all = seen.ToList();
        Assert.DoesNotContain(null, all);   // never cleared by the switch
        Assert.Contains(all, f => f!.Notice!.Code == FailureNotice.ServerSilent && f.Notice.Text.Contains("Проверяем на сервере"));
        var last = all.Last(f => f!.Notice!.Code == FailureNotice.Verdict)!; Assert.Equal("GB 4uka · VLESS gRPC · TLS · V5", last.Line); Assert.Equal("connect", last.Notice!.Stage);
        r.BeginAttempt(3); lock (seen) Assert.Null(seen[^1]);   // a person's own new connect clears it as before
    }


    [RealNaiveSlotFact]
    public void A_naive_line_has_its_key_fingerprint_from_the_link_since_its_outbound_carries_no_credentials()
    {
        // vpnbot 2026-12-04: key_fp was missing on every Windows NaiveProxy row; the outbound is credential-free on purpose, the key is the link's «user:pass» (as Android)
        var node = Kvn.Import.LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)); Assert.StartsWith("naive", node.Scheme);
        var server = new Kvn.Services.StoredServer { Scheme = node.Scheme, Link = node.Link, OutboundJson = node.Outbound.ToJsonString() };
        Assert.Equal("", KeyFingerprint.ForNode(server.OutboundJson));   // nothing to read in the outbound itself
        var userInfo = Uri.UnescapeDataString(new Uri(node.Link.Substring(node.Link.IndexOf("://", StringComparison.Ordinal) - "https".Length)).UserInfo);
        Assert.Equal(KeyFingerprint.Of(userInfo), Kvn.Services.Reports.ReportBridge.KeyFingerprintOf(server)); Assert.Matches("^[0-9a-f]{12}$", ReportBridge.KeyFingerprintOf(server));
    }

    sealed class Ingest : IReportTransport
    {
        public readonly List<JsonNode> Bodies = new();
        public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct)
        {
            var json = JsonNode.Parse(body)!; lock (Bodies) Bodies.Add(json);
            var verdicts = new JsonArray(((JsonArray)json["reports"]!).Select(_ => (JsonNode)new JsonObject { ["detail"] = "path_blocked", ["level"] = "warning", ["confidence"] = "low", ["text"] = "x" }).ToArray());
            return Task.FromResult<(int?, byte[]?, string?)>((202, Encoding.UTF8.GetBytes(new JsonObject { ["verdicts"] = verdicts }.ToJsonString()), null));
        }
        public Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct) => Task.FromResult<byte[]?>(url.Contains("/v1/network") ? Encoding.UTF8.GetBytes("{\"network_token\":\"net.tok-1\"}") : null);
        public List<JsonObject> Reports() { lock (Bodies) return Bodies.SelectMany(b => ((JsonArray)b["reports"]!).Select(r => (JsonObject)r!)).ToList(); }
    }

    [Fact]
    public async Task The_next_line_after_a_failure_names_it_as_its_control_and_the_core_error_and_family_are_reported()
    {
        ReportChecks.V4Live = true; var ingest = new Ingest();
        // the core's lines are recorded ones: a refusal first, then the reset that ended the flow (corpus/runtime_errors.golden.json)
        var recorded = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!["rows"]!.AsArray().Select(x => x!["m"]!.GetValue<string>()).ToList();
        var coreLines = new List<string> { recorded.First(m => CoreErrClass.OfLine(m) == "refused"), recorded.First(m => CoreErrClass.OfLine(m) == "reset") };
        var r = new ClientReporter(_dir, "0.9.14.0", () => null, () => true, _ => { }, () => _now, ingest, enabled: true, random: new Random(3), serverAddress: _ => "2001:db8::7", coreLinesSince: _ => coreLines);
        var a = new ServerRef("srv-a", "vless"); var b = new ServerRef("srv-b", "vless"); ProbeTarget T(string host) => new(host, 443, "srv.test", true, false, "vless", "tcp", "reality", "tcp");
        await r.OnAttempt(a, "vless", new ReportContract.AttemptFacts(CoreCode: "TARGET_CONNECTION_CLOSED"), 3000, _now - 9000, target: T("a.test"), keyFp: "2b490e866ec4");
        await r.OnAttempt(b, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 4000, target: T("b.test"), keyFp: "0123456789ab");
        await r.OnAttempt(b, "vless", new ReportContract.AttemptFacts(Succeeded: true), 900, _now - 9000 + ClientReporter.PrevLinkMs + 1000, target: T("b.test"));
        var end = Environment.TickCount64 + 60_000; while (ingest.Reports().Count < 3 && Environment.TickCount64 < end) await Task.Delay(20);
        var reports = ingest.Reports(); var failed = reports.First(x => x["outcome"]!.ToString() == "failed"); var next = reports.Where(x => x["server_id"]!.ToString() == "srv-b").ToList();
        Assert.Equal("reset", failed["core_err"]!.ToString()); Assert.Equal("2b490e866ec4", failed["key_fp"]!.ToString()); Assert.Equal("v6", failed["ip_family"]!.ToString()); Assert.Null(failed["prev_report_id"]);
        Assert.Contains(next, x => x["prev_report_id"]?.ToString() == failed["report_id"]!.ToString()); Assert.Contains(next, x => x["prev_report_id"] is null);   // the second success came after the window
        Assert.All(next, x => Assert.Null(x["core_err"]));
    }

    /// A VLESS start goes out after one request through its server: until 1.0.39 the facts made after that request had no `attempt`, and no VLESS start of Windows ever had it (found by the server side, 2026-12-31).
    [Theory, InlineData(true), InlineData(false)]
    public async Task What_stood_around_a_VLESS_start_outlives_its_check(bool passes)
    {
        bool v4 = ReportChecks.V4Live, phase = ReportChecks.PhaseLive, live = ReportChecks.AttemptLive;
        try
        {
            ReportChecks.V4Live = ReportChecks.PhaseLive = ReportChecks.AttemptLive = true; var ingest = new Ingest();
            var r = new ClientReporter(_dir, "0.9.14.0", () => null, () => true, _ => { }, () => _now, ingest, enabled: true, random: new Random(3), relayCheck: _ => Task.FromResult(passes ? ReportChecks.Answered : ReportChecks.Timeout));
            await r.OnAttempt(new ServerRef("srv-a", "vless"), "vless", new ReportContract.AttemptFacts(Succeeded: true, Attempt: new AttemptBlock(AttemptBlock.User)), 900, _now - 4000, new Relay(1, "u", "p"), new("a.test", 443, "srv.test", true, false, "vless", "tcp", "reality", "tcp"), keyFp: "2b490e866ec4",
                entry: () => Task.FromResult<Kvn.Cores.EntryHeard?>(new(210, 640)));
            var end = Environment.TickCount64 + 60_000; while (ingest.Reports().Count < 1 && Environment.TickCount64 < end) await Task.Delay(20);
            var report = ingest.Reports()[0]; Assert.Equal(passes ? "connected" : "failed", report["outcome"]!.ToString()); var around = report["attempt"]!;
            Assert.Equal("user", around["trigger"]!.ToString()); Assert.Equal(210, (long)around["entry_answer_ms"]!); Assert.Equal(passes ? 640 : null, (long?)around["first_data_ms"]); Assert.True((long)around["limit_ms"]! >= 10_000);
        }
        finally { ReportChecks.V4Live = v4; ReportChecks.PhaseLive = phase; ReportChecks.AttemptLive = live; }
    }

    /// Schema 9 (intake 2027-01-01): the steps of the first connection in `attempt`, the same cases as Android.
    [Fact]
    public void The_steps_of_the_entry_go_as_schema_9_only_while_the_intake_takes_them()
    {
        bool v4 = ReportChecks.V4Live, phase = ReportChecks.PhaseLive, live = ReportChecks.AttemptLive, on = ReportChecks.EntryStepsLive;
        try
        {
            ReportChecks.V4Live = ReportChecks.PhaseLive = ReportChecks.AttemptLive = true; ReportChecks.EntryStepsLive = false;
            var steps = EntrySteps.OfCore("2 0 1180 1940 1377 1381", "firefox"); Assert.Equal(new EntrySteps(2, false, 1180, 1940, 1377, 1381, "firefox"), steps); Assert.Equal(EntrySteps.OldConnection, EntrySteps.OfCore("0 1 -1 -1 -1 -1", "firefox"));
            Assert.Equal(new EntrySteps(3, false), EntrySteps.OfCore("3 0 -1 -1 -1 -1", "chrome")); foreach (var nothing in new[] { "", "0 0 -1 -1 -1 -1", "1 2", "a b c d e f" }) Assert.Equal(EntrySteps.None, EntrySteps.OfCore(nothing, "chrome"));
            Assert.Equal(new EntrySteps(20, false, 600_000, 65_535, null, null, "other"), EntrySteps.OfCore("35 0 700000 90000 -1 -1", "other"));
            Assert.Equal(new[] { "", "chrome", "firefox", "random", "other", "safari" }, new[] { "", "Chrome", "hellofirefox_120", "randomized", "360", "hellosafari_auto" }.Select(EntrySteps.KindOf));
            var around = new AttemptBlock(AttemptBlock.User, EntryAnswerMs: 1377) { Steps = steps }; var record = Failed(new LineFacts("2b490e866ec4", "v4", Phase: LineFacts.Start, Attempt: around)); Assert.False(ReportContract.IsValid(record));
            ReportChecks.EntryStepsLive = true; Assert.True(ReportContract.IsValid(record)); Assert.Equal(9, record.Schema); var queued = ReportContract.QueueLine(record); Assert.Equal(around, ReportContract.ParseQueueLine(queued)!.LineOrEmpty.Attempt);
            Assert.Equal("{\"trigger\":\"user\",\"entry_answer_ms\":1377,\"dials\":2,\"reused\":false,\"tcp_open_ms\":1180,\"hello_bytes\":1940,\"tls_first_ms\":1377,\"tls_done_ms\":1381,\"hello_kind\":\"firefox\"}", around.Json().ToJsonString());
            foreach (var bad in new[] { new EntrySteps(0), new EntrySteps(21), new EntrySteps(HelloBytes: 0), new EntrySteps(HelloKind: "go"), new EntrySteps(Reused: true, TcpOpenMs: 5), new EntrySteps(TlsFirstMs: 600_001) })
                Assert.False(ReportContract.IsValid(Failed(new LineFacts("2b490e866ec4", "v4", Phase: LineFacts.Start, Attempt: new AttemptBlock() { Steps = bad }))), bad.ToString());
            ReportChecks.EntryStepsLive = false; Assert.Equal(EntrySteps.None, ReportContract.ParseQueueLine(queued)!.LineOrEmpty.Attempt!.Steps); Assert.Equal(7, ReportContract.ParseQueueLine(queued)!.Schema);
        }
        finally { ReportChecks.V4Live = v4; ReportChecks.PhaseLive = phase; ReportChecks.AttemptLive = live; ReportChecks.EntryStepsLive = on; }
    }

    /// Schema 7 (intake 2026-12-30): the object `attempt`, the same words as Android; nothing outside the contract, both ways through the queue.
    [Fact]
    public void What_stood_around_an_attempt_goes_as_schema_7()
    {
        bool v4 = ReportChecks.V4Live, phase = ReportChecks.PhaseLive, live = ReportChecks.AttemptLive;
        try
        {
            ReportChecks.V4Live = ReportChecks.PhaseLive = true; ReportChecks.AttemptLive = false; var around = new AttemptBlock(AttemptBlock.Fallback, 25_000, 640, 1_310);
            var record = Failed(new LineFacts("2b490e866ec4", "v4", Phase: LineFacts.Start, Attempt: around)); Assert.False(ReportContract.IsValid(record));   // not before the intake takes it
            ReportChecks.AttemptLive = true; Assert.True(ReportContract.IsValid(record)); Assert.Equal(7, record.Schema);
            var queued = ReportContract.QueueLine(record); var back = ReportContract.ParseQueueLine(queued)!; Assert.Equal(around, back.LineOrEmpty.Attempt);
            Assert.Equal("{\"trigger\":\"fallback\",\"limit_ms\":25000,\"entry_answer_ms\":640,\"first_data_ms\":1310}", around.Json().ToJsonString()); Assert.Equal("{\"trigger\":\"session\"}", new AttemptBlock(AttemptBlock.Session).Json().ToJsonString());
            foreach (var bad in new[] { new AttemptBlock("later"), new AttemptBlock(LimitMs: 600_001), new AttemptBlock(FirstDataMs: -1) }) Assert.False(ReportContract.IsValid(Failed(new LineFacts("2b490e866ec4", "v4", Phase: LineFacts.Start, Attempt: bad))));
            ReportChecks.AttemptLive = false; Assert.Equal(ReportContract.SchemaV6, ReportContract.ParseQueueLine(queued)!.Schema);
        }
        finally { ReportChecks.V4Live = v4; ReportChecks.PhaseLive = phase; ReportChecks.AttemptLive = live; }
    }
}
