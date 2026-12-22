using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
namespace Kvn.Link;

/// What the other side said about itself.
public sealed record LinkHello(string Name, string Kind, string App);

/// A refusal of the other side; `Code` is one of its error codes.
public sealed class LinkRefusedException(string code) : Exception(code) { public string Code => code; }

/// One TLS connection to a device whose key is known by its id. Both sides ask and answer over it. The owner of the object starts `RunAsync` and gives the handlers.
public sealed class LinkConnection : IAsyncDisposable
{
    public static readonly TimeSpan HandshakeLimit = TimeSpan.FromSeconds(8), AnswerLimit = TimeSpan.FromSeconds(20), Silence = TimeSpan.FromMinutes(6);
    /// Windows needs 15-20 s for its hotspot (measured on a real PC on 2026-12-22): that answer is waited for longer.
    public static readonly TimeSpan HotspotLimit = TimeSpan.FromSeconds(60);
    readonly TcpClient _tcp; readonly SslStream _tls; readonly SemaphoreSlim _write = new(1, 1); readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _waiting = new(); readonly CancellationTokenSource _cts = new(); long _next; int _closed;

    public string PeerId { get; } public bool Caller { get; } public LinkHello Peer { get; } public IPAddress Address { get; }
    /// A command of the other side: method and arguments, the answer's `r`. `LinkRefusedException` becomes its error code.
    public Func<string, JsonObject, Task<JsonNode?>>? OnRequest;
    public Action<string, JsonObject>? OnEvent; public Action<JsonObject>? OnPairing; public Action? OnClosed;

    LinkConnection(TcpClient tcp, SslStream tls, string peerId, bool caller, LinkHello peer) { _tcp = tcp; _tls = tls; PeerId = peerId; Caller = caller; Peer = peer; Address = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None; }

    /// `expectedId`: the key the called device must have (a paired one, or the one of the QR code); null = whoever answers, for a pairing by digits.
    public static async Task<LinkConnection> CallAsync(IPEndPoint to, X509Certificate2 me, LinkHello hello, string? expectedId, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(HandshakeLimit); var tcp = new TcpClient(to.AddressFamily) { NoDelay = true };
        try { await tcp.ConnectAsync(to, limit.Token).ConfigureAwait(false); return await OpenAsync(tcp, me, hello, true, expectedId, limit.Token).ConfigureAwait(false); }
        catch { tcp.Dispose(); throw; }
    }

    public static async Task<LinkConnection> AnswerAsync(TcpClient tcp, X509Certificate2 me, LinkHello hello, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(HandshakeLimit);
        try { tcp.NoDelay = true; return await OpenAsync(tcp, me, hello, false, null, limit.Token).ConfigureAwait(false); }
        catch { tcp.Dispose(); throw; }
    }

