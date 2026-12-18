using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Services.Measurements;
using Xunit;
namespace Kvn.Tests;

/// «Найти рабочий» on the REAL servers of the test person's subscription with the REAL cores: it finds servers that really carry a request, never has more than three checks at once, checks each address once, stops after the wanted number, and a second search within the hour sends nothing.
[Collection("RealCores")]
public class DiscoveryTests
{
    [RealCoreFact]
    public async Task The_search_finds_real_working_servers_quietly_and_a_second_search_within_the_hour_sends_nothing()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-disc-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var lib = new Library(new StateStore(Path.Combine(work, "state.dat")), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        var servers = lib.State.Servers.ToList(); Assert.True(servers.Count >= 10);
        var probe = new LatencyProbe(bundle, Path.Combine(work, "speedtest"), new BootstrapDns()); var book = new MeasurementBook(null);
        int inFlight = 0, maxInFlight = 0, probes = 0; var probed = new List<string>();
        async Task<ProbeResult> Real(StoredServer s, CancellationToken ct)
        {
            int now = Interlocked.Increment(ref inFlight); int seen; do { seen = maxInFlight; } while (now > seen && Interlocked.CompareExchange(ref maxInFlight, now, seen) != seen); Interlocked.Increment(ref probes); lock (probed) probed.Add(s.Id);
            try { return await probe.ProbeNodeAsync(PlanNode.From(s.ToImported(), s.Id), false, ct); } finally { Interlocked.Decrement(ref inFlight); }
        }
        var opts = new DiscoveryOptions(Wanted: 3, Parallel: 3, JitterLowSeconds: 0.05, JitterHighSeconds: 0.15); var progress = new List<DiscoveryProgress>();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var shown = new List<string>();   // every server is handed out the moment it answers: a search stopped half-way still shows them (field report 2026-12-18)
        var found = await Discovery.FindAsync(servers, Real, book, opts, new Progress<DiscoveryProgress>(p => { lock (progress) progress.Add(p); }), cts.Token, onFound: f => { lock (shown) shown.Add(f.Server.Id); });
        Assert.Equal(found.Select(f => f.Server.Id).Order(), shown.Order());
        Assert.True(found.Count >= 3, $"only {found.Count} real servers answered"); Assert.All(found, f => { Assert.True(f.PingMs > 0); Assert.False(f.Reused); Assert.NotNull(book.Last(f.Server.Id, MeasureKind.Ping)); });
        Assert.InRange(maxInFlight, 1, 3); Assert.Equal(probed.Count, probed.Distinct().Count());                       // never more than three at once, nothing checked twice
        Assert.True(probes < servers.Count, $"it checked all {probes} of {servers.Count}: it must stop after enough good ones");   // stopped early
        for (int i = 1; i < found.Count; i++) Assert.True(found[i - 1].Stability.Kind != "bad" || found[i].Stability.Kind == "bad");
        int before = probes; var again = await Discovery.FindAsync(servers, Real, book, opts, null, cts.Token);
        Assert.Equal(before, probes); Assert.True(again.Count >= 3); Assert.All(again, f => Assert.True(f.Reused));         // measured within the hour: nothing is sent
    }

    /// The policy of the hour on the REAL server records of the test person: a failure is trusted for ten minutes only, a good answer for an hour. The probe is scripted (a real network cannot be told when to fail); the servers and the clock are real.
    [RealCoreFact]
    public async Task A_failed_check_is_trusted_for_ten_minutes_and_a_good_one_for_an_hour()
    {
        var work = Path.Combine(Path.GetTempPath(), "kvn-disc-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var lib = new Library(new StateStore(Path.Combine(work, "state.dat")), new SubscriptionService());
        using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("vless", srv.Url);
        var servers = lib.State.Servers.GroupBy(s => s.Server + ":" + s.Port).Select(g => g.First()).Take(6).ToList(); Assert.True(servers.Count >= 4, "the real subscription holds several distinct servers");
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc); var book = new MeasurementBook(null, () => now); bool answering = false; int probes = 0;
        Task<ProbeResult> Scripted(StoredServer s, CancellationToken ct) { Interlocked.Increment(ref probes); return Task.FromResult(answering ? new ProbeResult(ProbeResult.Ok, PingMs: 80) : new ProbeResult(ProbeResult.NoAnswer, Reason: "no answer")); }
        var opts = new DiscoveryOptions(Wanted: 3, Parallel: 3); Task NoDelay(TimeSpan t, CancellationToken c) => Task.CompletedTask; var rng = new Random(7);
        Task<IReadOnlyList<DiscoveryResult>> Search() => Discovery.FindAsync(servers, Scripted, book, opts, null, default, NoDelay, rng);
        Assert.Empty(await Search()); Assert.Equal(servers.Count, probes);                                   // every server failed at 12:00
        now = now.AddMinutes(5); Assert.Empty(await Search()); Assert.Equal(servers.Count, probes);          // 12:05: the failures are still trusted, nothing is sent
        now = now.AddMinutes(6); answering = true; int before = probes; var found = await Search();           // 12:11: failures are older than ten minutes: checked again
        Assert.True(probes > before, "the failed servers must be checked again after ten minutes"); Assert.Equal(3, found.Count); Assert.All(found, f => Assert.False(f.Reused));
        now = now.AddMinutes(30); before = probes; var again = await Search();                                // 12:41: good answers are trusted for an hour
        Assert.Equal(before, probes); Assert.Equal(3, again.Count); Assert.All(again, f => { Assert.True(f.Reused); Assert.Equal(80, f.PingMs); });   // three good answers from the last hour: reused, nothing is sent
    }
}
