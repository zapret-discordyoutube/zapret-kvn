using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
namespace Kvn.Link;

/// A paired device, as it is kept on disk (with the key of this device, in the protected storage).
public sealed record LinkPeer(string Id, string Name, string Kind, long PairedAt, string Address = "", int Port = 0);

/// A pairing on the screen. `Changed` comes from the thread pool.
public sealed class LinkPairingSession
{
    internal LinkPairing Machine = null!; internal Func<JsonObject, Task> Send = _ => Task.CompletedTask; readonly object _lock = new(); bool _told;
    public required string PeerName { get; init; } public required string PeerKind { get; init; } public required bool Caller { get; init; }
    public PairingStatus Status { get { lock (_lock) return Machine.Status; } } public string Digits { get { lock (_lock) return Machine.Digits; } } public string Why { get { lock (_lock) return Machine.Why; } }
    /// The person has said yes here and the other device is still waited for.
    public bool Confirmed { get; private set; }
    public event Action? Changed;
    internal Action Keep = () => { }; internal event Action<PairingStatus>? Ended;
    internal void Do(Func<LinkPairing, JsonObject?> step)
    {
        JsonObject? say; bool over; lock (_lock) { say = step(Machine); over = !_told && Machine.Status is PairingStatus.Paired or PairingStatus.Failed; if (over) _told = true; }
        // Kept here before the other side hears the last word: its first command must find it paired. On line only after that word: a question from here that overtakes its own «yes» is answered «unpaired».
        if (over && Status == PairingStatus.Paired) Keep(); if (say is not null) _ = Send(say); if (over) Ended?.Invoke(Status); Changed?.Invoke();
    }
    public void Confirm() { Confirmed = true; Do(m => m.Confirm()); }
    public void Reject(string why = "сопряжение отменено") => Do(m => m.Reject(why));
}

/// Everything the program gives the hub. The hub decides nothing about the VPN: `Handle` does the command.
public sealed record LinkHost(X509Certificate2 Key, Func<string> Name, string App, Func<IReadOnlyList<LinkPeer>> Peers, Action<IReadOnlyList<LinkPeer>> SavePeers, Func<bool> AllowControl,
    Func<LinkPeer, string, JsonObject, Task<JsonNode?>> Handle, Func<IReadOnlyList<IPAddress>> OwnAddresses, Action<string> Log, string Kind = "windows");

/// The PC's side of the device link: the door, the search, the pairings, the paired devices on line (docs/design/device-link.md).
public sealed class LinkHub : IAsyncDisposable
{
    public static readonly TimeSpan PingEvery = TimeSpan.FromMinutes(2);
    readonly LinkHost _host; readonly string _id; readonly PairingGate _gate = new(); readonly QrSecret _secret = new(); readonly ConcurrentDictionary<string, LinkConnection> _online = new(); readonly ConcurrentDictionary<string, bool> _watching = new();
    readonly object _peersLock = new(); readonly CancellationTokenSource _cts = new(); TcpListener? _door; LinkResponder? _responder; int _doorsOpen; const int MaxDoors = 16;

    public LinkHub(LinkHost host) { _host = host; _id = LinkIdentity.IdOf(host.Key); }
    public string Id => _id; public int Port { get; private set; } public int SearchPort => _responder?.Port ?? 0;
    /// The page «Устройства» is open: strangers see the name of this PC and may ask for a pairing.
    public volatile bool Visible;
    /// Paired, unpaired, on line or gone, renamed.
    public event Action? Changed;
    /// A pairing to show. From the thread pool.
    public event Action<LinkPairingSession>? PairingStarted;
    /// News of a paired device: its id, what, the fields.
    public event Action<string, string, JsonObject>? News;

    LinkHello Hello => new(_host.Name(), _host.Kind, _host.App);
    LinkPeer? PeerOf(string id) => _host.Peers().FirstOrDefault(p => p.Id == id);
    public IReadOnlyList<LinkPeer> Peers => _host.Peers();
    public bool IsOnline(string id) => _online.ContainsKey(id);
    /// Somebody looks at the live state of this PC right now: only then the speed is sent.
    public bool Watched => _watching.Any(w => w.Value && _online.ContainsKey(w.Key));

