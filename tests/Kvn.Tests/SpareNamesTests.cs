using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Kvn.Services; using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// A subscription whose name is blocked goes on under its other names (owner 2026-12-29). One stand-in on loopback answers for every living name with the recorded body of the real subscription; a blocked name breaks the connection or keeps silent, as the
/// filters of a provider do. The same cases as Android `SpareNamesTest`.
public class SpareNamesTests
{
    const string Path = "/vless/v1/AbCdEfGhIjKlMnOpQrStUv/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"; const string Own = "https://one.example" + Path; static string On(string name) => $"https://{name}.example{Path}";

    sealed class Names : IDisposable
    {
        readonly TcpListener _living = new(IPAddress.Loopback, 0), _mute = new(IPAddress.Loopback, 0); readonly X509Certificate2 _cert; readonly CancellationTokenSource _stop = new(); readonly byte[] _body = RealData.Body("vless");
        public readonly HashSet<string> Blocked = new(), Silent = new(); public readonly ConcurrentQueue<string> Asked = new(); public Dictionary<string, string> Headers = new(); public bool Ended; public readonly List<FetchTrouble> Troubles = new(); public readonly Library Lib;
        public Names()
        {
            using var key = RSA.Create(2048); using var made = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)); _cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
            _living.Start(); _mute.Start(); _ = AcceptAsync(); var fetch = new SubscriptionService(); fetch.Http.TestCertificateValidation = (_, _, _, _) => true;
            fetch.Http.TestRoute = host => { Asked.Enqueue(host); lock (Blocked) return Blocked.Contains(host) ? null : (IPEndPoint)(Silent.Contains(host) ? _mute : _living).LocalEndpoint; };
            var d = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kvn-names-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); Lib = new Library(new StateStore(System.IO.Path.Combine(d, "state.dat")), fetch); Lib.FetchTroubled += t => { lock (Troubles) Troubles.Add(t); };
        }
        async Task AcceptAsync() { try { while (true) { var c = await _living.AcceptTcpClientAsync(_stop.Token); _ = Task.Run(async () => { try { using (c) await AnswerAsync(c); } catch (Exception e) when (e is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { } }); } } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { } }
        async Task AnswerAsync(TcpClient client)
        {
            using var tls = new SslStream(client.GetStream()); await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, _stop.Token); using var reader = new StreamReader(tls, Encoding.ASCII, false, 4096, true); var first = await reader.ReadLineAsync(_stop.Token) ?? ""; while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
            bool door = first.Contains("/devices/"); var body = door || Ended ? Array.Empty<byte>() : _body; var status = door ? "503 Later" : Ended ? "403 Forbidden" : "200 OK";
            var text = $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nzapret-vpn-service: 1\r\n" + (Ended ? "X-VPnBot-Outcome: access_lost\r\n" : "") + string.Concat(Headers.Select(h => $"{h.Key}: {h.Value}\r\n")) + "\r\n";
            await tls.WriteAsync(Encoding.ASCII.GetBytes(text).Concat(body).ToArray(), _stop.Token);
        }
        public string[] AskedNow() { var all = Asked.Distinct().ToArray(); Asked.Clear(); return all; }
        public async Task<StoredSubscription> AddAsync() { var s = await Lib.AddSubscriptionAsync("наша", Own); Asked.Clear(); return s; }
        public void Dispose() { _stop.Cancel(); _living.Stop(); _mute.Stop(); _cert.Dispose(); }
    }

    [Fact]
    public void Names_are_bare_living_names_at_most_eight()
    {
        Assert.Equal(new[] { "one.example", "two.example" }, SpareNames.Parse(" One.example ,two.example, two.example")); Assert.Equal(new[] { "xn--80ak6aa92e.example" }, SpareNames.Parse("xn--80ak6aa92e.example, https://bad.example/x, bad.example:8443, 10.0.0.1, bad_name.example, .example, one"));
        Assert.Equal(8, SpareNames.Parse(string.Join(',', Enumerable.Range(1, 12).Select(i => $"n{i}.example")))!.Count); Assert.Null(SpareNames.Parse(null)); Assert.Null(SpareNames.Parse("  "));
        Assert.Equal(new[] { "https://two.example/a%20b/c?t=%2F1" }, SpareNames.Links("https://one.example/a%20b/c?t=%2F1", new[] { "one.example", "two.example" })); Assert.Empty(SpareNames.Links("http://one.example/a", new[] { "two.example" }));
    }

    [RealDataFact]
    public async Task A_blocked_name_is_replaced_by_the_next_living_one_and_the_service_hears_of_it()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "one.example, two.example, three.example" } }; var sub = await n.AddAsync(); await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(new[] { "one.example" }, n.AskedNow());
        n.Blocked.UnionWith(new[] { "one.example", "two.example" }); int servers = n.Lib.State.Servers.Count; Assert.True((await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true)).Success); Assert.Equal(Own, sub.Url); Assert.Equal(servers, n.Lib.State.Servers.Count); Assert.True(sub.Service);
        var t = Assert.Single(n.Troubles); Assert.Equal(("one.example", "helped", "three.example", "reset"), (t.Host, t.Spare, t.SpareHost, t.Direct)); var e = AppErrors.SubscriptionErrorOf(t)!; Assert.Equal("sub:reset", e.Code); Assert.True(AppErrors.IsValid(e));
        var foreign = AppErrors.SubscriptionErrorOf(t with { Ours = false })!; Assert.Equal("", foreign.Subscription!.Host); Assert.True(AppErrors.IsValid(foreign));
        n.Asked.Clear(); await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(new[] { "three.example" }, n.AskedNow()); Assert.Single(n.Troubles);   // the name that answered is asked first now, and one trouble is told once
    }

    [RealDataFact]
    public async Task A_silent_name_costs_the_head_start_and_not_its_whole_timeout()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "one.example, two.example" } }; var sub = await n.AddAsync(); n.Silent.Add("one.example"); var clock = Stopwatch.StartNew(); Assert.True((await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true)).Success);
        Assert.True(clock.Elapsed >= SpareNames.HeadStart, $"{clock.Elapsed}"); lock (n.Troubles) Assert.Empty(n.Troubles);   // it may still answer: told only when it has really ended without one
        for (var until = DateTime.UtcNow.AddSeconds(100); DateTime.UtcNow < until;) { lock (n.Troubles) if (n.Troubles.Count > 0) break; await Task.Delay(100); }
        Assert.Equal("timeout", Assert.Single(n.Troubles).Kind); Assert.Contains("two.example", n.Asked);
    }

    /// 1.0.38 and 1.0.39 told the service of «crashes» SubscriptionUnreachableException and TimeoutException (LinksAsync): the slower name failed after the race was won, and the task that waited for all of them kept that failure to itself.
    [Fact]
    public async Task A_name_that_fails_after_the_race_is_won_leaves_no_forgotten_task()
    {
        var mark = "late " + Guid.NewGuid().ToString("N"); int forgotten = 0; void Heard(object? _, UnobservedTaskExceptionEventArgs e) { if (e.Exception.Flatten().InnerExceptions.Any(x => x.Message == mark)) { Interlocked.Increment(ref forgotten); e.SetObserved(); } }
        TaskScheduler.UnobservedTaskException += Heard;
        try
        {
            await RaceWithALateFailureAsync(mark); for (int i = 0; i < 20; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(50); }
            Assert.Equal(0, Volatile.Read(ref forgotten));
        }
        finally { TaskScheduler.UnobservedTaskException -= Heard; }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static async Task RaceWithALateFailureAsync(string mark)
    {
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var told = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var won = await SpareNames.RaceAsync(new[] { "one", "two" }, async (link, _) => { if (link == "one") { await fail.Task; throw new TimeoutException(mark); } return link; }, _ => false, default, TimeSpan.FromMilliseconds(20), (_, _, e) => told.TrySetResult(e));
        Assert.Equal("two", won.Value); fail.SetResult(); Assert.IsType<TimeoutException>(await told.Task.WaitAsync(TimeSpan.FromSeconds(60)));
    }

    [RealDataFact]
    public async Task The_list_is_the_whole_truth_and_no_header_leaves_it_alone()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "one.example, two.example, three.example" } }; var sub = await n.AddAsync(); Assert.Equal(new[] { On("two"), On("three") }, sub.FallbackUrls);
        n.Headers = new(); await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(2, sub.FallbackUrls.Count);
        n.Headers = new() { [SpareNames.Header] = "one.example, four.example", ["fallback-url"] = On("five") }; await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(new[] { On("four") }, sub.FallbackUrls);
    }

    [RealDataFact]
    public async Task A_move_waits_until_the_new_name_answers_here()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "two.example, one.example", ["new-domain"] = "two.example" } }; n.Blocked.Add("two.example"); var sub = await n.AddAsync(); Assert.Equal(Own, sub.Url); Assert.Equal(new[] { On("two") }, sub.FallbackUrls);
        n.Blocked.Clear(); await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(On("two"), sub.Url); Assert.Equal(new[] { Own }, sub.FallbackUrls); await n.Lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(On("two"), sub.Url);
    }

    [RealDataFact]
    public async Task A_subscription_that_has_ended_says_so_and_still_learns_the_names()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "one.example, two.example" } }; var sub = await n.AddAsync(); n.Ended = true; n.Headers = new() { [SpareNames.Header] = "two.example, three.example", ["new-domain"] = "two.example" };
        await Assert.ThrowsAsync<SubscriptionEndedException>(() => n.Lib.UpdateSubscriptionAsync(sub.Id, force: true)); Assert.NotNull(sub.EndedAt); Assert.Equal(On("two"), sub.Url); Assert.Equal(new[] { On("three") }, sub.FallbackUrls); Assert.Empty(n.Troubles); Assert.DoesNotContain("three.example", n.Asked);
    }

    [RealDataFact]
    public async Task When_no_name_answers_the_failure_is_that_of_the_persons_own_link()
    {
        using var n = new Names { Headers = { [SpareNames.Header] = "one.example, two.example" } }; var sub = await n.AddAsync(); n.Blocked.UnionWith(new[] { "one.example", "two.example" });
        var e = await Assert.ThrowsAsync<SubscriptionUnreachableException>(() => n.Lib.UpdateSubscriptionAsync(sub.Id, force: true)); Assert.Equal("one.example", e.Host); var t = Assert.Single(n.Troubles); Assert.Equal(("one.example", "failed", ""), (t.Host, t.Spare, t.SpareHost));
    }
}
