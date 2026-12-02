using System.Net.Sockets;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The trusted name resolution runs against the real DoH resolvers from the test machine's own network, for the real servers' names.
public class BootstrapDnsTests
{
    static string TempCache() { var d = Path.Combine(Path.GetTempPath(), "kvn-dns-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return Path.Combine(d, "bootstrap-dns.json"); }
    static string RealName() => RealData.ImportAll().Select(x => x.node.Server).First(s => !System.Net.IPAddress.TryParse(s, out _));

    [RealDataFact]
    public async Task A_real_server_name_resolves_over_DoH_is_remembered_and_comes_back_from_the_cache_when_every_other_path_is_closed()
    {
        var path = TempCache(); var dns = new BootstrapDns(path); var host = RealName();
        var found = await dns.ResolveAsync(host); Assert.Equal("doh", found.Source); Assert.NotEmpty(found.Addresses);
        Assert.Equal(found.Addresses.OrderBy(a => a), dns.Lookup(host).OrderBy(a => a));                    // remembered on disk
        Assert.Equal(dns.Lookup(host), new BootstrapDns(path).CachedAddresses(host));                       // a new run reads the snapshot
        // DoH closed and the system resolver denying the name (a forged NXDOMAIN): the last trusted address answers, and the forgery is reported once.
        var closed = new BootstrapDns(path, (_, _, _, _) => throw new BootstrapDnsException("closed")) { SystemLookup = (_, _) => throw new SocketException((int)SocketError.HostNotFound) };
        var denied = new List<string>(); closed.SystemDeniedName += denied.Add;
        var fallback = await closed.ResolveAsync(host); Assert.Equal("cache", fallback.Source); Assert.Equal(found.Addresses.OrderBy(a => a), fallback.Addresses.OrderBy(a => a)); Assert.Single(denied);
        await closed.ResolveAsync(host); Assert.Single(denied);
    }

    [Fact]
    public async Task A_name_that_does_not_exist_is_confirmed_by_the_trusted_resolver_and_a_silent_resolver_does_not_hold_the_answer_back()
    {
        var dns = new BootstrapDns(TempCache());
        await Assert.ThrowsAsync<BootstrapNameNotFoundException>(() => dns.ResolveAsync("kvn-no-such-name-0f3a9c.invalid"));
        // The first resolver is a black hole (nothing answers on a private address): the second joins after the hedge and answers.
        var clock = System.Diagnostics.Stopwatch.StartNew(); var found = await dns.ResolveDohAsync("www.gstatic.com", TimeSpan.FromSeconds(4), new[] { "10.255.255.1", "8.8.8.8", "1.1.1.1" });
        Assert.NotEmpty(found); Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"the silent resolver held the answer back for {clock.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void The_wire_format_round_trips_names_with_international_labels()
    {
        var q = BootstrapDns.BuildQuery("Пример.рф.", 1); Assert.Equal(12 + 1 + "xn--e1afmkfd".Length + 1 + "xn--p1ai".Length + 1 + 4, q.Length); Assert.Equal(new byte[] { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, q[..12]);
        Assert.Throws<FormatException>(() => BootstrapDns.ParseResponse(new byte[] { 0, 0, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0, 3 }));
    }
}