    /// Opens the door. The usual port, or a free one when another program has it.
    public void Start(IPAddress? on = null, int port = LinkProtocol.Port, int searchPort = LinkProtocol.DiscoveryPort)
    {
        on ??= IPAddress.Any; try { _door = new TcpListener(on, port); _door.Start(16); } catch (SocketException) when (port != 0) { _door = new TcpListener(on, 0); _door.Start(16); }
        Port = ((IPEndPoint)_door.LocalEndpoint).Port; _ = Task.Run(AcceptAsync); _ = Task.Run(PingAsync);
        try { _responder = new LinkResponder((packet, from) => LinkDiscovery.Reply(packet, from, _id, _host.Name(), _host.Kind, Port, Visible, id => PeerOf(id) is not null), on, searchPort); } catch (SocketException e) { _host.Log($"поиск устройств не работает: порт {searchPort} занят ({e.SocketErrorCode})"); }
    }

    async Task AcceptAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp; try { tcp = await _door!.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); } catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; } catch (SocketException) { continue; }
            var from = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address; if (from is null || !LinkDiscovery.IsHomeAddress(from) || Interlocked.Increment(ref _doorsOpen) > MaxDoors) { if (from is not null && LinkDiscovery.IsHomeAddress(from)) Interlocked.Decrement(ref _doorsOpen); tcp.Dispose(); continue; }
            _ = Task.Run(async () => { try { await ServeAsync(await LinkConnection.AnswerAsync(tcp, _host.Key, Hello, _cts.Token).ConfigureAwait(false), null).ConfigureAwait(false); } catch (Exception e) when (e is not OutOfMemoryException) { } finally { Interlocked.Decrement(ref _doorsOpen); } });
        }
    }

    /// Runs one connection to its end: a paired device goes on line, a stranger may only pair.
    async Task ServeAsync(LinkConnection c, LinkPairingSession? mine)
    {
        LinkPairingSession? session = mine; bool entered = false; using var limit = new CancellationTokenSource();
        void End(PairingStatus status)
        {
            limit.Cancel(); if (entered) _gate.Leave(status == PairingStatus.Paired); entered = false;
            if (status == PairingStatus.Paired) { GoOnline(c); _host.Log($"устройство сопряжено: {c.Peer.Name}"); } else _host.Log("сопряжение не состоялось: " + session!.Why);
        }
        void Begin(LinkPairingSession s) { session = s; s.Send = m => c.SendAsync(m); s.Keep = () => Remember(c); s.Ended += End; _ = Task.Delay(PairingGate.Limit, limit.Token).ContinueWith(t => { if (!t.IsCanceled) s.Reject("время вышло"); }, TaskScheduler.Default); PairingStarted?.Invoke(s); }

        c.OnRequest = async (method, args) =>
        {
            var peer = PeerOf(c.PeerId); if (LinkRights.Refusal(method, peer is not null, _host.AllowControl()) is { } no) throw new LinkRefusedException(no);
            if (method == "state.watch") _watching[c.PeerId] = args.Flag("on"); return await _host.Handle(peer!, method, args).ConfigureAwait(false);
        };
        c.OnEvent = (what, news) => { if (PeerOf(c.PeerId) is not null) News?.Invoke(c.PeerId, what, news); };
        c.OnPairing = m =>
        {
            if (session is null)
            {
                if (m.Text("t") is not ("pair.start" or "pair.qr") || (m.Text("t") == "pair.start" && !Visible) || !_gate.TryEnter()) { _ = c.SendAsync(new JsonObject { ["t"] = "pair.no" }); return; }
                entered = true; Begin(new LinkPairingSession { PeerName = c.Peer.Name, PeerKind = c.Peer.Kind, Caller = false, Machine = new LinkPairing(false, _id, c.PeerId, proof => _secret.Take(proof, c.PeerId, _id)) });
            }
            session!.Do(machine => machine.Handle(m));
        };
        if (PeerOf(c.PeerId) is not null && mine is null) { Remember(c); GoOnline(c); }
        // a stranger that says nothing is not kept
        else if (mine is null) _ = Task.Delay(TimeSpan.FromSeconds(15), limit.Token).ContinueWith(t => { if (!t.IsCanceled && session is null && PeerOf(c.PeerId) is null) _ = c.DisposeAsync(); }, TaskScheduler.Default);
        var run = c.RunAsync(); if (mine is not null) { Begin(mine); mine.Do(machine => machine.Start()); }
        await run.ConfigureAwait(false);
        if (session is { Status: PairingStatus.Waiting or PairingStatus.Compare }) session.Reject("связь с устройством оборвалась"); limit.Cancel();
        if (((ICollection<KeyValuePair<string, LinkConnection>>)_online).Remove(new(c.PeerId, c))) { _watching.TryRemove(c.PeerId, out _); Changed?.Invoke(); }
    }

    void GoOnline(LinkConnection c) { LinkConnection? old = null; _online.AddOrUpdate(c.PeerId, c, (_, was) => { old = was; return c; }); if (old is not null && !ReferenceEquals(old, c)) _ = old.DisposeAsync(); Changed?.Invoke(); }

    void Remember(LinkConnection c)
    {
        lock (_peersLock)
        {
            var peers = _host.Peers().ToList(); int at = peers.FindIndex(p => p.Id == c.PeerId); var address = (c.Address.IsIPv4MappedToIPv6 ? c.Address.MapToIPv4() : c.Address).ToString();
            var peer = new LinkPeer(c.PeerId, c.Peer.Name, c.Peer.Kind, at < 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : peers[at].PairedAt, address, at < 0 ? 0 : peers[at].Port);
            if (at >= 0 && peers[at] == peer) return; if (at < 0) peers.Add(peer); else peers[at] = peer; _host.SavePeers(peers);
        }
        Changed?.Invoke();
    }

    /// «Забыть»: the device is a stranger from now on, its connection ends at once.
    public void Forget(string id)
    {
        lock (_peersLock) _host.SavePeers(_host.Peers().Where(p => p.Id != id).ToList()); _watching.TryRemove(id, out _); if (_online.TryRemove(id, out var c)) _ = c.DisposeAsync(); Changed?.Invoke();
    }

    /// The text of the QR code; the last one shown is the only one that works, for five minutes.
    public string NewInvite() => LinkInvite.Text(_id, _secret.New(), Port, _host.OwnAddresses());
    public void HideInvite() => _secret.Clear();

    public Task<IReadOnlyList<LinkFound>> FindAsync(TimeSpan wait, CancellationToken ct = default) => LinkDiscovery.FindAsync(_id, _host.OwnAddresses(), wait, null, ct);

    /// Pairing with a device of the list: a PC is called, a phone is asked to call.
    public async Task PairAsync(LinkFound device, CancellationToken ct = default)
    {
        if (device.Kind == "android") { await SendAsync(LinkDiscovery.Pair(_id, _host.Name(), Port), new IPEndPoint(device.Address, device.Port)).ConfigureAwait(false); return; }
        var c = await LinkConnection.CallAsync(new IPEndPoint(device.Address, device.Port), _host.Key, Hello, device.Id, ct).ConfigureAwait(false);
        _ = ServeAsync(c, new LinkPairingSession { PeerName = c.Peer.Name, PeerKind = c.Peer.Kind, Caller = true, Machine = new LinkPairing(true, _id, c.PeerId) });
    }

    /// The PC is here (the start, a new network, the hotspot): paired phones call when they hear it, a paired PC is called.
    public async Task AnnounceAsync()
    {
        var up = LinkDiscovery.Up(_id, Port); foreach (var own in _host.OwnAddresses()) await SendAsync(up, new IPEndPoint(IPAddress.Broadcast, LinkProtocol.DiscoveryPort), own).ConfigureAwait(false);
        foreach (var peer in _host.Peers()) if (!IsOnline(peer.Id) && IPAddress.TryParse(peer.Address, out var address) && LinkDiscovery.IsHomeAddress(address)) await SendAsync(up, new IPEndPoint(address, LinkProtocol.DiscoveryPort)).ConfigureAwait(false);
    }

    static async Task SendAsync(byte[] packet, IPEndPoint to, IPAddress? from = null)
    {
        try { using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true }; if (from is not null) udp.Client.Bind(new IPEndPoint(from, 0)); await udp.SendAsync(packet, to).ConfigureAwait(false); } catch (SocketException) { }   // that network is gone
    }

    /// Asks a paired device; see `LinkConnection.AskAsync` for what it throws.
    public Task<JsonNode?> AskAsync(string id, string method, JsonObject? args = null, CancellationToken ct = default) => _online.TryGetValue(id, out var c) ? c.AskAsync(method, args, ct) : throw new IOException("устройство не на связи");

    /// News for every paired device on line; `live`: only for those that look at the state right now.
    public void Tell(string what, JsonObject news, bool live = false) { foreach (var (id, c) in _online) if (!live || (_watching.TryGetValue(id, out var w) && w)) _ = c.TellAsync(what, (JsonObject)news.DeepClone()); }

    async Task PingAsync()
    {
        using var timer = new PeriodicTimer(PingEvery); try { while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false)) foreach (var c in _online.Values) _ = c.PingAsync(); } catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync() { _cts.Cancel(); _door?.Stop(); _responder?.Dispose(); foreach (var c in _online.Values) await c.DisposeAsync().ConfigureAwait(false); }
}
