using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kvn.Masking;
using static Kvn.Masking.Tester;
namespace Kvn.Services;

/// One "Подбор" transfer through the running tunnel (port of `network/masking_transfer.py`). Reads `Tester.TransferBytes` of the same neutral file the speed check uses, on a fresh connection, with a browser
/// User-Agent. A sampler records the byte count every `SampleMs` while the read runs, so a blocked read shows up as a stall at its offset; `Tester.Judge` decides what it means. The inner stream is measured:
/// the per-connection freeze of the tunnel's outer connection stops it a few percent of bytes earlier (tunnel overhead).
public static class MaskingTransfer
{
    public const string DefaultUrl = "https://fra.download.datapacket.com/100mb.bin";
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    public const int SampleMs = 500, MaxTransferMs = 40_000, Chunk = 16 * 1024;
    /// Longer than `Tester.StallMs`: a read that gives up earlier could not show the freeze.
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(12);

    /// Samples and the end of one transfer; the reader and the sampler share it.
    public sealed class Recorder(Stopwatch clock)
    {
        readonly object _lock = new(); long _bytes; readonly List<(int AtMs, long Bytes)> _samples = new();
        public End? Ended { get; private set; } public int? FirstByteMs { get; private set; }
        public int ElapsedMs => (int)clock.ElapsedMilliseconds;
        public void Sample() { lock (_lock) _samples.Add((ElapsedMs, _bytes)); }
        public void Add(int count) { if (count > 0 && FirstByteMs is null) FirstByteMs = ElapsedMs; lock (_lock) _bytes += count; }
        public long Bytes { get { lock (_lock) return _bytes; } }
        public void Finish(End end) { Ended ??= end; }
        public Transfer ToTransfer() { Sample(); lock (_lock) return new Transfer(_samples.ToArray(), Ended ?? End.Error, TransferBytes); }
    }

    /// A read timeout is the stall itself; a reset or an early close is FIN/RST (inconclusive).
    public static End EndOf(Exception e) => e switch
    {
        TimeoutException or OperationCanceledException => End.Timeout,
        SocketException { SocketErrorCode: SocketError.TimedOut } => End.Timeout,
        SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown } => End.Reset,
        IOException { InnerException: { } inner } => EndOf(inner),
        HttpRequestException { InnerException: { } inner } => EndOf(inner),
        _ => End.Error,
    };

    /// `httpPort`: the local HTTP inbound of the proxy session; null in TUN mode (the ordinary path is the tunnel).
    public static async Task<(Transfer Transfer, int? FirstByteMs)> RunAsync(int? httpPort, string url, CancellationToken ct = default)
    {
        var recorder = new Recorder(Stopwatch.StartNew()); using var done = new CancellationTokenSource();
        var sampler = Task.Run(async () => { try { while (true) { await Task.Delay(SampleMs, done.Token); recorder.Sample(); } } catch (OperationCanceledException) { } });
        try
        {
            using var handler = new SocketsHttpHandler { UseProxy = httpPort is not null, Proxy = httpPort is { } p ? new WebProxy($"http://127.0.0.1:{p}") : null, ConnectTimeout = ReadTimeout, PooledConnectionLifetime = TimeSpan.Zero };
            using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent); request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity"); request.Headers.ConnectionClose = true; request.Headers.TryAddWithoutValidation("Range", $"bytes=0-{TransferBytes - 1}");
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct); opening.CancelAfter(ReadTimeout);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, opening.Token);
            if ((int)response.StatusCode is not (200 or 206)) recorder.Finish(End.Error);
            await using var stream = await response.Content.ReadAsStreamAsync(ct); var buffer = new byte[Chunk];
            while (recorder.Ended is null)
            {
                if (ct.IsCancellationRequested) { recorder.Finish(End.Error); break; }
                if (recorder.ElapsedMs >= MaxTransferMs) { recorder.Finish(End.Timeout); break; }
                int wanted = (int)Math.Min(Chunk, TransferBytes - recorder.Bytes);
                using var read = CancellationTokenSource.CreateLinkedTokenSource(ct); read.CancelAfter(ReadTimeout);
                int got = await stream.ReadAsync(buffer.AsMemory(0, wanted), read.Token);
                if (got == 0) { recorder.Finish(End.Reset); break; }
                recorder.Add(got);
                if (recorder.Bytes >= TransferBytes) recorder.Finish(End.Completed);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { recorder.Finish(ct.IsCancellationRequested ? End.Error : EndOf(e)); }   // network errors of every kind end the transfer, never the app
        finally { done.Cancel(); await sampler; }
        return (recorder.ToTransfer(), recorder.FirstByteMs);
    }
}
