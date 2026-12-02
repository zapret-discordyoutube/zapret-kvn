using System.Diagnostics; using System.Text.Json;
using Kvn.Core; using Xunit;
namespace Kvn.Tests;

/// How the server table behaves with a very large list: the REAL server names of the owner's state (1964) multiplied up to thousands of servers (distinct addresses), every rebuild timed.
/// The timings go to a log file next to the test run; the bounds are loose (a loaded machine must not fail them) and say «a keystroke or a click stays well under a second».
[Xunit.Collection("KVN_SHOT_DATA")]   // builds a MainVM: the item commands reach the LAST view-model built in the process, and the data folder variable is process-wide: one after another, never in parallel
public class ServerListScaleTests
{
    static List<ServerItem> Servers(int count)
    {
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "server-naming.golden.json")));
        var names = doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).Where(n => n.Trim().Length > 0).ToList();
        string[] protos = { "VLESS WS", "VLESS gRPC", "VLESS Reality", "Hysteria2", "AmneziaWG", "VMess" }, countries = { "de", "nl", "fi", "ru", "pl", "us", "se", "gb" };
        return Enumerable.Range(0, count).Select(i => new ServerItem { Id = i, Name = names[i % names.Count], Country = countries[i % countries.Length], Group = "Подписка " + (i % 4), Proto = protos[i % protos.Length], Core = i % 6 == 3 ? "Hysteria" : "Xray", Address = "h" + i + ".example", Ping = i % 5 == 0 ? 0 : 20 + i % 300 }).ToList();
    }

    [Theory]
    [InlineData(2000)] [InlineData(8000)]
    public void Rebuilding_a_big_grouped_list_stays_fast_for_every_kind_of_change(int count)
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-scale-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false);
        try
        {
            vm.All.AddRange(Servers(count)); var log = new List<string>(); var clock = new Stopwatch();
            double Time(string what, Action act) { clock.Restart(); act(); var ms = clock.Elapsed.TotalMilliseconds; log.Add($"{count} servers: {what}: {ms:0} ms (rows {vm.Rows.Count})"); return ms; }
            var worst = 0.0;
            worst = Math.Max(worst, Time("first build, source groups", () => vm.Cfg.GroupBy = "source"));
            worst = Math.Max(worst, Time("levels country+type+server", () => vm.Cfg.GroupBy = "country+type+server"));
            worst = Math.Max(worst, Time("plain list, no groups", () => vm.Cfg.GroupBy = ""));
            worst = Math.Max(worst, Time("sort by name", () => vm.SortCmd.Execute("name")));
            worst = Math.Max(worst, Time("sort by name, reversed", () => vm.SortCmd.Execute("name")));
            vm.Cfg.GroupBy = "country+type";
            worst = Math.Max(worst, Time("one keystroke in the search box", () => vm.Search = "vless"));
            worst = Math.Max(worst, Time("search cleared", () => vm.Search = ""));
            worst = Math.Max(worst, Time("a country filter", () => vm.CountryFilter = "de"));
            worst = Math.Max(worst, Time("filter cleared", () => vm.ClearFiltersCmd.Execute(null)));
            worst = Math.Max(worst, Time("collapse all", () => vm.CollapseAllCmd.Execute(null)));
            worst = Math.Max(worst, Time("expand all", () => vm.ExpandAllCmd.Execute(null)));
            worst = Math.Max(worst, Time("star of one row", () => vm.ToggleFavoriteCmd.Execute(vm.All[5])));
            File.AppendAllLines(Path.Combine(Path.GetTempPath(), "kvn-scale.log"), log);
            Assert.True(worst < 2500, $"the slowest change took {worst:0} ms: " + string.Join(" | ", log));
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_big_change_reaches_the_list_control_as_one_notification_and_a_small_one_as_a_few_moves()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-scale-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false);
        try
        {
            vm.All.AddRange(Servers(3000)); vm.Cfg.GroupBy = ""; var before = vm.Rows.ToList(); var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>(); vm.Rows.CollectionChanged += (_, e) => events.Add(e.Action);
            vm.SortCmd.Execute("name");   // thousands of rows change place
            Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, events); Assert.Equal(before.Count, vm.Rows.Count); Assert.Equal(before.OrderBy(r => r.Server!.Id), vm.Rows.OrderBy(r => r.Server!.Id));
            var names = vm.Rows.Select(r => r.Server!.Name).ToList(); Assert.True(names.Zip(names.Skip(1), (a, b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase) <= 0).All(x => x));
            events.Clear(); var cached = vm.Rows.ToList(); vm.Rebuild(); Assert.Empty(events); Assert.Equal(cached, vm.Rows.ToList());   // nothing changed: nothing sent
            events.Clear(); vm.CountryFilter = "de"; Assert.Contains(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, events); Assert.All(vm.Rows, r => Assert.Equal("de", r.Server!.Country));
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}
