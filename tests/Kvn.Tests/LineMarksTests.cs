using System.Text;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The same cases as Android `LineMarksTest`.
public class LineMarksTests
{
    const long Now = 1_798_200_000_000, Minute = 60_000;
    /// The example of the contract, an unknown mark, two marks in the wrong order and two lines that break the contract.
    const string Body = """{"v":1,"lines":[{"server_id":"vevol","product":"vless","marks":[]},{"server_id":"gafam","product":"naive","via":"3f9a0c21be","marks":["loses"]},{"server_id":"hipge","product":"vless","marks":["loses","sleepy","down"]},{"server_id":"Bad Id","product":"vless","marks":["down"]},{"product":"vless","marks":["down"]}]}""";
    static readonly ServerRef Good = new("vevol", "vless"), Relay = new("gafam", "naive", "3f9a0c21be");

    [Fact]
    public void A_line_is_found_by_its_id_product_and_entry_and_the_worst_mark_is_first()
    {
        var book = new LineMarksBook(); Assert.Null(book.StateOf(Good, Now)); Assert.True(book.OnReply(200, Body, "W/a1", Now)); Assert.Empty(book.StateOf(Good, Now)!.Marks); Assert.Equal(new[] { LineMark.Loses }, book.StateOf(Relay, Now)!.Marks);
        Assert.Null(book.StateOf(new ServerRef("gafam", "naive"), Now)); Assert.Equal(new[] { LineMark.Down, LineMark.Loses }, book.StateOf(new ServerRef("hipge", "vless"), Now)!.Marks); Assert.Null(book.StateOf(new ServerRef("rusina", "vless"), Now)); Assert.Equal("W/a1", book.Etag);
        Assert.Equal("Теряет пакеты", LineMark.Loses.Word());
    }

    [Fact]
    public void An_unchanged_answer_moves_the_time_of_the_check_and_silence_takes_the_marks_off_after_half_an_hour()
    {
        var book = new LineMarksBook(); book.OnReply(200, Body, "x", Now); Assert.True(book.OnReply(304, null, null, Now + 20 * Minute)); Assert.Equal(Now + 20 * Minute, book.StateOf(Relay, Now + 25 * Minute)!.CheckedAt);
        Assert.False(book.OnReply(null, null, null, Now + 40 * Minute)); Assert.NotNull(book.StateOf(Relay, Now + 50 * Minute)); Assert.Null(book.StateOf(Relay, Now + 51 * Minute)); Assert.Equal("x", book.Etag);
        Assert.True(book.OnReply(304, null, null, Now + 60 * Minute)); Assert.NotNull(book.StateOf(Relay, Now + 60 * Minute));
    }

    [Fact]
    public void After_a_503_nothing_is_shown_and_the_next_question_asks_for_everything()
    {
        var book = new LineMarksBook(); book.OnReply(200, Body, "x", Now); Assert.True(book.OnReply(503, null, null, Now + 1)); Assert.Null(book.StateOf(Relay, Now + 1)); Assert.Null(book.Etag);
        Assert.False(book.OnReply(304, null, null, Now + 2)); Assert.False(book.OnReply(200, "<html>", "y", Now + 3)); Assert.False(book.OnReply(200, """{"v":2,"lines":[]}""", "y", Now + 4)); Assert.Null(book.Etag);
    }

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
        public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct) { lock (Posts) { if (Post is not null) Posts.Add(System.Text.Json.Nodes.JsonNode.Parse(body)!["reports"]![0]!); } return Task.FromResult<(int?, byte[]?, string?)>((Post, null, null)); }
        public Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public Task<(int? Status, byte[]? Body, string? Etag)> GetLinesAsync(string host, string? etag, int? proxyPort, CancellationToken ct) { Asked.Add(etag); return Task.FromResult<(int?, byte[]?, string?)>((Lines.Status, Lines.Body is { } b ? Encoding.UTF8.GetBytes(b) : null, Lines.Etag)); }
    }

    static async Task Until(Func<bool> done) { for (int i = 0; i < 300 && !done(); i++) await Task.Delay(20); Assert.True(done()); }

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
            service.Post = 400; second.Complain(Good, "slow", "", "", false, null, null, ""); await Until(() => { lock (seen) return seen.Contains(ComplaintState.Refused); }); Assert.False(File.Exists(file));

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
}
