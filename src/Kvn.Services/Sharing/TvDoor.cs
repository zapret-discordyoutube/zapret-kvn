using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
namespace Kvn.Services.Sharing;

/// What the first bytes of a connection say: the name of the site, «read on», or «no name here».
public enum FirstBytes { NeedMore, Name, NoName }

/// The bytes the door reads and writes, pure: DNS questions and answers, the name of the site in a TLS ClientHello and in an HTTP request.
public static class TvWire
{
    public const int MaxFirstBytes = 32 * 1024;
    public const ushort A = 1;

    /// The question of a DNS packet; null = not a plain question (the packet is dropped).
    public static (string Name, ushort Type, int End)? Question(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 17 || (packet[2] & 0xF8) != 0 || BinaryPrimitives.ReadUInt16BigEndian(packet[4..]) != 1) return null;   // a query, opcode 0, one question
        var name = new StringBuilder(); int at = 12;
        while (true)
        {
            if (at >= packet.Length) return null; int length = packet[at++]; if (length == 0) break;
            if (length > 63 || at + length > packet.Length || name.Length > 253) return null;   // a question has no compressed names
            if (name.Length > 0) name.Append('.'); foreach (var b in packet.Slice(at, length)) { if (b is < 33 or > 126) return null; name.Append((char)b); } at += length;
        }
        if (name.Length == 0 || at + 4 > packet.Length || BinaryPrimitives.ReadUInt16BigEndian(packet[(at + 2)..]) != 1) return null;
        return (name.ToString().ToLowerInvariant(), BinaryPrimitives.ReadUInt16BigEndian(packet[at..]), at + 4);
    }

    /// The answer with these IPv4 addresses; none = «there is no such record» (never an error: the device then goes on to IPv4).
    public static byte[] Answer(ReadOnlySpan<byte> packet, int end, IReadOnlyList<IPAddress> addresses, uint ttl)
    {
        var reply = new byte[end + addresses.Count * 16]; packet[..end].CopyTo(reply);
        reply[2] = (byte)(0x80 | packet[2] & 1); reply[3] = 0x80; BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(6), (ushort)addresses.Count); reply.AsSpan(8, 4).Clear();
        int at = end;
        foreach (var address in addresses)
        {
            var record = reply.AsSpan(at, 16); record[0] = 0xC0; record[1] = 12; record[3] = 1; record[5] = 1; BinaryPrimitives.WriteUInt32BigEndian(record[6..], ttl); record[11] = 4; address.GetAddressBytes().CopyTo(record[12..]); at += 16;
        }
        return reply;
    }

    /// The name of the site (SNI) in the first bytes of a TLS connection. The hello may come in several TLS records.
    public static (FirstBytes State, string Name) TlsName(ReadOnlySpan<byte> data)
    {
        var hello = new List<byte>(); int at = 0, need = 4;
        while (hello.Count < need)
        {
            if (at + 5 > data.Length) return (at < data.Length && data[at] != 22 ? FirstBytes.NoName : FirstBytes.NeedMore, "");
            if (data[at] != 22) return (FirstBytes.NoName, ""); int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 3)..]); if (length == 0) return (FirstBytes.NoName, "");
            var part = data[(at + 5)..Math.Min(data.Length, at + 5 + length)]; foreach (var b in part) hello.Add(b);
            if (hello.Count >= 4) { if (hello[0] != 1) return (FirstBytes.NoName, ""); need = 4 + (hello[1] << 16 | hello[2] << 8 | hello[3]); if (need > MaxFirstBytes) return (FirstBytes.NoName, ""); }
            if (part.Length < length && hello.Count < need) return (FirstBytes.NeedMore, ""); at += 5 + length;
        }
        var h = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(hello)[..need]; int i = 4 + 2 + 32;
        if (i >= h.Length) return (FirstBytes.NoName, ""); i += 1 + h[i];
        if (i + 2 > h.Length) return (FirstBytes.NoName, ""); i += 2 + BinaryPrimitives.ReadUInt16BigEndian(h[i..]);
        if (i >= h.Length) return (FirstBytes.NoName, ""); i += 1 + h[i];
        if (i + 2 > h.Length) return (FirstBytes.NoName, ""); i += 2;
        while (i + 4 <= h.Length)
        {
            int type = BinaryPrimitives.ReadUInt16BigEndian(h[i..]), size = BinaryPrimitives.ReadUInt16BigEndian(h[(i + 2)..]); i += 4; if (i + size > h.Length) break;
            if (type == 0 && size > 5 && h[i + 2] == 0) { int n = BinaryPrimitives.ReadUInt16BigEndian(h[(i + 3)..]); if (5 + n <= size) return Named(Encoding.ASCII.GetString(h.Slice(i + 5, n))); }
            i += size;
        }
        return (FirstBytes.NoName, "");
    }

    /// The name of the site in an HTTP request (the `Host` header).
    public static (FirstBytes State, string Name) HttpName(ReadOnlySpan<byte> data)
    {
        var text = Encoding.Latin1.GetString(data); int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal); var head = end >= 0 ? text[..end] : text;
        if (text.Length > 0 && !char.IsAsciiLetterUpper(text[0])) return (FirstBytes.NoName, "");
        var lines = head.Split("\r\n"); int complete = end >= 0 ? lines.Length : lines.Length - 1;
        for (int i = 1; i < complete; i++) if (lines[i].StartsWith("host:", StringComparison.OrdinalIgnoreCase)) return Named(lines[i][5..].Trim().Split(':')[0]);
        return (end >= 0 ? FirstBytes.NoName : FirstBytes.NeedMore, "");
    }

    static (FirstBytes, string) Named(string name) { name = name.TrimEnd('.').ToLowerInvariant(); return IsSite(name) ? (FirstBytes.Name, name) : (FirstBytes.NoName, ""); }

    /// A name of the internet: no address, no name of the home network, nothing that is not a host name.
    public static bool IsSite(string name) => name.Length is > 3 and < 254 && name.Contains('.') && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !IPAddress.TryParse(name, out _)
        && !new[] { "local", "lan", "home", "internal", "localhost", "arpa", "localdomain" }.Contains(name[(name.LastIndexOf('.') + 1)..]);

    /// The clock of the device goes over UDP, the door carries only sites: these names keep their real address. Without the right time a TV opens nothing at all.
    public static bool IsClock(string name) => name.Split('.').Any(l => l is "time" or "ntp" or "sntp" || l.StartsWith("ntp", StringComparison.Ordinal) || l.StartsWith("time-", StringComparison.Ordinal) || l.EndsWith("ntp", StringComparison.Ordinal));
}

