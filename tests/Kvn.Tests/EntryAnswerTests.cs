using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// When the entry of a VLESS line sent its first byte (core patch entry-answer): the server side cannot tell «the attempt never reached the entry» from «it reached it and vanished» without it (reports, 2026-12-31).
[Collection("RealCores")]
public class EntryAnswerTests
{
    static async Task<(EntryHeard? Before, EntryHeard? After, string? Error)> Ask(string? silentAt)
    {
        var real = RealData.ImportAll().First(x => x.source == "vless").node; var link = real.Link ?? "";
        if (silentAt is not null) link = System.Text.RegularExpressions.Regex.Replace(link, @"@[^/?#]+:\d+", "@" + silentAt);
        var node = PlanNode.From(Kvn.Import.LinkParser.ParseSingle(link), "real-entry"); var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-entry-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await session.StartAsync(plan, cts.Token); var before = await session.AskEntryAsync(); string? error = null;
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(silentAt is null ? 25 : 6) };
            try { await http.GetStringAsync("http://example.com/", cts.Token); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { error = e.GetType().Name; }
            return (before, await session.AskEntryAsync(), error);
        }
        finally { await session.StopAsync(); try { Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    [RealCoreFact]
    public async Task A_real_VLESS_entry_tells_when_it_first_answered()
    {
        var (before, after, error) = await Ask(null); Assert.Null(error); Assert.NotNull(before); Assert.Null(before!.AnswerMs);   // nothing was asked yet
        Assert.NotNull(after); var answer = Assert.IsType<long>(after!.AnswerMs); Assert.InRange(answer, 1, after.SinceMs);
        // the steps of the first connection (core patch entry-steps): TCP, the hello, the answer, the end of the hello, in this order
        var steps = Kvn.Services.Reports.EntrySteps.OfCore(after.Steps, Kvn.Services.Reports.EntrySteps.KindOf(after.Hello ?? "")); Assert.True(steps.Dials is >= 1 and <= 3, after.Steps); // one connection and at most the spare sockets of a silent connect; six were the questions for its address (2027-01-01)
        Assert.Equal(false, steps.Reused); Assert.InRange(steps.HelloBytes ?? 0, 500, 4000); Assert.NotEqual("", steps.HelloKind);
        Assert.True(steps.TcpOpenMs <= steps.TlsFirstMs && steps.TlsFirstMs <= steps.TlsDoneMs && Math.Abs(steps.TlsFirstMs!.Value - answer) < 50, after.Steps);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"vless entry: first byte after {answer} ms, the page after {after.SinceMs} ms, steps {after.Steps} {steps.HelloKind}{Environment.NewLine}");
    }

    /// The same real key, led to a host that takes the connection and says nothing: measured, and nothing came.
    [RealCoreFact]
    public async Task An_entry_that_takes_the_connection_and_is_silent_has_no_answer()
    {
        var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start(); int taken = 0; var held = new List<TcpClient>();
        _ = Task.Run(async () => { try { while (true) { var c = await silent.AcceptTcpClientAsync(); lock (held) held.Add(c); Interlocked.Increment(ref taken); } } catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { } });
        try
        {
            var (_, after, error) = await Ask($"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}"); Assert.NotNull(error); Assert.True(Volatile.Read(ref taken) > 0, "nothing reached the silent host");
            Assert.NotNull(after); Assert.Null(after!.AnswerMs); var steps = Kvn.Services.Reports.EntrySteps.OfCore(after.Steps, "chrome"); Assert.NotNull(steps.TcpOpenMs); Assert.NotNull(steps.HelloBytes); Assert.Null(steps.TlsFirstMs); Assert.Null(steps.TlsDoneMs);
        }
        finally { silent.Stop(); lock (held) held.ForEach(c => c.Dispose()); }
    }
}
