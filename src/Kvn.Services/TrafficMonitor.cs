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
    /// The same answer as UTF-8 bytes: the reading of every two seconds parses these directly (the text form made a UTF-16 copy and a transcode back on each reading).
    public static async Task<byte[]?> ConnectionsBytesAsync(int clashApiPort, CancellationToken ct = default)
    {
        try { return await Http.GetByteArrayAsync($"http://127.0.0.1:{clashApiPort}/connections", ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return null; }
    }
}

/// Per-program traffic while a tunnel runs: every two seconds the list of connections is read and summed by program (see `ProcessTrafficCollector`). The reading is the only polling of the app against a core:
/// the history needs the bytes of a connection before it closes and disappears, so a sample at the moment the page is opened would miss them.
public static class ProcessTrafficMonitor
{
    // What a poll costs, summed for the minute summary of the journal («что греет процессор»): counts and stopwatch ticks, written by the poll thread, taken by the window.
    static long _polls, _bytes, _connections, _fetch, _parse, _collect, _consumers, _worst; static readonly object Gate = new();
    static void Note(int bytes, int connections, long fetch, long parse, long collect, long consumers)
    { lock (Gate) { _polls++; _bytes += bytes; _connections += connections; _fetch += fetch; _parse += parse; _collect += collect; _consumers += consumers; long total = parse + collect + consumers; if (total > _worst) _worst = total; } }
    /// The polls since the last call: how many, the average size of the answer and the number of connections in it, and the time THIS PROCESS spent per poll on reading the answer, parsing it, summing it up and in the other readers of it (all in ms), plus the worst poll. Null when none.
    public static string? TakeSummary()
    {
        long polls, bytes, conns, fetch, parse, collect, consumers, worst; lock (Gate) { polls = _polls; bytes = _bytes; conns = _connections; fetch = _fetch; parse = _parse; collect = _collect; consumers = _consumers; worst = _worst; _polls = _bytes = _connections = _fetch = _parse = _collect = _consumers = _worst = 0; }
        if (polls == 0) return null; double ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / polls;
        return $"опрос списка соединений ядром: {polls} раз за минуту, ответ в среднем {bytes / polls / 1024} КБ ({conns / polls} соединений); на опрос уходит: получение {ms(fetch):0.#} мс (в основном ожидание), разбор {ms(parse):0.#} мс, сбор по программам {ms(collect):0.#} мс, прочие читатели {ms(consumers):0.#} мс; самый тяжёлый опрос {worst * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0} мс";
    }

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    public const int SaveEvery = 15;   // iterations: every 30 seconds
    /// `onConnections`: the root of the connections list of the same reading, already parsed, for the other readers of it (the dead-cluster tracker of the YouTube slot, the smart switch): one request and ONE parse serve all of them (they must not keep the element past the call).
    public static async Task RunAsync(int clashApiPort, ProcessTrafficCollector collector, Action<List<ProcessTrafficSnapshot>> onStats, Action onSave, CancellationToken ct, Action<JsonElement, double>? onConnections = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); int n = 0; collector.Reset();
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(Interval, ct); } catch (OperationCanceledException) { return; }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var text = await ClashApi.ConnectionsBytesAsync(clashApiPort, ct); if (text is null) continue;
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp(), t2, t3, t4;
            try
            {
                using var doc = JsonDocument.Parse(text); t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                var stats = collector.Collect(doc.RootElement, clock.Elapsed.TotalSeconds); t3 = System.Diagnostics.Stopwatch.GetTimestamp();
                onStats(stats); onConnections?.Invoke(doc.RootElement, clock.Elapsed.TotalSeconds); t4 = System.Diagnostics.Stopwatch.GetTimestamp();
                int conns = doc.RootElement.TryGetProperty("connections", out var cs) && cs.ValueKind == JsonValueKind.Array ? cs.GetArrayLength() : 0;
                Note(text.Length, conns, t1 - t0, t2 - t1, t3 - t2, t4 - t3);
            }
            catch (JsonException) { continue; }
            if (++n % SaveEvery == 0) onSave();
        }
    }
}

