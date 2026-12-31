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
        var (h, f) = Make(); h.Add(new(Eve.AddDays(-30), 9, "a", "Playge", BreakEnd.CameBack)); h.AddDay(Eve.AddDays(-30), 5, 100); h.Add(new(Eve.AddDays(-29), 9, "a", "Playge", BreakEnd.CameBack)); h.AddDay(Eve, 2, 60); h.AddDay(Eve, 1, 60);
        Assert.Single(h.Since(DateTime.MinValue)); Assert.Equal(3, h.ShortSince(Eve.AddDays(-29))); File.WriteAllText(f, "{spoilt"); Assert.Empty(new BreakHistory(f).Since(DateTime.MinValue)); Directory.Delete(Path.GetDirectoryName(f)!, true);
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