    static async Task<LinkConnection> OpenAsync(TcpClient tcp, X509Certificate2 me, LinkHello hello, bool caller, string? expectedId, CancellationToken ct)
    {
        string? peerId = null;
        // the chain means nothing here (both certificates are self-signed): the key itself is the device
        bool Check(object _, X509Certificate? c, X509Chain? __, SslPolicyErrors ___) { if (c is null) return false; using var seen = X509CertificateLoader.LoadCertificate(c.GetRawCertData()); peerId = LinkIdentity.IdOf(seen); return expectedId is null || peerId == expectedId; }
        var tls = new SslStream(tcp.GetStream(), false, Check); const SslProtocols versions = SslProtocols.Tls12 | SslProtocols.Tls13;
        try
        {
            Task handshake; if (caller) handshake = tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "kvn-link", ClientCertificates = new X509CertificateCollection { me }, LocalCertificateSelectionCallback = (_, _, _, _, _) => me, EnabledSslProtocols = versions, AllowTlsResume = false, CertificateRevocationCheckMode = X509RevocationMode.NoCheck }, ct);   // no resumption: every connection shows its key
            else handshake = tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = me, ClientCertificateRequired = true, EnabledSslProtocols = versions, AllowTlsResume = false, CertificateRevocationCheckMode = X509RevocationMode.NoCheck }, ct);
            await handshake.ConfigureAwait(false); if (peerId is null) throw new AuthenticationException("устройство не назвало себя");
            await tls.WriteAsync(LinkProtocol.Frame(new JsonObject { ["t"] = "hello", ["v"] = LinkProtocol.Version, ["name"] = LinkProtocol.CleanName(hello.Name), ["kind"] = hello.Kind, ["app"] = hello.App }), ct).ConfigureAwait(false);
            var said = await LinkProtocol.ReadFrameAsync(tls, ct).ConfigureAwait(false);
            if (said?.Text("t") != "hello" || said.Number("v") is not >= 1) throw new InvalidDataException("это не Zapret KVN");
            var kind = said.Text("kind") is "windows" or "android" ? said.Text("kind")! : "other"; return new LinkConnection(tcp, tls, peerId, caller, new LinkHello(LinkProtocol.CleanName(said.Text("name")), kind, said.Text("app", 40) ?? ""));
        }
        catch { await tls.DisposeAsync().ConfigureAwait(false); throw; }
    }

    /// Reads until the connection ends. A request is answered beside the reading, so a slow command does not stop the news.
    public async Task RunAsync()
    {
        try
        {
            while (true)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); quiet.CancelAfter(Silence);
                var m = await LinkProtocol.ReadFrameAsync(_tls, quiet.Token).ConfigureAwait(false); if (m is null) return;
                var t = m.Text("t") ?? "";
                if (t == "req") _ = AnswerRequestAsync(m);
                else if (t == "res") { if (m.Number("id") is { } id && _waiting.TryRemove(id, out var w)) w.TrySetResult(m); }
                else if (t == "ev") OnEvent?.Invoke(m.Text("m") ?? "", m["p"] as JsonObject ?? new JsonObject());
                else if (t.StartsWith("pair.", StringComparison.Ordinal)) OnPairing?.Invoke(m);
                // any other word is from a newer version and is let pass
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { await DisposeAsync().ConfigureAwait(false); }
    }

    async Task AnswerRequestAsync(JsonObject m)
    {
        if (m.Number("id") is not { } id) return; var answer = new JsonObject { ["t"] = "res", ["id"] = id };
        try { if (OnRequest is null) throw new LinkRefusedException("unknown"); answer["r"] = await OnRequest(m.Text("m") ?? "", m["p"] as JsonObject ?? new JsonObject()).ConfigureAwait(false); answer["ok"] = true; LinkProtocol.Frame(answer); }   // an answer that is too long is a failure the other side hears of, not a silence
        catch (LinkRefusedException e) { answer["ok"] = false; answer["err"] = e.Code; }
        catch (Exception e) when (e is not OutOfMemoryException) { answer.Remove("r"); answer["ok"] = false; answer["err"] = "failed"; }   // the reason stays in the journal of this device
        await SendAsync(answer).ConfigureAwait(false);
    }

    /// True = handed to the network. A write that fails closes the connection.
    public async Task<bool> SendAsync(JsonObject message)
    {
        if (_closed != 0) return false; var frame = LinkProtocol.Frame(message);
        try { await _write.WaitAsync(_cts.Token).ConfigureAwait(false); try { using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); limit.CancelAfter(AnswerLimit); await _tls.WriteAsync(frame, limit.Token).ConfigureAwait(false); await _tls.FlushAsync(limit.Token).ConfigureAwait(false); return true; } finally { _write.Release(); } }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException) { await DisposeAsync().ConfigureAwait(false); return false; }
    }

    public Task<bool> TellAsync(string what, JsonObject news) => SendAsync(new JsonObject { ["t"] = "ev", ["m"] = what, ["p"] = news });
    public Task<bool> PingAsync() => SendAsync(new JsonObject { ["t"] = "ping" });

    /// Asks the other side. `LinkRefusedException` = it said no, `TimeoutException` = no answer in time, `IOException` = the connection is gone.
    public async Task<JsonNode?> AskAsync(string method, JsonObject? args = null, CancellationToken ct = default)
    {
        long id = Interlocked.Increment(ref _next); var wait = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously); _waiting[id] = wait;
        try
        {
            if (!await SendAsync(new JsonObject { ["t"] = "req", ["id"] = id, ["m"] = method, ["p"] = args ?? new JsonObject() }).ConfigureAwait(false)) throw new IOException("нет связи с устройством");
            var m = await wait.Task.WaitAsync(method == "hotspot.set" ? HotspotLimit : AnswerLimit, ct).ConfigureAwait(false); if (!m.Flag("ok")) throw new LinkRefusedException(m.Text("err") ?? "failed"); var r = m["r"]; m.Remove("r"); return r;
        }
        finally { _waiting.TryRemove(id, out _); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return; _cts.Cancel(); try { await _tls.DisposeAsync().ConfigureAwait(false); } catch (Exception e) when (e is IOException or InvalidOperationException) { } _tcp.Dispose();
        foreach (var w in _waiting.Values) w.TrySetException(new IOException("связь с устройством оборвалась")); OnClosed?.Invoke();
    }
}
