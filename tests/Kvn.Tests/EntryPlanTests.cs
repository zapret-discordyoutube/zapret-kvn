using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// What a row shows is what a connect takes. The same cases as Android `EntryPlanTest`.
public class EntryPlanTests
{
    static readonly FoldServer Serln = ServerFold.Of(new[] { "Tiraven", "Rumax", "Vdihon", "Tihonest" }.SelectMany(e => new[] { new FoldLine(e, $"🇳🇱 Serln · {e}", "ours", $"n1.{e.ToLowerInvariant()}.lines.example", "gRPC", true), new FoldLine(e + " · 2", $"🇳🇱 Serln · {e} · 2", "ours", $"n1.{e.ToLowerInvariant()}.lines.example", "WebSocket", true) }).ToList())[0];
    static EntryLine Plain(FoldLine l) => new(l.Id, l.Host.Split('.')[1], 100);

    [Fact]
    public void The_draw_is_made_once_and_the_row_does_not_jump()
    {
        for (int seed = 0; seed < 10; seed++) { var plan = new EntryPlan(new EntryPicks(), new Random(seed)); var first = plan.LineOf(Serln, "", "", Plain); for (int i = 0; i < 20; i++) Assert.Equal(first, plan.LineOf(Serln, "", "", Plain)); }
        Assert.True(Enumerable.Range(0, 40).Select(seed => new EntryPlan(new EntryPicks(), new Random(seed)).LineOf(Serln, "", "", Plain).Id).Distinct().Count() >= 5, "people would gather on one line");
    }

    [Fact]
    public void A_reason_against_the_line_or_a_failed_connect_draws_anew()
    {
        var plan = new EntryPlan(new EntryPicks(), new Random(4)); var first = plan.LineOf(Serln, "", "", Plain); var next = plan.LineOf(Serln, "", "", l => l.Id == first.Id ? Plain(l) with { Refused = true } : Plain(l)); Assert.NotEqual(first.Id, next.Id);
        Assert.Equal(next, plan.LineOf(Serln, "", "", Plain));   // the first line is well again: no reason to go back
        plan.Failed(Serln); var seen = new HashSet<string>(); for (int i = 0; i < 30; i++) { seen.Add(plan.LineOf(Serln, "", "", Plain).Id); plan.Failed(Serln); } Assert.True(seen.Count > 2);
    }

    [Fact]
    public void The_connected_line_and_a_pick_by_hand_stand_before_any_draw()
    {
        var picks = new EntryPicks(); var plan = new EntryPlan(picks, new Random(4)); Assert.Equal("Rumax · 2", plan.LineOf(Serln, "", "Rumax · 2", Plain).Id); Assert.Equal("Vdihon", plan.LineOf(Serln, "Vdihon", "", Plain).Id);   // the line chosen before the lists were folded
        picks.Pick(Serln, new("tihonest", "WebSocket")); Assert.Equal("Tihonest · 2", plan.LineOf(Serln, "Vdihon", "", l => Plain(l) with { Weight = 0, Refused = true }).Id);   // the person's pick holds whatever speaks against it
        picks.Pick(Serln, EntryPick.Automatic); picks.Worked(Serln, "Tiraven"); Assert.Equal("Tiraven", new EntryPlan(picks, new Random(9)).LineOf(Serln, "Vdihon", "", Plain).Id);
    }
}
