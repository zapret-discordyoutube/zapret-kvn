using Kvn.Services; using Kvn.Services.Servers;
using Xunit;
namespace Kvn.Tests;

/// Sorting the servers by speed (user request 2026-12-13, the «Скорость» header is now a sort button like «Пинг»). The speeds are the owner's REAL last good
/// speed checks from his measurements.json (2026-12-13, 102 servers: three measured 8.86, 46.8 and 2.17 MB/s, the rest never measured), reduced on his PC
/// to the numbers only (no names, no addresses).
public class SpeedSortTests
{
    static readonly double[] Real = new double[] { 8.86, 0, 46.8, 2.17 }.Concat(Enumerable.Repeat(0.0, 98)).ToArray();
    static List<ServerFacts> Facts() => Real.Select((v, i) => new ServerFacts($"s{i + 1:000}", "", "", "VLESS", "Xray", "", "", false, 0, v)).ToList();

    [Fact]
    public void One_click_on_speed_puts_the_fastest_first_and_the_never_measured_last()
    {
        var keys = SortKey.Parse(SortKey.Join(SortKey.Click(SortKey.Parse(""), "speed", false)));
        var sorted = ServerSort.Sort(Facts(), f => f, keys).ToList();
        Assert.Equal(new[] { 46.8, 8.86, 2.17 }, sorted.Take(3).Select(f => f.Speed));
        Assert.All(sorted.Skip(3), f => Assert.Equal(0, f.Speed));
    }

    [Fact]
    public void A_second_click_turns_it_around_and_the_never_measured_still_wait_at_the_end()
    {
        var once = SortKey.Click(SortKey.Parse(""), "speed", false); var twice = SortKey.Click(once, "speed", false);
        var sorted = ServerSort.Sort(Facts(), f => f, twice).ToList();
        Assert.Equal(new[] { 2.17, 8.86, 46.8 }, sorted.Take(3).Select(f => f.Speed));
        Assert.All(sorted.Skip(3), f => Assert.Equal(0, f.Speed));
    }
}
