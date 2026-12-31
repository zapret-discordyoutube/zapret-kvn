using Kvn.Core;
using Kvn.Services;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The person's own history of breaks. The breaks are those of the hour probe of 2026-12-31 (80 s at 19:15:33, 7 s, 12 s); the same cases as Android `BreakHistoryTest`.
public class BreakHistoryTests
{
    static readonly DateTime Eve = new(2026, 12, 31, 19, 15, 33);
    static (BreakHistory History, string File) Make() { var f = Path.Combine(Path.GetTempPath(), "kvn-br-" + Guid.NewGuid().ToString("N")[..8], "breaks.json"); return (new(f), f); }

    [Fact]
    public void What_the_core_saw_and_the_program_left_is_one_break_and_survives_a_restart()
    {
        var (h, f) = Make(); h.Add(new(Eve, 78, "a", "Playge", BreakEnd.Unknown)); h.Add(new(Eve.AddSeconds(4), 76, "a", "Playge", BreakEnd.OtherServer, "Playfindep")); h.Add(new(Eve.AddHours(-1), 7, "a", "Playge", BreakEnd.CameBack)); h.Add(new(Eve, 4.9, "a", "Playge", BreakEnd.CameBack));
        h.Add(new(Eve, 12, "b", "Hipolyak", BreakEnd.CameBack)); var again = new BreakHistory(f).Since(Eve.AddDays(-7)); Assert.Equal(3, again.Count);
        var left = Assert.Single(again, b => b.End == BreakEnd.OtherServer); Assert.Equal((Eve, 80.0, "Playfindep"), (left.At, left.Seconds, left.To)); Assert.Equal("Перешли на «Playfindep»", MainVM.EndText(left)); Assert.Equal(2, h.Since(Eve.AddDays(-7), "a").Count); Directory.Delete(Path.GetDirectoryName(f)!, true);
    }

    [Fact]
    public void Thirty_days_are_kept_and_short_pauses_are_a_number()
    {
        var (h, f) = Make(); h.Add(new(Eve.AddDays(-30), 9, "a", "Playge", BreakEnd.CameBack)); h.AddDay(Eve.AddDays(-30), 5, 100, "a"); h.Add(new(Eve.AddDays(-29), 9, "a", "Playge", BreakEnd.CameBack)); h.AddDay(Eve, 2, 60, "a"); h.AddDay(Eve, 1, 60, "b");
        Assert.Equal(new int?[] { 2, 1, 0 }, new[] { "a", "b", "c" }.Select(id => new BreakHistory(f).ShortOf(Eve.AddDays(-29), id)));
        Assert.Single(h.Since(DateTime.MinValue)); Assert.Equal(3, h.ShortSince(Eve.AddDays(-29))); File.WriteAllText(f, "{spoilt"); Assert.Empty(new BreakHistory(f).Since(DateTime.MinValue)); Directory.Delete(Path.GetDirectoryName(f)!, true);
    }

