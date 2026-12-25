using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// Error signatures and the compacted journal (contract v2, docs/design/errors-and-auto-logs-v2.md) on the real WARN/ERROR lines of the owner's journal of 2026-12-21 (addresses and names replaced by
/// documentation placeholders, nothing else changed).
public class ErrorSignaturesTests
{
    static List<string> Real() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "corpus", "journal-warn-error-owner-pc-2026-12-21.real.txt")).Where(l => l.Length > 0).ToList();
    static (string Level, string Source, string Text) Split(string line) { var p = line.Split(' ', 4, StringSplitOptions.None); var rest = line[24..]; var level = rest[..5].Trim(); var source = rest[6..15].Trim(); return (level, source, rest[15..]); }

    [Fact]
    public void The_same_error_with_other_numbers_is_one_group_and_different_errors_are_not()
    {
        var lines = Real(); long t = 0; var c = new ErrorCollector(() => t += 1000);
        foreach (var l in lines) { var (level, source, text) = Split(l); var (kind, signed) = ErrorSignatures.Classify(source, text); c.Note(kind, source, level, "", null, signed, l); }
        var groups = c.Take();
        var stalls = groups.Where(g => g.ErrorKind == "stall").ToList(); Assert.Equal(12, stalls.Sum(g => g.Count)); Assert.Equal(7, stalls.Count);   // twelve frozen windows, named by what was busy and where the window was: 7 causes
        Assert.Equal(6, stalls.Max(g => g.Count)); Assert.Contains("UIAutomationCore", stalls.MaxBy(g => g.Count)!.Text);   // six of them one freeze inside UI Automation (the ping pass driven through it, 18:26-18:27)
        var eof = groups.Single(g => g.Text.EndsWith("read http request: EOF")); Assert.Equal(4, eof.Count);
        Assert.Equal("sing-box", eof.Source); Assert.Equal("ERROR", eof.Level); Assert.Contains("<ip>", eof.Text); Assert.DoesNotContain("192.0.2", eof.Text);   // the address is not part of the signature
        Assert.Contains("192.0.2.1", eof.Sample);   // the sample keeps the real line (owner decision)
        Assert.Equal(18, groups.Count);   // 29 real lines, 18 different errors
        Assert.Equal(groups.Count, groups.Select(g => g.Sig).Distinct().Count());
        Assert.False(c.Any, "Take starts a new window");
    }

    /// The rules of the intake (2026-12-22): one sign outside them refuses the record, one body over 128 KB refuses the batch. The journal here is the owner's own, colour codes included.
    [Fact]
    public void Every_record_of_the_real_journal_is_one_the_intake_takes_and_a_full_batch_fits()
    {
        long t = 1_798_000_000_000; var c = new ErrorCollector(() => t += 1000); foreach (var l in Real()) { var (level, source, text) = Split(l); c.Note("log", source, level, @"System.IO.IOException \ x", new[] { "C:/a b/File.cs Method:12", "" }, text, (char)27 + "[33m" + l); }
        var records = c.Take().Select(g => ErrorSignatures.RecordJson("3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "zapret-kvn-next", "windows", "1.0.2", g, "direct")).ToList();
        foreach (var o in records)
        {
            Assert.Matches("^[A-Za-z0-9_.:/ -]{1,64}$", (string)o["source"]!); Assert.Matches(@"^[^\s/\\]{1,200}$", (string)o["type"]!); Assert.All((JsonArray)o["where"]!, f => Assert.Matches(@"^[^\s/\\]{1,200}$", (string)f!)); Assert.InRange(((string)o["text"]!).Length, 1, 512); Assert.InRange(((string)o["sample"]!).Length, 1, 1024);
            foreach (var key in new[] { "text", "sample" }) Assert.DoesNotContain((string)o[key]!, ch => char.IsControl(ch) && ch is not ('\n' or '\t'));
        }
        var sources = Real().Select(l => Split(l).Source).Distinct().ToList(); Assert.Contains("окно", sources); Assert.Equal(sources.Count, records.Select(o => (string)o["source"]!).Distinct().Count());   // «окно» and «пинг» both arrived as ____ in the first live batch
        foreach (var latin in new[] { "okno", "ping", "zapusk" }) Assert.Contains(records, o => (string)o["source"]! == latin);
        var longest = records.Max(o => System.Text.Encoding.UTF8.GetByteCount(Kvn.Services.Reports.PyJson.Dumps(o, false))); Assert.InRange((longest + 1) * ErrorSignatures.PerBatch, 1, 128 * 1024);   // the serializer of the real request
    }

    sealed class Intake : IReportTransport
    {
        public readonly List<(int Bytes, List<string> Sigs)> Got = new();
        /// The reporter sends from its own thread: a reader takes a copy, never the live list.
        public List<(int Bytes, List<string> Sigs)> Snapshot() { lock (Got) return Got.ToList(); }
        public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct) => Task.FromResult<(int?, byte[]?, string?)>((400, null, null));   // a plain body is not how signatures go
        public Task<(int? Status, byte[]? Body, string? Date)> PostGzipAsync(string host, byte[] gzipBody, int? proxyPort, CancellationToken ct)
        {
            using var gz = new System.IO.Compression.GZipStream(new MemoryStream(gzipBody), System.IO.Compression.CompressionMode.Decompress); var o = JsonNode.Parse(gz)!;
            lock (Got) Got.Add((gzipBody.Length, ((JsonArray)o["reports"]!).Select(r => (string)r!["sig"]!).ToList())); return Task.FromResult<(int?, byte[]?, string?)>((202, null, null));
        }
        public Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }

    static List<ErrorGroup> Groups(Func<long> now)
    {
        var c = new ErrorCollector(now); foreach (var l in Real()) { var (level, source, text) = Split(l); var (kind, signed) = ErrorSignatures.Classify(source, text); var p = Kvn.Services.Problems.ProblemCatalog.Classify(level, source, text); c.Note(kind, source, level, "", null, signed, l, p.Code, Kvn.Services.Problems.ProblemCatalog.SeverityCode(p.Severity)); } return c.Take();
    }

    /// The filter freezes a connection after about 16 KB: every request of the real journal's signatures stays under 8 KB compressed, and each signature arrives once.
    [Fact]
    public async Task Signatures_go_compressed_in_requests_the_filter_lets_through()
    {
        var root = Path.Combine(Path.GetTempPath(), "kvn-sig-" + Guid.NewGuid().ToString("N")[..8]); var intake = new Intake(); var log = new List<string>(); var groups = Groups(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        try
        {
            var reporter = new ClientReporter(root, "1.0.3", () => null, transport: intake, enabled: true, log: s => { lock (log) log.Add(s); });
            var windows = 6; for (int i = 0; i < windows; i++) reporter.OnErrorGroups(groups);   // six windows waiting, as after a night without a network
            var store = new ErrorGroupStore(Path.Combine(root, "error-groups.json"), () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            // an empty store also means «not written yet»: the end is every signature at the intake and nothing left in the store
            for (int i = 0; i < 400 && (intake.Snapshot().Sum(g => g.Sigs.Count) < groups.Count * windows || store.Size() > 0); i++) await Task.Delay(50);
            var got = intake.Snapshot(); string[] said; lock (log) said = log.ToArray(); Assert.True(store.Size() == 0, string.Join("\n", said)); Assert.All(got, g => Assert.InRange(g.Bytes, 1, IngestHosts.MaxBodyBytes)); Assert.True(got.Count > 1);
            Assert.Equal(groups.Count * windows, got.Sum(g => g.Sigs.Count)); Assert.Equal(groups.Select(g => g.Sig).OrderBy(x => x), got.SelectMany(g => g.Sigs).Distinct().OrderBy(x => x));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    /// The live intake (KVN_LIVE_APP_ERRORS=1, run on win10 by hand): the signatures of the real journal (placeholders for addresses) through the app's own reporter must be taken (202).
    [Fact]
    public async Task Live_error_signatures_are_taken_by_the_intake()
    {
        if (Environment.GetEnvironmentVariable("KVN_LIVE_APP_ERRORS") != "1") return;
        var root = Path.Combine(Path.GetTempPath(), "kvn-live-sig-" + Guid.NewGuid().ToString("N")[..8]); var log = new List<string>();
        try
        {
            var reporter = new ClientReporter(root, "1.0.1", () => null, enabled: true, log: s => { lock (log) log.Add(s); }); reporter.OnErrorGroups(Groups(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            var store = new ErrorGroupStore(Path.Combine(root, "error-groups.json"), () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); for (int i = 0; i < 600 && store.Size() > 0; i++) await Task.Delay(100);
            string all; lock (log) all = string.Join(Environment.NewLine, log); File.WriteAllText(Path.Combine(Path.GetTempPath(), "kvn-live-sig.log"), all + Environment.NewLine + "waiting " + store.Size());
            Assert.Equal(0, store.Size()); Assert.Contains("HTTP 202", all); Assert.DoesNotContain("refused", all);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    /// The line of the owner's PC was no crash: Windows was closing. The same exit code is now described as that, and any other code stays a crash.
    [Fact]
    public void A_core_ended_by_the_closing_of_Windows_is_no_crash()
    {
        var (_, _, text) = Split(Real().First(l => l.Contains("неожиданно завершился"))); var m = System.Text.RegularExpressions.Regex.Match(text, @"^(\S+) неожиданно завершился \(код (-?\d+)\)$"); Assert.True(m.Success, text);
        int code = int.Parse(m.Groups[2].Value); Assert.Equal(Kvn.Domain.SessionEnd.ExitCode, code); var now = Kvn.Domain.SessionEnd.Describe(m.Groups[1].Value, code); Assert.True(Kvn.Domain.SessionEnd.Is(now)); Assert.DoesNotContain("неожиданно", now);
        Assert.False(Kvn.Domain.SessionEnd.Is(text)); Assert.Equal(text.Replace(m.Groups[2].Value, "1"), Kvn.Domain.SessionEnd.Describe(m.Groups[1].Value, 1));
    }

    [Fact]
    public void The_record_has_the_agreed_fields_and_survives_the_disk()
    {
        var line = Real().First(l => l.Contains("неожиданно завершился")); var (level, source, text) = Split(line);
        long now = 1_798_000_000_000; var c = new ErrorCollector(() => now); c.Note("log", source, level, "", new[] { "Kvn.Cores.ConnectionSession.WatchAsync:668" }, text, line, "core.exit", "critical"); var g = c.Take().Single();
        var dir = Path.Combine(Path.GetTempPath(), "kvn-err-" + Guid.NewGuid().ToString("N")[..8]); var store = new ErrorGroupStore(Path.Combine(dir, "error-groups.json"), () => now);
        store.Add(new[] { g }, "1.0.1"); var back = new ErrorGroupStore(Path.Combine(dir, "error-groups.json"), () => now).Due(10).Single();
        Assert.Equal(g with { Where = back.Group.Where }, back.Group); Assert.Equal(g.Where, back.Group.Where); Assert.Equal("1.0.1", back.Version);   // every field round-trips (Zapret KVN once lost a field for ten releases)
        var o = ErrorSignatures.RecordJson("3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4", "zapret-kvn-next", "windows", back.Version, back.Group, "direct", "", 0, back.ReportId);
        var want = new[] { "kind", "schema", "install_id", "report_id", "app", "sig", "count", "occurred_at", "sent_via", "error_kind", "source", "level", "where", "text", "first", "sample", "category", "severity" };   // no exception here: the type is left out, not sent empty
        Assert.Equal(want.OrderBy(x => x), o.Select(kv => kv.Key).OrderBy(x => x));
        Assert.Equal("app_error", (string)o["kind"]!); Assert.Equal(3, (int)o["schema"]!); Assert.Equal(("core.exit", "critical"), ((string)o["category"]!, (string)o["severity"]!)); Assert.Equal("log", (string)o["error_kind"]!); Assert.Equal("core", (string)o["source"]!);
        Assert.Equal("naive неожиданно завершился (код #)", (string)o["text"]!); Assert.Matches("^[0-9a-f]{16}$", (string)o["sig"]!);
        store.Sent(new[] { back }); Assert.Equal(0, store.Size());
        Directory.Delete(dir, true);
    }

    [Fact]
    public void What_the_core_says_at_every_start_is_not_counted_as_a_problem()
    {
        Assert.True(ErrorSignatures.Reminder("xray", "common/errors: The feature WebSocket transport (with ALPN http/1.1, etc.) is deprecated, not recommended for using and might be removed. Please migrate to XHTTP H2 & H3 as soon as possible."));
        Assert.True(ErrorSignatures.Reminder("xray", "core: Xray 26.12.22 started"));
        Assert.False(ErrorSignatures.Reminder("xray", "transport/internet/websocket: failed to dial"));
        Assert.False(ErrorSignatures.Reminder("sing-box", "legacy DNS server strategy is deprecated"));
    }

    [Fact]
    public void A_new_build_does_not_split_a_signature_by_its_line_numbers()
        => Assert.Equal(ErrorSignatures.Sig("exception", "app", "crash:IOException", "x", new[] { "Kvn.A.B:10" }), ErrorSignatures.Sig("exception", "app", "crash:IOException", "x", new[] { "Kvn.A.B:12" }));

    [Fact]
    public void The_compacted_real_journal_keeps_every_error_and_the_order()
    {
        // the owner's whole day journal is private (addresses of his servers): KVN_REAL_LOG_DIR points at a folder with app.log / app.1.log copies; without it the test proves the fixture only
        var dir = Environment.GetEnvironmentVariable("KVN_REAL_LOG_DIR"); var files = dir is { Length: > 0 } && Directory.Exists(dir) ? Directory.GetFiles(dir, "*.log") : Array.Empty<string>();
        var lines = files.Length > 0 ? files.SelectMany(File.ReadAllLines).Where(l => l.Length > 0).ToList() : Real();
        var compact = JournalCompactor.Compact(lines);
        foreach (var e in lines.Where(l => l.Contains(" WARN ") || l.Contains(" ERROR ")).Select(JournalCompactor.Key).Distinct()) Assert.Contains(compact, c => JournalCompactor.Key(c.Split(" ×")[0]) == e);
        var times = compact.Select(c => c[..19]).ToList(); Assert.Equal(times.OrderBy(x => x, StringComparer.Ordinal), times);
        if (files.Length > 0) Assert.True(compact.Count * 2 < lines.Count, $"{compact.Count} of {lines.Count} lines");
    }
}
