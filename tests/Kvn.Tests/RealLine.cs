using System.Net;
using System.Net.Http;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The tests that check something ELSE than the connect (a password on a port, UDP, the silent network) must begin on a line that already answers. About one first connection in ten to the test server is silent for 5-7 seconds
/// (2026-12-22, 124 starts with the logs of both cores: sing-box hands the connection on within 0.3 s, then no answer comes; the core of 1.0.4 and the smaller one of 1.0.5 alike), and a test with one single try then fails for the server.
/// What each test asserts is unchanged; the silence is printed, so it does not disappear from the log.
static class RealLine
{
    public static async Task AnswersAsync(ConnectionSession session, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); string last = "";
        for (int i = 1; i <= 6; i++)
        {
            using var client = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.InternalHttpPort}"), UseProxy = true, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(10) };
            try { using var r = await client.GetAsync("https://www.google.com/generate_204", ct); if ((int)r.StatusCode == 204) { if (i > 1) Console.WriteLine($"[real-line] the server answered at try {i}, after {clock.ElapsedMilliseconds} ms; before that: {last}"); return; } last = $"HTTP {(int)r.StatusCode}"; }
            catch (HttpRequestException e) { last = e.HttpRequestError.ToString(); } catch (TaskCanceledException) when (!ct.IsCancellationRequested) { last = "10 s of silence"; }
            await Task.Delay(1000, ct);
        }
        Assert.Fail($"the test server did not answer 6 times in {clock.Elapsed.TotalSeconds:0} s ({last}): this says nothing about what the test checks");
    }
}
