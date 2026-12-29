using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Every subscription fetch leaves a trace (route, time, servers): the owner's log of 2026-11-30 held nothing about a slow load, because only a fetch over 12 s was ever written down.
public class SubscriptionJournalTests
{
    [RealDataFact]
    public async Task Every_fetch_of_a_real_subscription_body_reports_its_route_time_and_server_count()
    {
        var real = RealData.ImportAll().Count(x => x.source == "vless");
        var file = Path.Combine(Path.GetTempPath(), "kvn-subj-" + Guid.NewGuid().ToString("N")[..8] + ".dat");
        var seen = new List<SubscriptionFetched>(); using var srv = new RealBodyServer(RealData.Body("vless")) { Etag = "\"v1\"" };
        var lib = new Library(new StateStore(file), new SubscriptionService()); lib.Fetched += seen.Add;
        var sub = await lib.AddSubscriptionAsync("real", srv.Url);
        Assert.Single(seen); Assert.Equal("direct", seen[0].Route); Assert.True(seen[0].Elapsed > TimeSpan.Zero); Assert.Equal(real, seen[0].Nodes); Assert.False(seen[0].NotModified); Assert.Equal("real", seen[0].Name);
        await lib.UpdateSubscriptionAsync(sub.Id);   // the server knows the validator now: «not modified» is reported too, with its time
        Assert.Equal(2, seen.Count); Assert.True(seen[1].NotModified); Assert.Equal("direct", seen[1].Route); Assert.True(seen[1].Elapsed > TimeSpan.Zero);
    }

    /// Several subscriptions asked at once (the «Обновить все» button) all answer, and none of them waits for another: here a server answers only when the other one has been asked too, so asked one after another neither ends.
    /// No clock: the seconds of it were those of the loaded build host (gate of 1.0.32, 2026-12-28).
    [RealDataFact]
    public async Task Subscriptions_asked_together_do_not_wait_for_each_other()
    {
        var file = Path.Combine(Path.GetTempPath(), "kvn-subp-" + Guid.NewGuid().ToString("N")[..8] + ".dat"); var lib = new Library(new StateStore(file), new SubscriptionService()); var ids = new List<string>();
        var servers = new List<RealBodyServer>(); try
        {
            foreach (var source in new[] { "vless", "hysteria2" }) { var s = new RealBodyServer(RealData.Body(source)) ; servers.Add(s); ids.Add((await lib.AddSubscriptionAsync(source, s.Url)).Id); }
            var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int asked = 0;
            foreach (var s in servers) s.Asked = () => { if (Interlocked.Increment(ref asked) == servers.Count) both.TrySetResult(); return both.Task; };
            var all = Task.WhenAll(ids.Select(id => lib.UpdateSubscriptionAsync(id, force: true)));
            try { Assert.True(await Task.WhenAny(both.Task, Task.Delay(TimeSpan.FromSeconds(60))) == both.Task, $"{asked} of {servers.Count} subscriptions were asked: the next one waits for an answer to the one before"); } finally { both.TrySetResult(); }
            await all;
        }
        finally { foreach (var s in servers) s.Dispose(); }
    }
}

/// The server table: the name column fits the real names (not the longest single one), and the core column is hidden for everyone, also for a state saved by an older build.
public class ServerColumnsFitTests
{
    [RealDataFact]
    public void The_name_column_fits_the_real_names_between_the_floor_and_the_cap()
    {
        var names = RealData.ImportAll().Select(x => x.node.Name).ToList(); Assert.NotEmpty(names);
        var w = Kvn.Core.ServerColumns.FitWidth(names.Select(x => x.Length).ToList());
        Assert.InRange(w, Kvn.Core.ServerColumns.NameFloor, Kvn.Core.ServerColumns.NameCap);
        var longest = names.Max(x => x.Length); var typical = names.OrderBy(x => x.Length).ElementAt((int)(names.Count * 0.9) - 1).Length;
        Assert.True(w <= Math.Ceiling(typical * Kvn.Core.ServerColumns.PxPerChar + Kvn.Core.ServerColumns.NameExtra) || w == Kvn.Core.ServerColumns.NameFloor, "the width follows the typical name, not an extreme one");
        // one absurd name among the real ones does not widen the column for everybody
        var withOutlier = names.Select(x => x.Length).Append(400).ToList(); Assert.Equal(w, Kvn.Core.ServerColumns.FitWidth(withOutlier), 0);
        Assert.True(longest > 0);
    }

