namespace Kvn.Services.Updates;

/// A download that went silent. `HttpClient.Timeout` ends with the reply's headers when the body is read as a stream, so a route that dies in the middle (a VPN server that stopped answering) kept a staging waiting for ever: no retry and no
/// next route (the owner's PC, 2026-12-21: 57 minutes for one update). The limit is on SILENCE, never on the whole file: a slow network that still brings bytes is left alone.
public static class StallGuard
{
    /// No byte for this long is a dead route: an `IOException`, so the caller retries and then tries the next route.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(25);
    public const string Text = "загрузка остановилась: нет данных";

    public static async Task<HttpResponseMessage> SendHeadAsync(HttpClient http, HttpRequestMessage request, TimeSpan limit, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct); quiet.CancelAfter(limit);
        try { return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, quiet.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (quiet.IsCancellationRequested && !ct.IsCancellationRequested) { throw new IOException(Text); }
    }

    /// The body of a reply whose every read is limited by `limit`.
    public static async Task<Stream> BodyAsync(HttpResponseMessage reply, TimeSpan limit, CancellationToken ct) => new Guarded(await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), limit);

    sealed class Guarded(Stream inner, TimeSpan limit) : Stream
    {
        CancellationTokenSource? _quiet; CancellationToken _outer;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // one source serves many reads (a download is thousands of them): it is renewed only after it fired, or when the caller's token is another one
            if (_quiet is null || _outer != ct || !_quiet.TryReset()) { _quiet?.Dispose(); _quiet = new CancellationTokenSource(); _outer = ct; }
            var quiet = _quiet; quiet.CancelAfter(limit);
            using var link = ct.UnsafeRegister(static s => { try { ((CancellationTokenSource)s!).Cancel(); } catch (ObjectDisposedException) { } }, quiet);
            try { return await inner.ReadAsync(buffer, quiet.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (quiet.IsCancellationRequested) { ct.ThrowIfCancellationRequested(); throw new IOException(Text); }
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        protected override void Dispose(bool disposing) { if (disposing) { _quiet?.Dispose(); inner.Dispose(); } base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
