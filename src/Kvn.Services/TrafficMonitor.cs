using System.Text.Json;
namespace Kvn.Services;

/// bits per second, as the charts show them (Mbit/s = value / 1e6)
public readonly record struct TrafficSample(DateTime At, double DownBps, double UpBps);

/// The one-second traffic stream of the sing-box clash API (`GET /traffic`: bytes per second, pushed by the core). No polling, and no
/// per-connection subscription (owner rule: that is expensive on a phone and pointless here).
public static class TrafficMonitor
{
    public static async Task RunAsync(int clashApiPort, Action<TrafficSample> onSample, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var reply = await http.GetAsync($"http://127.0.0.1:{clashApiPort}/traffic", HttpCompletionOption.ResponseHeadersRead, ct);
                using var reader = new StreamReader(await reply.Content.ReadAsStreamAsync(ct));
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    if (line.Length == 0) continue;
                    using var doc = JsonDocument.Parse(line);
                    onSample(new TrafficSample(DateTime.Now, doc.RootElement.GetProperty("down").GetDouble() * 8, doc.RootElement.GetProperty("up").GetDouble() * 8));
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException) { }
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { }
        }
    }
}

/// The clash API of the sing-box front, the part that is not a stream: the list of live connections (`GET /connections`). Used for the per-program traffic, polled by the app every two seconds while a tunnel runs.
public static class ClashApi
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(2) };
    /// The raw text of the answer, or null when the core does not answer (it is restarting).
    public static async Task<string?> ConnectionsTextAsync(int clashApiPort, CancellationToken ct = default)
    {
        try { return await Http.GetStringAsync($"http://127.0.0.1:{clashApiPort}/connections", ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return null; }
    }
}

/// Per-program traffic while a tunnel runs: every two seconds the list of connections is read and summed by program (see `ProcessTrafficCollector`). The reading is the only polling of the app against a core:
/// the history needs the bytes of a connection before it closes and disappears, so a sample at the moment the page is opened would miss them.
public static class ProcessTrafficMonitor
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    public const int SaveEvery = 15;   // iterations: every 30 seconds
    /// `onConnections`: the list of connections of the same reading, for the other readers of it (the dead-cluster tracker of the YouTube slot): one request serves all of them.
    public static async Task RunAsync(int clashApiPort, ProcessTrafficCollector collector, Action<List<ProcessTrafficSnapshot>> onStats, Action onSave, CancellationToken ct, Action<string, double>? onConnections = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); int n = 0; collector.Reset();
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(Interval, ct); } catch (OperationCanceledException) { return; }
            var text = await ClashApi.ConnectionsTextAsync(clashApiPort, ct); if (text is null) continue;
            try { using var doc = JsonDocument.Parse(text); onStats(collector.Collect(doc.RootElement, clock.Elapsed.TotalSeconds)); onConnections?.Invoke(text, clock.Elapsed.TotalSeconds); } catch (JsonException) { continue; }
            if (++n % SaveEvery == 0) onSave();
        }
    }
}