/// How far a device got since the door was opened: it asked for an address, a site answered it through the VPN, a site answered it past the VPN (which is off).
public enum TvStep { Asked, OpenedByVpn, OpenedPast }

/// A device of the home network that came through the door.
public sealed record TvGuest(string Address, DateTimeOffset LastSeen, int Connections);

/// The way in for a TV that has nothing but a DNS field (owner 2026-12-25, Hisense VIDAA: no proxy in the settings, no programs to install). The person types the address of this PC as the DNS server. The door answers every site with its own address,
/// takes the connections on 80 and 443, reads the name of the site from the first bytes and hands the connection to the running core by that name. Nothing is decrypted, and what goes through the VPN is decided by the routes of the core as for any program.
/// Not carried: UDP (calls, some games) and other ports. Only addresses of the home network are let in. Without a VPN connection the sites open past it, so the TV does not lose the internet.
public sealed class TvDoor : IAsyncDisposable
{
    public const int DnsPort = 53, HttpPort = 80, HttpsPort = 443, MaxConnections = 600; const uint Ttl = 60;
    static readonly TimeSpan FirstBytesTimeout = TimeSpan.FromSeconds(15), ConnectTimeout = TimeSpan.FromSeconds(20);
    readonly Func<int> _coreHttpPort; readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve; readonly bool _allowLoopback; readonly (int Dns, int Http, int Https) _ports;
    readonly List<Socket> _listeners = new(); readonly CancellationTokenSource _stop = new(); readonly ConcurrentDictionary<string, (DateTimeOffset Seen, int Count)> _guests = new(); int _open;

