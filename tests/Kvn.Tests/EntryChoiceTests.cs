using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The entry «Автоматически» takes. The server is the one of the real subscription of 2027-01-01: fourteen entries in two ways, six of them narrow. The same cases as Android `EntryChoiceTest`.
public class EntryChoiceTests
{
    static readonly string[] Wide = { "Titinothaha", "Tihonest", "Vdihon", "Vdelisina", "Timentry", "Rumax", "Tiraven", "Rufristal" }, Narrow = { "Becressida", "Bekarina", "Bebenothihi", "Belythe", "Besylvan", "Beastian" };
    static List<EntryLine> Serln(Func<EntryLine, EntryLine>? change = null) => Wide.Select(e => (e, w: 100)).Concat(Narrow.Select(e => (e, w: 10))).SelectMany(x => new[] { new EntryLine(x.e, x.e, x.w), new EntryLine(x.e + " · 2", x.e, x.w) }).Select(l => change?.Invoke(l) ?? l).ToList();

    [Fact]
    public void People_are_spread_by_the_weight()
    {
        var rng = new Random(1); var lines = Serln(); var taken = Enumerable.Range(0, 4000).Select(_ => EntryChoice.Choose(lines, rng: rng)!.Entry).GroupBy(e => e).ToDictionary(g => g.Key, g => g.Count());
        Assert.All(Wide, e => Assert.InRange(taken[e], 380, 560)); Assert.InRange(Narrow.Sum(e => taken.GetValueOrDefault(e)), 180, 400);   // 8 x 100 and 6 x 10: 93 and 7 %
    }

    [Fact]
    public void The_line_that_worked_here_is_kept_while_nothing_speaks_against_it()
    {
        for (int seed = 0; seed < 20; seed++) Assert.Equal("Rumax", EntryChoice.Choose(Serln(), "Rumax", new Random(seed))!.Id);
        foreach (var against in new Func<EntryLine, EntryLine>[] { l => l with { Weight = 0 }, l => l with { Down = true }, l => l with { Refused = true }, l => l with { Restarting = true }, l => l with { Breaks = EntryChoice.ManyBreaks }, l => l with { HandOnly = true } })
            Assert.NotEqual("Rumax", EntryChoice.Choose(Serln(l => l.Id == "Rumax" ? against(l) : l), "Rumax", new Random(3))!.Id);
        Assert.Equal("Rumax", EntryChoice.Choose(Serln(l => l.Id == "Rumax" ? l with { Breaks = EntryChoice.ManyBreaks - 1, LatencyMs = 300 } : l with { LatencyMs = 60 }), "Rumax", new Random(3))!.Id);   // slower is no reason to leave a line that works
    }

    /// A server whose every line has something against it still connects; only a line for the hand is never taken.
    [Fact]
    public void The_softest_wish_is_dropped_first()
    {
        Assert.Equal("Vdihon", EntryChoice.Choose(Serln(l => l.Id == "Vdihon" ? l with { Restarting = true } : l with { Weight = 0 }))!.Id);
        Assert.Equal("Vdihon", EntryChoice.Choose(Serln(l => l.Id == "Vdihon" ? l with { Weight = 0 } : l with { Refused = true }))!.Id);
        Assert.Equal("Vdihon", EntryChoice.Choose(Serln(l => l.Id == "Vdihon" ? l with { Refused = true } : l with { Down = true }))!.Id);
        Assert.NotNull(EntryChoice.Choose(Serln(l => l with { Down = true }))); Assert.Null(EntryChoice.Choose(Serln(l => l with { HandOnly = true }))); Assert.Null(EntryChoice.Choose(Array.Empty<EntryLine>()));
    }

    [Fact]
    public void A_line_far_slower_here_is_not_drawn_and_without_weights_the_quickest_wins()
    {
        for (int seed = 0; seed < 30; seed++) Assert.NotEqual("Tiraven", EntryChoice.Choose(Serln(l => l with { LatencyMs = l.Entry == "Tiraven" ? 400 : 60 }), rng: new Random(seed))!.Entry);
        Assert.Equal("Timentry", EntryChoice.Choose(Serln(l => l with { Weight = null, LatencyMs = l.Id == "Timentry" ? 48 : 70 }))!.Id);
    }

    [Fact]
    public void After_a_dead_line_the_other_entries_of_the_server_come_first()
    {
        var order = EntryChoice.Instead(Serln(l => l.Entry == "Vdihon" ? l with { Refused = true } : l), "Rumax", new Random(5));
        Assert.Equal("Rumax · 2", order[^1].Id); Assert.DoesNotContain(order, l => l.Id == "Rumax" || l.Entry == "Vdihon"); Assert.Equal(28 - 1 - 2, order.Count);
    }
}
