using System.Text;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The same cases as Android `LineMarksTest`.
[Collection("Timed")]
public class LineMarksTests
{
    const long Now = 1_798_200_000_000, Minute = 60_000;
    /// The example of the contract, an unknown mark without a word, two marks in the order of the service and two lines that break the contract.
    const string Body = """{"v":1,"lines":[{"server_id":"vevol","product":"vless","marks":[]},{"server_id":"gafam","product":"naive","via":"3f9a0c21be","marks":["loses"]},{"server_id":"hipge","product":"vless","marks":["down","sleepy","loses"]},{"server_id":"Bad Id","product":"vless","marks":["down"]},{"product":"vless","marks":["down"]}]}""";
    static readonly ServerRef Good = new("vevol", "vless"), Relay = new("gafam", "naive", "3f9a0c21be");

    [Fact]
    public void A_line_is_found_by_its_id_product_and_entry_and_the_marks_keep_the_order_of_the_service()
    {
        var book = new LineMarksBook(); Assert.Null(book.StateOf(Good, Now)); Assert.True(book.OnReply(200, Body, "W/a1", Now)); Assert.Empty(book.StateOf(Good, Now)!.Marks); Assert.Equal(new[] { LineMark.Loses }, book.StateOf(Relay, Now)!.Marks);
        Assert.Null(book.StateOf(new ServerRef("gafam", "naive"), Now)); Assert.Equal(new[] { LineMark.Down, LineMark.Loses }, book.StateOf(new ServerRef("hipge", "vless"), Now)!.Marks); Assert.Null(book.StateOf(new ServerRef("rusina", "vless"), Now)); Assert.Equal("W/a1", book.Etag);
        Assert.Equal("18:40", LineMark.Moment(new DateTimeOffset(2026, 12, 25, 18, 40, 0, TimeSpan.FromHours(3)).ToUnixTimeMilliseconds(), new DateTimeOffset(2026, 12, 25, 21, 0, 0, TimeSpan.FromHours(3))));
    }

    [Fact]
    public void An_unchanged_answer_moves_the_time_of_the_check_and_silence_takes_the_marks_off_after_a_day()
    {
        var book = new LineMarksBook(); book.OnReply(200, Body, "x", Now); Assert.True(book.OnReply(304, null, null, Now + 20 * Minute)); Assert.Equal(Now + 20 * Minute, book.StateOf(Relay, Now + 25 * Minute)!.CheckedAt);
        Assert.False(book.OnReply(null, null, null, Now + 40 * Minute)); Assert.False(book.StateOf(Relay, Now + 50 * Minute)!.Old(Now + 50 * Minute)); Assert.True(book.StateOf(Relay, Now + 51 * Minute)!.Old(Now + 51 * Minute)); Assert.Null(book.StateOf(Relay, Now + 20 * Minute + 24 * 60 * Minute + 1)); Assert.Equal("x", book.Etag);
        Assert.True(book.OnReply(304, null, null, Now + 60 * Minute)); Assert.NotNull(book.StateOf(Relay, Now + 60 * Minute));
    }

    [Fact]
    public void After_a_503_nothing_is_shown_and_the_next_question_asks_for_everything()
    {
        var book = new LineMarksBook(); book.OnReply(200, Body, "x", Now); Assert.True(book.OnReply(503, null, null, Now + 1)); Assert.Null(book.StateOf(Relay, Now + 1)); Assert.Null(book.Etag);
        Assert.False(book.OnReply(304, null, null, Now + 2)); Assert.False(book.OnReply(200, "<html>", "y", Now + 3)); Assert.False(book.OnReply(200, """{"v":2,"lines":[]}""", "y", Now + 4)); Assert.Null(book.Etag);
    }

    [Fact]
    public void The_words_of_the_service_come_first_and_ours_are_the_spare_ones()
    {
        var marks = LineMarksBook.Parse("""{"v":1,"words":{"down":{"ru":"Не работает","en":"Not working"},"loses":{"ru":"Теряет данные","en":"x"},"busy":{"ru":"Перегружен","en":"Busy"},"slow":{"ru":" ","en":"Slow"}},"lines":[{"server_id":"gafam","product":"vless","marks":["loses","busy","slow","down","new"]}]}""")!.Values.Single();
        Assert.Equal(new[] { "Теряет данные", "Перегружен", "Замедлен", "Не работает" }, marks.Select(m => m.Word)); Assert.Equal(LineMark.Down, marks[^1]); Assert.Equal("перегружен", marks[1].Known); Assert.Equal(LineMark.Slow, LineMark.Of("slow", new string('x', 41)));
    }