    /// `coreHttpPort`: the loopback HTTP port of the running core without a password, 0 = the VPN is off.
    public TvDoor(Func<int> coreHttpPort, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, bool allowLoopback = false, (int Dns, int Http, int Https)? ports = null)
    {
        _coreHttpPort = coreHttpPort; _resolve = resolve ?? ((name, ct) => Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, ct)); _allowLoopback = allowLoopback; _ports = ports ?? (DnsPort, HttpPort, HttpsPort);
    }

    public IPAddress? Address { get; private set; }

    /// Each step once per open door, no address and no site in it. Without it an empty journal means both «it works» and «nobody tried» (2026-12-26: 14 journals with no word about a TV).
    public Action<TvStep>? Reached { get; set; }
    int _reached;
    void Reach(TvStep step) { int bit = 1 << (int)step; if ((Volatile.Read(ref _reached) & bit) == 0 && (Interlocked.Or(ref _reached, bit) & bit) == 0) Reached?.Invoke(step); }
    public IReadOnlyList<TvGuest> Guests => _guests.Select(g => new TvGuest(g.Key, g.Value.Seen, g.Value.Count)).OrderByDescending(g => g.LastSeen).ToList();

    /// Opens the door on this address of the PC. Empty = it is open, else the reason in words (another program holds a port).
    public string Open(IPAddress address)
    {
        Address = address; int port = _ports.Dns;
        try
        {
            var udp = Bind(SocketType.Dgram, ProtocolType.Udp, port = _ports.Dns); var tcp = Bind(SocketType.Stream, ProtocolType.Tcp, port); var http = Bind(SocketType.Stream, ProtocolType.Tcp, port = _ports.Http); var https = Bind(SocketType.Stream, ProtocolType.Tcp, port = _ports.Https);
            _ = ServeDnsAsync(udp); _ = AcceptAsync(tcp, DnsOverTcpAsync); _ = AcceptAsync(http, (s, ct) => SiteAsync(s, TvWire.HttpName, HttpPort, ct)); _ = AcceptAsync(https, (s, ct) => SiteAsync(s, TvWire.TlsName, HttpsPort, ct)); return "";
        }
        catch (SocketException e) { CloseListeners(); return e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied ? $"Порт {port} на этом компьютере занят другой программой" : $"Порт {port} не открылся: {e.Message}"; }
    }

    Socket Bind(SocketType type, ProtocolType protocol, int port)
    {
        var s = new Socket(AddressFamily.InterNetwork, type, protocol); _listeners.Add(s); s.Bind(new IPEndPoint(Address!, port)); if (type == SocketType.Stream) s.Listen(128);
        else if (OperatingSystem.IsWindows()) s.IOControl(unchecked((int)0x9800000C), new byte[4], null);   // SIO_UDP_CONNRESET: a device that went away must not end the reading
        return s;
    }

    bool Admits(EndPoint? from, out string address) { address = (from as IPEndPoint)?.Address.ToString() ?? ""; return ShareProtocol.IsLanAddress(address, _allowLoopback); }
    void Seen(string address, int change = 0) => _guests.AddOrUpdate(address, (DateTimeOffset.UtcNow, Math.Max(0, change)), (_, was) => (DateTimeOffset.UtcNow, Math.Max(0, was.Count + change)));

    async Task ServeDnsAsync(Socket udp)
    {
        var buffer = new byte[1500];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var got = await udp.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                if (!Admits(got.RemoteEndPoint, out var who)) continue; var packet = buffer[..got.ReceivedBytes]; Seen(who);
                _ = Task.Run(async () => { try { if (await ReplyAsync(packet).ConfigureAwait(false) is { } reply) await udp.SendToAsync(reply, SocketFlags.None, got.RemoteEndPoint, _stop.Token).ConfigureAwait(false); } catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { } });
            }
            catch (SocketException) when (!_stop.IsCancellationRequested) { await Task.Delay(50).ConfigureAwait(false); }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { return; }
        }
    }

    async Task<byte[]?> ReplyAsync(byte[] packet)
    {
        if (TvWire.Question(packet) is not { } q) return null; Reach(TvStep.Asked); IReadOnlyList<IPAddress> addresses = Array.Empty<IPAddress>();
        if (q.Type == TvWire.A && TvWire.IsSite(q.Name))
        {
            if (!TvWire.IsClock(q.Name)) addresses = new[] { Address! };
            else try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); cts.CancelAfter(TimeSpan.FromSeconds(4)); addresses = (await _resolve(q.Name, cts.Token).ConfigureAwait(false)).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(4).ToList(); } catch (Exception e) when (e is SocketException or OperationCanceledException) { return null; }
        }
        return TvWire.Answer(packet, q.End, addresses, Ttl);
    }

    async Task DnsOverTcpAsync(Socket s, CancellationToken ct)
    {
        using var stream = new NetworkStream(s); var size = new byte[2]; using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(FirstBytesTimeout);
        await stream.ReadExactlyAsync(size, cts.Token).ConfigureAwait(false); var packet = new byte[BinaryPrimitives.ReadUInt16BigEndian(size)]; await stream.ReadExactlyAsync(packet, cts.Token).ConfigureAwait(false);
        if (await ReplyAsync(packet).ConfigureAwait(false) is not { } reply) return; var framed = new byte[reply.Length + 2]; BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)reply.Length); reply.CopyTo(framed, 2); await stream.WriteAsync(framed, cts.Token).ConfigureAwait(false);
    }

    async Task AcceptAsync(Socket listener, Func<Socket, CancellationToken, Task> serve)
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket s; try { s = await listener.AcceptAsync(_stop.Token).ConfigureAwait(false); }
            catch (SocketException) when (!_stop.IsCancellationRequested) { await Task.Delay(50).ConfigureAwait(false); continue; }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { return; }
            if (!Admits(s.RemoteEndPoint, out var who) || Volatile.Read(ref _open) >= MaxConnections) { s.Dispose(); continue; }
            Interlocked.Increment(ref _open); Seen(who, +1);
            _ = Task.Run(async () =>
            {
                try { s.NoDelay = true; await serve(s, _stop.Token).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                finally { s.Dispose(); Seen(who, -1); Interlocked.Decrement(ref _open); }
            });
        }
    }

    delegate (FirstBytes State, string Name) NameReader(ReadOnlySpan<byte> data);

    async Task SiteAsync(Socket guest, NameReader read, int port, CancellationToken ct)
    {
        var first = new byte[TvWire.MaxFirstBytes]; int have = 0; string site;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            wait.CancelAfter(FirstBytesTimeout);
            while (true)
            {
                if (have == first.Length) return; int n = await guest.ReceiveAsync(first.AsMemory(have), SocketFlags.None, wait.Token).ConfigureAwait(false); if (n == 0) return; have += n;
                var (state, name) = read(first.AsSpan(0, have)); if (state == FirstBytes.NoName) return; if (state == FirstBytes.Name) { site = name; break; }
            }
        }
        bool vpn = _coreHttpPort() > 0; using var way = await ConnectAsync(site, port, ct).ConfigureAwait(false); await way.SendAsync(first.AsMemory(0, have), SocketFlags.None, ct).ConfigureAwait(false);
        await Task.WhenAll(PumpAsync(guest, way, ct), PumpAsync(way, guest, ct, () => Reach(vpn ? TvStep.OpenedByVpn : TvStep.OpenedPast))).ConfigureAwait(false);
    }

    /// Through the core by the name of the site; past the VPN while it is off.
    async Task<Socket> ConnectAsync(string site, int port, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(ConnectTimeout); int core = _coreHttpPort(); var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (core <= 0) { var found = (await _resolve(site, cts.Token).ConfigureAwait(false)).Where(a => a.AddressFamily == AddressFamily.InterNetwork && ShareProtocol.IsGlobal(a)).ToArray(); if (found.Length == 0) throw new IOException("no address"); await s.ConnectAsync(found, port, cts.Token).ConfigureAwait(false); return s; }
            await s.ConnectAsync(new IPEndPoint(IPAddress.Loopback, core), cts.Token).ConfigureAwait(false); await s.SendAsync(Encoding.ASCII.GetBytes($"CONNECT {site}:{port} HTTP/1.1\r\nHost: {site}:{port}\r\n\r\n"), SocketFlags.None, cts.Token).ConfigureAwait(false);
            var one = new byte[1]; var head = new StringBuilder(); while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) { if (head.Length > 4096 || await s.ReceiveAsync(one, SocketFlags.None, cts.Token).ConfigureAwait(false) == 0) throw new IOException("the core closed the connection"); head.Append((char)one[0]); }
            if (!head.ToString().Split(' ').ElementAtOrDefault(1).AsSpan().StartsWith("2")) throw new IOException("the core refused the site"); return s;
        }
        catch { s.Dispose(); throw; }
    }

    static async Task PumpAsync(Socket from, Socket to, CancellationToken ct, Action? answered = null)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        try { int n; while ((n = await from.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false)) > 0) { for (int sent = 0; sent < n;) sent += await to.SendAsync(buffer.AsMemory(sent, n - sent), SocketFlags.None, ct).ConfigureAwait(false); answered?.Invoke(); answered = null; } to.Shutdown(SocketShutdown.Send); }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { from.Dispose(); to.Dispose(); }   // one side is gone: the other must not wait for it
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    void CloseListeners() { foreach (var s in _listeners) s.Dispose(); _listeners.Clear(); }
    public ValueTask DisposeAsync() { _stop.Cancel(); CloseListeners(); return ValueTask.CompletedTask; }
}
