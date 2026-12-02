using System.Text;
namespace Kvn.Cores;

/// Wraps the raw connection under a TLS stream: the first write is the ClientHello, and it goes out as two TCP segments cut a few bytes into the server name. A filter that looks for a blocked name in the first segment alone does not see it.
/// (This is what the app does itself, with no helper program, for its own small requests: WARP registration and subscriptions.) The rest of the traffic passes unchanged.
public sealed class ClientHelloSplit(Stream inner, string serverName) : Stream
{
    public const int SplitIntoName = 3;
    bool _first = true;

    /// Where inside the ClientHello the first segment ends: a few bytes into the server name; the middle of the record when the name is not found.
    public static int NameOffset(ReadOnlySpan<byte> clientHello, string serverName)
    {
        var at = clientHello.IndexOf(Encoding.ASCII.GetBytes(serverName)); return at > 0 ? at + SplitIntoName : Math.Max(1, clientHello.Length / 2);
    }

    public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite; public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush(); public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        if (!_first || buffer.Length < 2) { await inner.WriteAsync(buffer, ct); return; }
        _first = false; var cut = NameOffset(buffer.Span, serverName);
        await inner.WriteAsync(buffer[..cut], ct); await inner.FlushAsync(ct); await Task.Delay(50, ct);   // a separate TCP segment, not merged by the stack
        await inner.WriteAsync(buffer[cut..], ct);
    }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