    [Fact]
    public void The_marks_outlive_the_program_and_a_503_does_not_come_back_from_the_disk()
    {
        var file = Path.Combine(Path.GetTempPath(), "kvn-marks-" + Guid.NewGuid().ToString("N")[..8], "line-marks.json");
        try
        {
            new LineMarksBook(file).OnReply(200, Body, "W/a1", Now); var next = new LineMarksBook(file); Assert.True(next.Restore()); Assert.Equal(new[] { LineMark.Loses }, next.StateOf(Relay, Now + Minute)!.Marks); Assert.Equal("W/a1", next.Etag);
            next.OnReply(304, null, null, Now + 5); var third = new LineMarksBook(file); third.Restore(); Assert.Equal(Now + 5, third.StateOf(Relay, Now + Minute)!.CheckedAt);
            next.OnReply(503, null, null, Now + 6); Assert.False(new LineMarksBook(file).Restore()); File.WriteAllText(file, "{broken"); Assert.False(new LineMarksBook(file).Restore());
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    /// The public copy as it was published on 2026-12-25 (`corpus/line-marks-copy.real.json`).
    [Fact]
    public void The_real_public_copy_is_read_and_never_beats_the_service_itself()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "line-marks-copy.real.json")); var copy = LineMarksBook.ReadCopy(text)!.Value; var lines = LineMarksBook.Parse(copy.Body)!; Assert.True(lines.Count > 400, $"{lines.Count} lines");
        var (line, marks) = lines.First(l => l.Value.Count > 0); var book = new LineMarksBook(); Assert.True(book.OnCopy(text, copy.At + Minute)); Assert.Equal(marks, book.StateOf(line, copy.At + Minute)!.Marks); Assert.Equal(copy.At, book.StateOf(line, copy.At + Minute)!.CheckedAt); Assert.Null(book.Etag);
        Assert.False(book.OnCopy(text, copy.At + 2 * Minute)); book.OnReply(200, Body, "x", copy.At + 1); Assert.False(book.OnCopy(text, copy.At + 2)); Assert.False(new LineMarksBook().OnCopy(text, copy.At + 24 * 60 * Minute + 1));
        Assert.Null(LineMarksBook.ReadCopy("<!doctype html><html>")); Assert.Null(LineMarksBook.ReadCopy("""{"v":2,"at":"2026-12-25T16:15:22Z","gz":""}"""));
    }

    static readonly string[] Names = { "a.one", "b.two", "c.one", "d.two", "e.one" };
    static string[] Roads(IntakeWays ways, bool up, long now) => ways.Starts(up, now, _ => Names).Select(s => s.Way.Via).Distinct().ToArray();

    [Fact]
    public void The_way_that_answered_begins_for_half_an_hour_and_needs_no_race_for_a_minute()
    {
        var ways = new IntakeWays(); string[] straight = { "direct", "tunnel" }; var starts = ways.Starts(true, Now, _ => Names); Assert.Equal(new IntakeStart(TimeSpan.Zero, new("direct", "a.one")), starts[0]); Assert.Equal(8, starts.Count); Assert.Equal(IntakeWays.OtherRoad, starts.First(s => s.Way.Via == "tunnel").At);
        Assert.Equal(new[] { "direct" }, Roads(ways, false, Now)); Assert.Null(ways.Proven(true, Now)); var good = new IntakeWay("tunnel", "c.one"); ways.Answered(good, Now); Assert.Equal(good, ways.Proven(true, Now + 59_000)); Assert.Null(ways.Proven(true, Now + Minute)); Assert.Null(ways.Proven(false, Now + 1)); Assert.True(ways.StraightClosed(Now + Minute)); Assert.False(ways.StraightClosed(Now + 31 * Minute));
        Assert.Equal(new IntakeStart(TimeSpan.Zero, good), ways.Starts(true, Now + 29 * Minute, _ => Names)[0]); ways.Answered(good, Now + 20 * Minute); Assert.Equal(straight, Roads(ways, true, Now + 30 * Minute));
        ways.Answered(good, Now + 40 * Minute); ways.Forget(); Assert.Equal(straight, Roads(ways, true, Now + 41 * Minute)); ways.Answered(good, Now); ways.Failed(good); Assert.Null(ways.Proven(true, Now + 1));
    }

    [Fact]
    public void The_road_is_remembered_over_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), "kvn-way-" + Guid.NewGuid().ToString("N")[..8], "intake-way"); string[] straight = { "direct", "tunnel" };
        try
        {
            new IntakeWays(file).Answered(new("tunnel", "c.one"), Now); var next = new IntakeWays(file); Assert.Null(next.Proven(true, Now + 1)); Assert.Equal(new IntakeStart(TimeSpan.Zero, new("tunnel", "c.one")), next.Starts(true, Now + Minute, _ => Names)[0]);
            Assert.Equal(straight, Roads(new IntakeWays(file), true, Now + 30 * Minute)); File.WriteAllText(file, "broken"); Assert.Equal(straight, Roads(new IntakeWays(file), true, Now));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact]
    public async Task A_silent_attempt_does_not_hold_the_next_one_back_and_refusals_are_passed_at_once()
    {
        bool cancelled = false; var clock = System.Diagnostics.Stopwatch.StartNew(); var starts = new[] { TimeSpan.Zero, TimeSpan.FromSeconds(0.2) };
        var won = await IntakeWays.FirstAsync<string>(starts, TimeSpan.FromSeconds(5), async (n, stop) => { if (n == 1) return "vpn"; try { await Task.Delay(4000, stop); } catch (OperationCanceledException) { cancelled = true; throw; } return null; });
        Assert.Equal("vpn", won); Assert.InRange(clock.ElapsedMilliseconds, 190, 2500); await Until(() => cancelled);
        var failed = new List<int>(); clock.Restart(); var late = new[] { TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8) };
        Assert.Equal("third", await IntakeWays.FirstAsync<string>(late, TimeSpan.FromSeconds(9), (n, _) => n == 2 ? Task.FromResult<string?>("third") : throw new IOException("reset"), failed.Add)); Assert.Equal(new[] { 0, 1 }, failed);
        Assert.Null(await IntakeWays.FirstAsync<string>(late, TimeSpan.FromSeconds(9), (_, _) => Task.FromResult<string?>(null))); Assert.True(clock.ElapsedMilliseconds < 2500);
    }

    /// A field report of 1.0.25 (26.12.2026): an attempt that got its thread only after the race was won asked the closed race for its token, and the forgotten ObjectDisposedException went to the service as a crash.
    [Fact]
    public async Task An_attempt_that_starts_after_the_race_is_over_leaves_no_forgotten_error()
    {
        var forgotten = new List<string>(); EventHandler<UnobservedTaskExceptionEventArgs> note = (_, e) => { if (e.Exception.ToString().Contains(nameof(IntakeWays))) lock (forgotten) forgotten.Add(e.Exception.ToString()); };
        TaskScheduler.UnobservedTaskException += note;
        try
        {
            async Task Races() { var together = new TimeSpan[4]; for (int i = 0; i < 5000; i++) Assert.NotNull(await IntakeWays.FirstAsync<string>(together, TimeSpan.FromSeconds(60), (_, _) => Task.FromResult<string?>("taken"))); }
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(Races))); await Task.Delay(300);
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            lock (forgotten) Assert.True(forgotten.Count == 0, $"{forgotten.Count} forgotten, the first: {forgotten.FirstOrDefault()}");
        }
        finally { TaskScheduler.UnobservedTaskException -= note; }
    }

    /// The straight road is closed, the VPN's own is not (owner 2026-12-25).
    [Fact]
    public async Task What_is_closed_straight_goes_through_the_vpn_at_once_and_a_waiting_complaint_goes_when_a_network_comes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-ways-" + Guid.NewGuid().ToString("N")[..8]); bool before = ReportChecks.LineMarksLive; ReportChecks.LineMarksLive = true; long now = Now; int? port = 1390;
        try
        {
            var service = new Service { ClosedStraight = true }; ClientReporter Make() => new(dir, "1.0.23", () => port, nowMs: () => now, transport: service, enabled: true, random: new Random(3)); var first = Make(); var seen = new List<ComplaintState>(); first.ComplaintChanged += (_, s) => { lock (seen) seen.Add(s); };
            first.Complain(Good, "slow", "", "", false, null, null, ""); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Accepted); }); Assert.Equal("tunnel", service.Posts[0]["sent_via"]!.ToString());
            service.Ports.Clear(); Assert.NotNull(first.LineStateOf(Relay)); now += 16 * Minute; await first.AskLines(); Assert.Equal(1390, service.Ports[0]);   // the marks came with the race; the closed road does not begin the next one
            port = null; var second = Make(); seen.Clear(); second.ComplaintChanged += (_, s) => { lock (seen) seen.Add(s); }; Assert.Null(second.LineStateOf(Relay)); await second.RestoreLines(); Assert.NotNull(second.LineStateOf(Relay));
            second.Complain(Good, "slow", "", "", false, null, null, ""); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Waiting); }); port = 1390; now += Minute; await second.OnNetwork(); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Accepted); });
        }
        finally { ReportChecks.LineMarksLive = before; Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_flag_at_the_start_of_a_name_is_a_picture_and_never_two_letters()
    {
        var finland = Chars(0x1F1EB, 0x1F1EE); Assert.Equal("Playfindep · Vdihon · 2", Kvn.Services.ServerNaming.WithoutFlag(finland + " Playfindep · Vdihon · 2")); Assert.Equal("Cluk", Kvn.Services.ServerNaming.WithoutFlag(" " + finland + "Cluk "));
        Assert.Equal(finland, Kvn.Services.ServerNaming.WithoutFlag(finland)); Assert.Equal("FI сервер", Kvn.Services.ServerNaming.WithoutFlag("FI сервер")); Assert.Equal("", Kvn.Services.ServerNaming.WithoutFlag(null)); Assert.Equal("fi", Kvn.Core.ServerMapper.Country(finland + " Playfindep"));
    }

    [Theory]
    [InlineData("vless", "VLESS", "VLESS")]
    [InlineData("VLESS gRPC TLS", "VLESS", "VLESS gRPC TLS")]
    [InlineData("VLESS WS TLS", "Дом", "VLESS WS TLS · Дом")]
    [InlineData("naive", "", "NaiveProxy")]
    public void A_subscription_named_after_its_protocol_is_not_said_twice(string proto, string sub, string shown) => Assert.Equal(shown, Kvn.Core.DevicesVM.Detail(proto, sub));

    static ComplaintRecord Complaint(string problem, string resource = "", string words = "") => new("0123456789abcdef0123456789abcdef", Relay, Now, problem, resource, words, true, 51, 4200, "", "wifi", "1.0.23");

    [Fact]
    public void The_complaint_has_the_fields_of_the_contract_and_survives_the_queue_file()
    {
        var record = Complaint("resource", "other", "сайт банка"); Assert.True(record.IsValid);
        Assert.Equal(new[] { "kind", "schema", "install_id", "report_id", "app", "sent_via", "complained_at", "server_id", "product", "via", "problem", "resource", "words", "connected", "ping_ms", "speed_kbit", "network_type" }.Order(), record.Json("f", "ZapretKVN", "windows", "direct").Select(kv => kv.Key).Order());
        Assert.Equal(record, ComplaintRecord.Restore(record.Stored())); var plain = Complaint("not_working") with { PingMs = null, SpeedKbit = null }; Assert.Equal(plain, ComplaintRecord.Restore(plain.Stored()));
        Assert.DoesNotContain(plain.Json("f", "a", "windows", "direct"), kv => kv.Key is "resource" or "words" or "ping_ms" or "speed_kbit"); Assert.Null(ComplaintRecord.Restore("{broken")); Assert.Null(ComplaintRecord.Restore("{}"));
    }

    [Fact]
    public void A_resource_belongs_to_its_problem_and_words_to_other()
    {
        Assert.True(Complaint("resource", "youtube").IsValid); Assert.False(Complaint("resource").IsValid); Assert.False(Complaint("slow", "youtube").IsValid); Assert.False(Complaint("resource", "youtube", "x").IsValid); Assert.False(Complaint("resource", "other", "a  b").IsValid); Assert.False(Complaint("sleepy").IsValid);
    }

    static string Chars(params int[] codes) => string.Concat(codes.Select(c => new Rune(c).ToString()));

    [Fact]
    public void Typed_words_become_one_clean_line()
    {
        Assert.Equal("сайт банка не открывается", ComplaintRecord.CleanWords("  сайт\n\tбанка   не" + Chars(0xA0) + "открывается" + Chars(7) + " ")); Assert.Equal(Chars(0x1F468, 0x1F469), ComplaintRecord.CleanWords(Chars(0x1F468, 0x200D, 0x1F469)));
        Assert.Equal("", ComplaintRecord.CleanWords(Chars(0x20, 0x0A, 0x200B, 0xFEFF))); Assert.Equal(100, ComplaintRecord.CleanWords(new string('я', 300)).Length);
    }

    // ---- the reporter and the page, with the service as the one stand-in ----

    sealed class Service : IReportTransport
    {
        public int? Post = 202; public (int? Status, string? Body, string? Etag) Lines = (200, Body, "W/a1"); public readonly List<System.Text.Json.Nodes.JsonNode> Posts = new(); public readonly List<string?> Asked = new();
        public bool ClosedStraight; public readonly List<int?> Ports = new();
        public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct) { if (ClosedStraight && proxyPort is null) return Task.FromResult<(int?, byte[]?, string?)>((null, null, null)); lock (Posts) { if (Post is not null) Posts.Add(System.Text.Json.Nodes.JsonNode.Parse(body)!["reports"]![0]!); } return Task.FromResult<(int?, byte[]?, string?)>((Post, null, null)); }
        public Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public Task<(int? Status, byte[]? Body, string? Etag)> GetLinesAsync(string host, string? etag, int? proxyPort, CancellationToken ct) { Ports.Add(proxyPort); if (ClosedStraight && proxyPort is null) return Task.FromResult<(int?, byte[]?, string?)>((null, null, null)); Asked.Add(etag); return Task.FromResult<(int?, byte[]?, string?)>((Lines.Status, Lines.Body is { } b ? Encoding.UTF8.GetBytes(b) : null, Lines.Etag)); }
    }

    static async Task Until(Func<bool> done) { for (var c = System.Diagnostics.Stopwatch.StartNew(); c.Elapsed < TimeSpan.FromSeconds(60) && !done();) await Task.Delay(20); Assert.True(done()); }

    [Fact]
    public async Task A_complaint_without_a_network_waits_on_disk_and_goes_with_the_next_run_and_the_marks_are_asked_no_more_than_needed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-complaint-" + Guid.NewGuid().ToString("N")[..8]); bool before = ReportChecks.LineMarksLive; ReportChecks.LineMarksLive = true; long now = Now;
        try
        {
            ClientReporter Make(Service s) => new(dir, "1.0.23", () => null, nowMs: () => now, transport: s, enabled: true, random: new Random(3));
            var file = Path.Combine(dir, "complaints.jsonl"); var service = new Service { Post = null }; var first = Make(service); var seen = new List<ComplaintState>(); first.ComplaintChanged += (_, s) => { lock (seen) seen.Add(s); };
            Assert.Null(first.Complain(Relay, "resource", "", "", true, null, null, "")); Assert.NotNull(first.Complain(Relay, "resource", "other", " сайт\nбанка ", true, 51, 0, ""));
            await Until(() => { lock (seen) return seen.Contains(ComplaintState.Waiting); }); Assert.Single(File.ReadAllLines(file));
            service = new Service(); var second = Make(service); await second.Flush(); await Until(() => service.Posts.Count == 1 && !File.Exists(file));
            Assert.Equal("complaint", service.Posts[0]["kind"]!.ToString()); Assert.Equal("сайт банка", service.Posts[0]["words"]!.ToString()); Assert.Equal("3f9a0c21be", service.Posts[0]["via"]!.ToString()); Assert.Null(service.Posts[0]["speed_kbit"]);
            seen.Clear(); second.ComplaintChanged += (_, s) => { lock (seen) seen.Add(s); }; second.Complain(Good, "slow", "", "x", false, null, null, ""); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Accepted); }); Assert.Null(service.Posts[1]["words"]);
            service.Post = 400; second.Complain(Good, "slow", "", "", false, null, null, ""); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Refused); }); Assert.False(File.Exists(file)); Assert.Equal("1", service.Posts[2]["schema"]!.ToString());

            // the history of breaks (contract `complaint` schema 2): waits on disk like any complaint and keeps its breaks
            var breaks = new[] { new ComplaintBreak(1_798_733_733_000, 80, "other_server"), new ComplaintBreak(1_798_729_353_000, 7, "back") }; var third = Make(new Service { Post = null }); seen.Clear(); third.ComplaintChanged += (_, s) => { lock (seen) seen.Add(s); };
            Assert.Single(third.SendBreaks(new[] { new BreaksOfLine(Relay, breaks, 11, true, ""), new BreaksOfLine(Good, new[] { breaks[0] with { Seconds = 4 } }, null, false, "") })); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Waiting); });
            var taking = new Service(); await Make(taking).Flush(); await Until(() => taking.Posts.Count == 1 && !File.Exists(file)); var told = taking.Posts[0]; Assert.Equal(("2", "losing", "11"), (told["schema"]!.ToString(), told["problem"]!.ToString(), told["short_30d"]!.ToString()));
            Assert.Equal("""[{"at":"2026-12-31T16:15:33Z","s":80,"end":"other_server"},{"at":"2026-12-31T15:02:33Z","s":7,"end":"back"}]""", told["breaks"]!.ToJsonString());

            await second.AskLines(); Assert.Equal(LineMark.Loses, Assert.Single(second.LineStateOf(Relay)!.Marks)); await second.AskLines(); Assert.Single(service.Asked);   // the copy is fresh
            now += 16 * Minute; service.Lines = (304, null, null); await second.AskLines(); Assert.Equal(new[] { null, "W/a1" }, service.Asked); Assert.Equal(now, second.LineStateOf(Relay)!.CheckedAt);
            now += 16 * Minute; service.Lines = (404, null, null); await second.AskLines(); now += 2 * Minute; await second.AskLines(); Assert.Equal(3, service.Asked.Count);   // a service without the address is not asked every minute
        }
        finally { ReportChecks.LineMarksLive = before; Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_page_asks_the_reason_in_one_click_and_says_what_became_of_it()
    {
        var sent = new List<string>(); var server = new Kvn.Core.ServerItem { Name = "x" };
        Kvn.Core.ComplaintVM Page() => new(server, (p, r, w) => { sent.Add($"{p}/{r}/{w}"); return "id"; }, () => { });
        var page = Page(); page.Choices[0].Cmd.Execute(null); Assert.Equal("not_working//", sent[^1]); Assert.False(page.Asking); Assert.Equal("Отправляем…", page.AnswerTitle);
        page.Moved("other", ComplaintState.Refused); Assert.Equal("Отправляем…", page.AnswerTitle); page.Moved("id", ComplaintState.Accepted); Assert.Equal("Сбоев на этом сервере пока не видим, проверим", page.AnswerText);
        server.Service = new LineState(new[] { LineMark.Slow, LineMark.Loses }, Now); page.Moved("id", ComplaintState.Accepted); Assert.Equal("Мы уже знаем: сервер замедлен", page.AnswerText); Assert.Equal("Замедлен · Теряет пакеты", server.ServiceWord);
        page = Page(); page.Choices[^1].Cmd.Execute(null); Assert.True(page.CanGoBack); Assert.False(page.Typing); page.Choices[^1].Cmd.Execute(null); Assert.True(page.Typing); page.Words = "сайт"; page.SendCmd.Execute(null); Assert.Equal("resource/other/сайт", sent[^1]);
        page = Page(); page.Choices[^1].Cmd.Execute(null); page.Choices[0].Cmd.Execute(null); Assert.Equal("resource/youtube/", sent[^1]);
    }

    /// The live answer of reports.zapret.moe of 2026-12-26 01:46 MSK, cut to the leaving lines and three others (`corpus/lines-leaving.real.json`).
    [Fact]
    public void A_line_on_its_way_out_keeps_its_marks_and_one_nobody_knows_about_has_no_state()
    {
        var real = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "lines-leaving.real.json")); var book = new LineMarksBook(); const long at = 1_798_239_960_000; Assert.True(book.OnReply(200, real, "x", at));
        var leaving = LineMarksBook.ParseLeaving(real); Assert.Equal(40, leaving.Count); var states = leaving.Keys.Select(l => book.StateOf(l, at)!).ToList();
        Assert.Equal(16, states.Count(s => !s.Known)); Assert.Equal(16, states.Count(s => s.Marks.Count > 0)); Assert.Equal(6, states.Count(s => s.Leaving!.DayAhead(at) is null));
        var fourth = book.StateOf(new ServerRef("4uk", "awg"), at)!.Leaving!; Assert.Equal("Скоро уйдёт, 31.12", fourth.Text(at)); Assert.Equal("Скоро уйдёт", fourth.Text(1_798_675_200_000));
        Assert.Equal(3, LineMarksBook.Parse(real)!.Keys.Count(l => book.StateOf(l, at)!.Leaving is null)); book.OnReply(503, null, null, at); Assert.Null(book.StateOf(new ServerRef("4uk", "awg"), at));
        var broken = LineMarksBook.ParseLeaving("""{"v":1,"lines":[],"leaving_words":{"ru":" "},"leaving":[{"server_id":"gafam","product":"vless","leaves_at":"soon"},{"server_id":"rusina","product":"vless","leaves_at":-5},{"product":"vless"},7]}""");
        Assert.Equal(2, broken.Count); Assert.All(broken.Values, l => Assert.Equal(new LineLeaving("Скоро уйдёт", null), l));
    }
}