    /// The form of 1.1.1 does not say whose the short pauses were: nobody's name is put to them.
    [Fact]
    public void Short_pauses_of_an_older_version_belong_to_no_line()
    {
        var (_, f) = Make(); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, """{"V":1,"Breaks":[],"ByDay":[{"Day":"2026-12-31","Short":11,"WatchedSec":9000}]}"""); var h = new BreakHistory(f);
        Assert.Equal(11, h.ShortSince(Eve.AddDays(-29))); Assert.Null(h.ShortOf(Eve.AddDays(-29), "a")); Directory.Delete(Path.GetDirectoryName(f)!, true);
    }

    [Fact]
    public void Only_lines_of_ours_that_really_broke_are_sent_the_worst_first()
    {
        var (h, f) = Make(); h.Add(new(Eve.AddHours(-2), 5.4, "b", "Hipolyak", BreakEnd.CameBack)); h.Add(new(Eve.AddHours(-1), 7, "a", "Playge", BreakEnd.CameBack)); h.Add(new(Eve, 80, "a", "Playge", BreakEnd.OtherServer, "Playfindep"));
        h.Add(new(Eve.AddHours(-3), 41, "c", "Riga", BreakEnd.OwnNetwork)); h.Add(new(Eve.AddHours(-4), 9, "mine", "my own", BreakEnd.CameBack)); h.AddDay(Eve, 3, 60, "a");
        var lines = MainVM.BreaksToSend(h, Eve.AddMinutes(10), id => id == "mine" ? null : (new ServerRef(id, "naive", ""), id == "a", "k")); Assert.Equal(new[] { "a", "b" }, lines.Select(l => l.Line.ServerId)); Assert.Equal(new int?[] { 3, 0 }, lines.Select(l => l.ShortPauses)); Assert.Equal(new[] { true, false }, lines.Select(l => l.Connected));
        Assert.Equal(new[] { (80, "other_server"), (7, "back") }, lines[0].Breaks.Select(b => (b.Seconds, b.End))); Assert.Equal(new DateTimeOffset(Eve).ToUnixTimeMilliseconds(), lines[0].Breaks[0].AtMs); Directory.Delete(Path.GetDirectoryName(f)!, true);
    }

    [Fact]
    public void One_answer_for_several_complaints()
    {
        string Title(params ComplaintState[] s) => MainVM.SentText(s).Title; Assert.Equal("Отправляем…", Title(ComplaintState.Accepted, ComplaintState.Sending)); Assert.Equal("История отправлена", Title(ComplaintState.Accepted, ComplaintState.Refused));
        Assert.Equal("Отправим, когда появится связь", Title(ComplaintState.Accepted, ComplaintState.Waiting)); Assert.Equal("Отправить не получилось", Title(ComplaintState.Refused)); foreach (var end in Enum.GetValues<BreakEnd>()) Assert.True(new ComplaintBreak(1, 5, ComplaintBreak.EndOf(end)).Valid);
    }

    /// The agreed form of 2026-12-31 21:23; a word this program does not know says nothing, an old answer is not told.
    [Fact]
    public void The_quality_of_a_line_is_told_by_people_and_an_old_one_is_not_told()
    {
        static LineQuality? Of(string text) => LineQuality.Of(System.Text.Json.Nodes.JsonNode.Parse(text)); var q = Of("""{"level":"fair","breaks_h":1.4,"people_pct":7,"people_h":24,"delay_ms":48,"loss_pct":0.2,"speed_mbit":310,"video":"good","at":1798743000}""")!; long at = 1798743000_000;
        var said = MainVM.QualityOf(q, at + 180_000); Assert.Equal(("Среднее", "mid", "По данным сервиса, 3 мин назад"), (said.Word, said.Kind, said.From)); Assert.Equal("За сутки обрыв был=у 7 из 100; Задержка=48 мс; Потери=0,2 %; Скорость сервера=310 Мбит/с; Видео=идёт без остановок", string.Join("; ", said.Rows.Select(r => r.Key + "=" + r.Value)));
        Assert.Equal("Нет свежих данных", MainVM.QualityOf(q, at + LineQuality.FreshMs + 1).Word); Assert.Equal("Нет свежих данных", MainVM.QualityOf(null, at).Word); Assert.Equal(at, Of("""{"level":"good","at":"2026-12-31T18:50:00Z"}""")!.At); foreach (var bad in new[] { """{"level":"fine","at":1798743000}""", """{"level":"good"}""", "7" }) Assert.Null(Of(bad));
        var line = LineMarksBook.ParseQuality("""{"v":1,"lines":[{"server_id":"hipge","product":"naive","marks":[],"quality":{"level":"poor","at":1798743000}},{"server_id":"hipnl","product":"vless","marks":[]}]}"""); Assert.Equal("poor", Assert.Single(line).Value.Level);
    }

    [Fact]
    public void The_network_of_the_person_is_named_only_with_a_proof()
    {
        var p = LinePauses.Parse("""{"proxy":{"watched":180,"steps":[1,1,1,0],"udp_only":1,"tcp_only":1,"beside_dead":1,"beside_unknown":1,"broken":1,"longest":12500,"each":[{"from":1798733733000,"long":12500,"beside":-1},{"from":1798733833000,"long":6900,"broken":true}]}}""")["proxy"];
        Assert.Equal(new[] { BreakEnd.OwnNetwork, BreakEnd.Unknown }, p.Breaks.Select(MainVM.EndOf)); Assert.Equal(BreakEnd.CameBack, MainVM.EndOf(new(0, 7000, false, 0))); Assert.Equal(4, (p + p).Breaks.Count); Assert.Empty(LinePauses.Parse("""{"proxy":{"watched":1,"steps":[0,0,0,0]}}""")["proxy"].Breaks);
        Assert.Equal("80 с, 4 мин, 2 ч", string.Join(", ", new[] { 80.0, 240, 7200 }.Select(MainVM.LengthText)));
    }
}
