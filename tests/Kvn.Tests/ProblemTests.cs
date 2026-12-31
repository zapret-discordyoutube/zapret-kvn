using Kvn.Services.Problems;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The type and the severity of errors and warnings. The lines are the ones of real journals (owner's PC and field archives of December 2026), with addresses replaced.
[Collection("AppErrors sink")]   // one sink for the whole process: side by side one class took it from the other (gate of 1.0.29, 2026-12-27)
public class ProblemTests
{
    [Theory]
    [InlineData("ERROR", "core", "Xray: процесс завершился (код 23) до готовности", "core.exit", "critical")]
    [InlineData("ERROR", "core", "naive неожиданно завершился (код 0xc0000005)", "core.exit", "critical")]
    [InlineData("ERROR", "core", "Xray не принял выбранный сервер: invalid UUID: x", "core.config", "critical")]
    [InlineData("WARN", "core", "[xray] ядро не приняло outbound __app_proxy_1: запускаем без него (попытка 2)", "core.config", "warning")]
    [InlineData("WARN", "ui", "интерфейс не отвечал 1240 мс; занят: окно: OnTraffic", "window.stall", "warning")]
    [InlineData("WARN", "ui", "интерфейс не отвечал 6100 мс; занят: команда: FindAsync", "window.stall", "error")]
    [InlineData("WARN", "запуск", "медленно: список серверов в таблицу — 640 мс", "window.slow", "warning")]
    [InlineData("ERROR", "subs", "Подписка «А»: Не удалось загрузить подписку. Виноват: сервер подписки (бот).", "subscription", "error")]
    [InlineData("ERROR", "sing-box", "[1f2e3d4c 12.3s] connection: open connection to example.com:443 using outbound/direct[direct]: dial tcp 203.0.113.1:443: i/o timeout", "site", "warning")]
    [InlineData("ERROR", "sing-box", "[1f2e3d4c 5.0s] connection: open connection to 203.0.113.1:443 using outbound/direct[__app_server]: dial tcp 203.0.113.1:443: i/o timeout", "server.silent", "error")]   // the door of the server gate leads to OUR server
    [InlineData("ERROR", "sing-box", "[1f2e3d4c 1ms] connection: open connection to example.com:443 using outbound/socks[proxy]: EOF", "server.silent", "error")]
    [InlineData("ERROR", "sing-box", "[1f2e3d4c 1ms] inbound/http[http-in]: process connection from 127.0.0.1:5: read http request: EOF", "local", "warning")]
    [InlineData("ERROR", "sing-box", "[1f2e3d4c 1ms] connection: open connection to example.com:443 using outbound/block[block]: operation not permitted", "rule.block", "warning")]
    [InlineData("WARN", "core", "Проверка задержки через туннель не удалась: The SSL connection could not be established", "server.silent", "warning")]
    [InlineData("ERROR", "naive-relay", "что-то новое от ядра", "core.log", "error")]
    [InlineData("WARN", "совсем", "чего правила не знают", "other", "warning")]
    public void Every_line_has_a_type_and_a_severity(string level, string source, string text, string code, string severity)
    {
        var k = ProblemCatalog.Classify(level, source, text); Assert.Equal((code, severity), (k.Code, ProblemCatalog.SeverityCode(k.Severity))); Assert.Equal(k.Code == "core.config" ? k.Title : ProblemCatalog.Titles[k.Code], k.Title); Assert.Matches("^[a-z]{2,16}(\\.[a-z_]{2,24})?$", k.Code);   // the shape the intake takes
    }

    /// The same file stands in the Android repository (ProblemCatalogTest there has the same hash): a change goes into both.
    [Fact]
    public void The_types_are_the_same_file_on_both_platforms()
    {
        using var s = typeof(ProblemCatalog).Assembly.GetManifestResourceStream("problem-types.json")!; using var r = new StreamReader(s); var text = r.ReadToEnd().Replace("\r\n", "\n"); Assert.Equal("7293c3ef777815bd6e75d4c271ac0cea6c9d4e6a621adfa159419d5a4add94f7", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant());
    }

    [Fact]
    public void The_same_error_is_one_entry_that_lives_over_a_restart_and_only_a_new_one_is_urgent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-problems-" + Guid.NewGuid().ToString("N")[..8]); var now = new DateTime(2026, 12, 26, 1, 0, 0);
        try
        {
            var j = new ProblemJournal(dir, () => now); bool Note(string level, string source, string text) => j.Note(now, ProblemCatalog.Classify(level, source, text), "log", source, text, text, "1.0.24");
            Assert.True(Note("WARN", "ui", "интерфейс не отвечал 1240 мс")); now = now.AddMinutes(1); Assert.False(Note("WARN", "ui", "интерфейс не отвечал 900 мс")); Assert.True(Note("ERROR", "core", "Xray: процесс завершился (код 23) до готовности"));
            now = now.AddMinutes(20); Assert.True(Note("WARN", "ui", "интерфейс не отвечал 300 мс"));   // a new window
            var list = j.Snapshot(); Assert.Equal(new[] { ("core.exit", 1), ("window.stall", 3) }, list.Select(p => (p.Code, p.Count))); j.Save(); Assert.False(j.Pending);
            var again = new ProblemJournal(dir, () => now); again.Load(); Assert.Equal(list, again.Snapshot()); var log = File.ReadAllLines(Path.Combine(dir, "errors.log")); Assert.Equal(4, log.Length); Assert.Contains("critical core.exit", log[2]);
            var late = new ProblemJournal(dir, () => now.AddDays(15)); late.Load(); Assert.Empty(late.Snapshot()); j.Clear(); j.Save(); again = new ProblemJournal(dir, () => now); again.Load(); Assert.Empty(again.Snapshot());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_program_that_fails_in_a_loop_does_not_flood_the_service_and_keeps_the_worst()
    {
        var now = new DateTime(2026, 12, 26, 1, 0, 0); var j = new ProblemJournal(null, () => now); int urgent = 0; string Word(int i) => string.Concat(i.ToString().Select(c => (char)('а' + c - '0')));
        j.Note(now, ProblemCatalog.Classify("ERROR", "core", "naive неожиданно завершился"), "log", "core", "naive неожиданно завершился", "naive неожиданно завершился", "1");
        for (int i = 0; i < 400; i++) { var t = "новая беда " + Word(i); if (j.Note(now.AddSeconds(i), ProblemCatalog.Classify("WARN", "x", t), "log", "x", t, t, "1")) urgent++; }
        Assert.Equal(ProblemJournal.UrgentPerHour - 1, urgent); Assert.Equal(ProblemJournal.MaxKept, j.Snapshot().Count); Assert.Equal("core.exit", j.Snapshot()[0].Code);
    }

    /// The first two «critical» reports of 1.0.25 (26.12.2026) came from tasks nobody awaited: the program had not even noticed them.
    [Fact]
    public void An_exception_the_program_survived_is_an_error_and_not_a_crash()
    {
        var seen = new List<AppError>(); AppErrors.SetSink(seen.Add);
        try { AppErrors.NoteCrash(new ObjectDisposedException("x"), survived: true); AppErrors.NoteCrash(new ObjectDisposedException("x")); } finally { AppErrors.SetSink(null); }
        Assert.Equal(new[] { "error", "critical" }, seen.Where(e => e.Code == "crash:ObjectDisposedException").Select(e => ProblemCatalog.SeverityCode(ProblemCatalog.ExceptionOf(e.Survived).Severity))); Assert.Equal(ProblemCatalog.Crash, ProblemCatalog.ExceptionOf(true).Code);
        Assert.Equal(new[] { ("background", "ObjectDisposedException"), ("app", "crash:ObjectDisposedException") }, seen.Where(e => e.Code == "crash:ObjectDisposedException").Select(AppErrors.SignatureOf).Select(s => (s.Source, s.Type)));
    }

    /// Schema 2 as the intake has it now; with the switch on the two fields go as schema 3 (from 28.12.2026).
    [Fact]
    public void The_two_fields_travel_only_when_the_intake_takes_them()
    {
        var c = new ErrorCollector(() => 1000); c.Note("log", "core", "ERROR", "", null, "Xray: процесс завершился (код 23)", "sample", "core.exit", "critical"); var g = c.Take().Single(); var id = new string('a', 32); var was = ErrorSignatures.CarriesProblem;
        try { ErrorSignatures.CarriesProblem = false; var two = ErrorSignatures.RecordJson(id, "Zapret KVN", "windows", "1.0.24", g, "direct"); Assert.Equal(2, two["schema"]!.GetValue<int>()); Assert.Null(two["category"]); ErrorSignatures.CarriesProblem = true; var three = ErrorSignatures.RecordJson(id, "Zapret KVN", "windows", "1.0.24", g, "direct"); Assert.Equal((3, "core.exit", "critical"), (three["schema"]!.GetValue<int>(), three["category"]!.ToString(), three["severity"]!.ToString())); }
        finally { ErrorSignatures.CarriesProblem = was; }
    }
}
