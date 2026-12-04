using System.Text.Json;
using Kvn.Services; using Kvn.Services.Servers;
using Xunit;
namespace Kvn.Tests;

/// Grouping, filtering and sorting on the REAL server names of the owner's state (1964 nodes: the fixture of the Python repository, copied into the golden file): facts are read with the real name parser.
public class ServerGroupingTests
{
    static List<ServerFacts> Real()
    {
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "server-naming.golden.json")));
        var i = 0;
        return doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).Where(n => n.Trim().Length > 0).Select(n =>
        {
            var p = ServerNaming.Parse(n); i++;
            return new ServerFacts(n, i % 3 == 0 ? "Подписка A" : "Подписка B", Kvn.Core.ServerMapper.Country(n)   /* the code the app itself reads from the flag («de», «—» for none), not the emoji */, n.Contains("gRPC") ? "VLESS gRPC" : n.Contains("Hysteria", StringComparison.OrdinalIgnoreCase) ? "Hysteria2" : n.StartsWith("awg") ? "AmneziaWG" : "VLESS", n.Contains("Hysteria", StringComparison.OrdinalIgnoreCase) ? "Hysteria" : "Xray", p.Key, "h" + i, i % 7 == 0, i % 5 == 0 ? 0 : i % 11 == 0 ? 9999 : 20 + i % 300, i % 4 == 0 ? 0 : i % 9);
        }).ToList();
    }

    static int Leaves(GroupNode<ServerFacts> n) => n.Items.Count + n.Children.Sum(Leaves);
    static IEnumerable<GroupNode<ServerFacts>> All(GroupNode<ServerFacts> n) => n.Children.Concat(n.Children.SelectMany(All));

    [Theory]
    [InlineData("")] [InlineData("country")] [InlineData("source+country+type")] [InlineData("country+server+type")] [InlineData("type+core+source+country")]
    public void Every_server_is_in_exactly_one_group_whatever_levels_the_user_picks_and_counts_add_up(string mode)
    {
        var items = Real(); var levels = GroupLevels.Parse(mode);
        foreach (var smart in new[] { false, true })
        {
            var root = ServerGrouping.Build(items, levels, smart, (f, l) => f.Value(l));
            Assert.Equal(items.Count, Leaves(root));
            foreach (var g in All(root)) Assert.Equal(Leaves(g), g.Count);
            var rows = ServerGrouping.Flatten(root, new HashSet<string>()).Where(r => r.Item is not null).Select(r => r.Item).ToList(); Assert.Equal(items.Count, rows.Count); Assert.Equal(items.Count, rows.Distinct().Count());
        }
    }

    [Fact]
    public void Smart_skips_a_level_with_one_value_and_the_plain_mode_keeps_every_level()
    {
        var items = Real().Where(f => f.Protocol == "VLESS").ToList(); var levels = GroupLevels.Parse("country+type");   // the protocol is the same everywhere inside this list
        var smart = ServerGrouping.Build(items, levels, true, (f, l) => f.Value(l)); var plain = ServerGrouping.Build(items, levels, false, (f, l) => f.Value(l));
        Assert.All(All(smart), g => Assert.Equal(GroupLevel.Country, g.Level));   // no «VLESS · n» row under a country
        Assert.Contains(All(plain), g => g.Level == GroupLevel.Protocol);
        Assert.Equal(Leaves(smart), Leaves(plain));
    }

    [Fact]
    public void A_collapsed_group_hides_its_servers_and_the_order_of_the_given_list_is_kept_inside_groups()
    {
        var items = Real(); var levels = GroupLevels.Parse("country"); var root = ServerGrouping.Build(items, levels, true, (f, l) => f.Value(l));
        var first = root.Children[0]; var rows = ServerGrouping.Flatten(root, new HashSet<string> { first.Path }).ToList();
        Assert.DoesNotContain(rows, r => r.Item is not null && first.Items.Contains(r.Item)); Assert.Contains(rows, r => r.Header == first);
        Assert.Equal(first.Items.OrderBy(items.IndexOf).ToList(), first.Items);
    }

    [Fact]
    public void Filters_combine_and_sort_is_stable_with_several_keys()
    {
        var items = Real();
        var f = new ServerFilter(Text: "vless", Country: items.First(x => x.Country != "—").Country, Status: "alive"); var hit = items.Where(f.Matches).ToList();
        Assert.NotEmpty(hit); Assert.All(hit, x => { Assert.Equal(f.Country, x.Country); Assert.True(x.Ping is > 0 and < 9999); });
        Assert.Equal(items.Count, items.Count(new ServerFilter().Matches)); Assert.Equal(items.Count(x => x.Favorite), items.Count(new ServerFilter(FavoritesOnly: true).Matches));
        var keys = SortKey.Parse("country,ping-"); Assert.Equal("country,ping-", SortKey.Join(keys));
        var sorted = ServerSort.Sort(items, x => x, keys).ToList(); Assert.Equal(items.Count, sorted.Count);
        // by the country NAME the person reads, the servers without a country at the end (owner 2026-12-04: the order of the codes behind the flags matched nothing on the screen)
        var known = sorted.TakeWhile(x => ServerSort.KnownCountry(x.Country)).ToList(); Assert.All(sorted.Skip(known.Count), x => Assert.False(ServerSort.KnownCountry(x.Country)));
        Assert.Contains(sorted, x => !ServerSort.KnownCountry(x.Country));
        for (int i = 1; i < known.Count; i++) Assert.True(string.Compare(CountryNames.Title(known[i - 1].Country), CountryNames.Title(known[i].Country), StringComparison.CurrentCultureIgnoreCase) <= 0, $"{known[i - 1].Country} before {known[i].Country}");
        var down = ServerSort.Sort(items, x => x, SortKey.Parse("country-")).ToList(); Assert.False(ServerSort.KnownCountry(down[^1].Country), "last: " + down[^1].Country); Assert.True(ServerSort.KnownCountry(down[0].Country), "first: " + down[0].Country + " / " + string.Join(",", down.Take(5).Select(x => x.Country)));
        var byPing = ServerSort.Sort(items, x => x, SortKey.Parse("ping")).ToList();
        Assert.True(byPing.TakeWhile(x => x.Ping is > 0 and < 9999).Zip(byPing.Skip(1), (a, b) => b.Ping <= 0 || b.Ping >= 9999 || a.Ping <= b.Ping).All(b => b));   // measured first, ascending
        Assert.Equal(GroupLevels.Join(GroupLevels.Parse("country+country+bogus+type")), "country+type");
    }

    [Fact]
    public void A_header_click_sorts_by_that_column_alone_and_ctrl_adds_a_key()
    {
        // the owner's screenshot 2026-12-04: country ▲ first, a hidden second key, name ▼ third from an earlier click: inside each country the servers ran backwards
        var stale = SortKey.Parse("country,ping,name-");
        Assert.Equal("name", SortKey.Join(SortKey.Click(stale, "name", false)));            // a plain click: that column alone, ascending
        Assert.Equal("country-", SortKey.Join(SortKey.Click(stale, "country", false)));     // the first key clicked again: turned around, the rest dropped
        Assert.Equal("country,ping,name", SortKey.Join(SortKey.Click(stale, "name", true)));  // Ctrl: turned around in its place
        Assert.Equal("country,ping,name-,protocol", SortKey.Join(SortKey.Click(stale, "protocol", true)));   // Ctrl: a new key goes last
        Assert.Equal("country,ping,name-", SortKey.Join(SortKey.Click(stale, "bogus", false)));
        // on the real names: after a click on «country» the servers inside a country are in the name order again
        var items = Real(); var sorted = ServerSort.Sort(items, x => x, SortKey.Click(stale, "country", false)).ToList();
        foreach (var g in sorted.GroupBy(x => x.Country)) { var names = g.Select(x => x.Name).ToList(); Assert.Equal(names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList(), names); }
    }
}