    /// Owner 2026-12-01: "fix the empty space on the right side of the table, make the table always smartly adjust to the window size". Checked on the real list.
    [RealDataFact]
    public void Columns_size_themselves_from_the_real_list_and_the_name_and_address_share_the_rest_until_a_column_is_dragged()
    {
        var items = RealData.ImportAll().Select((x, i) => Kvn.Core.ServerMapper.From(new Kvn.Services.StoredServer { Id = "t" + i, Name = x.node.Name, ProviderName = x.node.Name, Scheme = x.node.Scheme, Server = x.node.Server, Port = x.node.Port, Link = x.node.Link, OutboundJson = x.node.Outbound.ToJsonString() }, "", i)).ToList();
        Assert.True(items.Count > 5); var cols = new Kvn.Core.ServerColumns(); cols.FitAll(items);
        int longestProto = items.Max(i => i.Proto.Length); Assert.True(cols.Proto.Preferred >= longestProto * 7.0, $"the protocol column ({cols.Proto.Preferred}) must hold the longest label of {longestProto} characters");
        foreach (var data in new[] { cols.Proto, cols.Ping, cols.ToServer, cols.Speed, cols.Stability }) { var size = Kvn.Core.ServerColumns.SizeOf(data); Assert.True(size.Star, data.Key + " shrinks with a narrow window"); Assert.Equal(size.Value, size.Max, 6); Assert.True(size.Min <= size.Max, data.Key + ": the cap is its content, it never grows past it"); Assert.False(double.IsPositiveInfinity(size.Max)); }
        Assert.False(Kvn.Core.ServerColumns.SizeOf(cols.Country).Star);
        foreach (var flex in new[] { cols.Name, cols.Address }) { var size = Kvn.Core.ServerColumns.SizeOf(flex); Assert.True(size.Star, flex.Key + " takes the free width"); Assert.True(double.IsPositiveInfinity(size.Max), flex.Key + " has no cap: the free width of the window goes to it"); Assert.Equal(flex.MinWidth, size.Min); }
        Assert.True(cols.Address.Preferred > cols.Address.MinWidth, "a long address column wants room but can be squeezed: it must never push the columns after it out of the window");
        // the table fits: at the narrowest window the app supports the hard minimums of the default columns all fit, at a wide one the caps leave room for the text columns
        double minimums = cols.All.Where(c => c.Visible).Sum(c => Kvn.Core.ServerColumns.SizeOf(c).Min);
        Assert.True(minimums < 800, $"the default table needs {minimums} px at the very least: it must fit a 1000 px window with the menu open");
        // the width only grows while the list lives: a later, shorter list does not make the table jump back
        double before = cols.Proto.FitMin; cols.FitAll(items.Take(1).ToList()); Assert.True(cols.Proto.FitMin >= before);
        // a dragged column keeps the person's width as a weight, and it is remembered; the reset gives it back to the content
        cols.Proto.Width = 200; cols.Proto.Manual = true; var s2 = Kvn.Core.ServerColumns.SizeOf(cols.Proto); Assert.True(s2.Star); Assert.Equal(200, s2.Value); Assert.True(double.IsPositiveInfinity(s2.Max));
        var again = new Kvn.Core.ServerColumns(); again.Load(cols.Save()); Assert.True(again.Proto.Manual); Assert.Equal(200, again.Proto.Width); Assert.False(again.Speed.Manual);
        cols.Reset(); Assert.False(double.IsPositiveInfinity(Kvn.Core.ServerColumns.SizeOf(cols.Proto).Max));
    }

    [RealDataFact]
    public void A_saved_state_without_a_version_that_shows_the_core_is_loaded_with_the_core_hidden_but_a_new_choice_stays()
    {
        var old = new Kvn.Core.ServerColumns(); old.Core.Width = 120; old.Core.Visible = true;
        var legacyJson = System.Text.Json.JsonSerializer.Serialize(old.All.ToDictionary(c => c.Key, c => new { w = c.Width, v = c.Visible }));   // what a build before the version saved
        var loaded = new Kvn.Core.ServerColumns(); loaded.Load(legacyJson); Assert.False(loaded.Core.Visible);
        loaded.Core.Visible = true; var again = new Kvn.Core.ServerColumns(); again.Load(loaded.Save()); Assert.True(again.Core.Visible, "a core column the person adds now is kept");
    }
}
