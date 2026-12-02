using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Sharing;

/// Finding neighbours on the local network: «who already has version X?» (port of `share_discover.py`). The updating computer sends a short UDP question to everybody (broadcast); a computer with exactly this version of
/// this product answers it personally: «I am here, the files are on port N». The files are then taken over HTTP from `ShareServer` (each one is checked against the signed list).
/// Rules, so that this is no hole: packets are shorter than `MaxPacket` and in the format below only, rubbish is dropped silently with no answer; only addresses of the local network answer and are answered; only one with the
/// same product and version letter for letter answers; the port in the answer must be real (1024-65535); at most `MaxNeighbours` answers, repeats removed; one responder answers at most `RepliesPerSecond` times a second.
public static class ShareDiscover
{
    public const int RepliesPerSecond = 20; public const double FindTimeout = 1.5, SettleAfterFirst = 0.3;

    static byte[] Pack(params (string, object)[] fields)
    {
        var o = new JsonObject { ["z"] = ShareProtocol.Magic, ["v"] = ShareProtocol.Protocol }; foreach (var (k, v) in fields) o[k] = JsonValue.Create(v); return Encoding.UTF8.GetBytes(o.ToJsonString());
    }

    internal static JsonObject? Unpack(byte[] data, int length)
    {
        if (length == 0 || length > ShareProtocol.MaxPacket) return null;
        try
        {
            if (JsonNode.Parse(new UTF8Encoding(false, true).GetString(data, 0, length)) is not JsonObject m) return null;
            return m["z"] is JsonValue z && z.TryGetValue<string>(out var magic) && magic == ShareProtocol.Magic && m["v"] is JsonValue v && EqualsPython(v, ShareProtocol.Protocol) ? m : null;
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException) { return null; }
    }

    /// Python's `message.get("v") != 1`: `True == 1` and `1.0 == 1` there, so a packet with `true` or `1.0` in this field is accepted too.
    static bool EqualsPython(JsonValue v, long expected) => v.TryGetValue<bool>(out var b) ? (b ? 1 : 0) == expected : v.TryGetValue<long>(out var l) ? l == expected : v.TryGetValue<double>(out var d) && d == expected;

    static bool Same(JsonObject m, string product, string version) => m["product"] is JsonValue p && p.TryGetValue<string>(out var a) && a == product && m["version"] is JsonValue v && v.TryGetValue<string>(out var b) && b == version;

    /// Own addresses on local networks: a question goes out from each of them.
    public static List<string> LocalLanAddresses()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        try { foreach (var a in Dns.GetHostEntry(Dns.GetHostName()).AddressList) if (a.AddressFamily == AddressFamily.InterNetwork) found.Add(a.ToString()); } catch (Exception e) when (e is SocketException or ArgumentException) { }
        try { using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); probe.Connect(IPAddress.Parse("192.0.2.1"), 9); if (probe.LocalEndPoint is IPEndPoint ep) found.Add(ep.Address.ToString()); } catch (SocketException) { }   // the address that goes to the internet (UDP connect sends nothing)
        return found.Where(a => ShareProtocol.IsLanAddress(a)).ToList();
    }

    /// Answers neighbours that we have this version and where to take the files.
    public sealed class Responder : IDisposable
    {
        readonly string _product, _version; readonly int _httpPort; readonly Func<string, bool> _admits; readonly Socket _socket; readonly ActivityLog? _activity; readonly CancellationTokenSource _cts = new(); Task? _loop; (long Started, int Count) _window;

        public Responder(string product, string version, int httpPort, string host = "0.0.0.0", int port = ShareProtocol.DiscoveryPortGui, Func<string, bool>? admits = null, bool allowLoopback = false, ActivityLog? activity = null)
        {
            _product = product; _version = version; _httpPort = httpPort; _activity = activity; _admits = admits ?? (a => ShareProtocol.IsLanAddress(a, allowLoopback));
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            try { _socket.Bind(new IPEndPoint(IPAddress.Parse(host), port)); } catch { _socket.Dispose(); throw; }
        }

        public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;
        public void Start() => _loop = Task.Run(Run);
        public void Stop() { _cts.Cancel(); try { _socket.Close(); } catch (SocketException) { } try { _loop?.Wait(2000); } catch (AggregateException) { } }
        public void Dispose() => Stop();

        bool AllowedNow()
        {
            var now = Environment.TickCount64; if (now - _window.Started >= 1000) { _window = (now, 1); return true; }
            if (_window.Count >= RepliesPerSecond) return false; _window = (_window.Started, _window.Count + 1); return true;
        }

        void Run()
        {
            var buffer = new byte[ShareProtocol.MaxPacket + 1]; EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
            while (!_cts.IsCancellationRequested)
            {
                int n;
                try { sender = new IPEndPoint(IPAddress.Any, 0); if (!_socket.Poll(500_000, SelectMode.SelectRead)) continue; n = _socket.ReceiveFrom(buffer, ref sender); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { if (_cts.IsCancellationRequested) return; continue; }
                try { Answer(buffer, n, (IPEndPoint)sender); } catch (SocketException) { }   // the receiver is gone: not our concern
            }
        }

        void Answer(byte[] data, int length, IPEndPoint sender)
        {
            var m = Unpack(data, length); if (m is null || m["op"]?.ToString() != "who" || !Same(m, _product, _version)) return;
            var host = sender.Address.ToString(); if (!_admits(host) || !AllowedNow()) return;
            _socket.SendTo(Pack(("op", "here"), ("product", _product), ("version", _version), ("port", _httpPort)), sender);
            _activity?.Add("in", "lan", host, "search");
        }
    }

    /// Neighbours with the same version: waits for answers for `timeout` seconds. `targets` and `sources` are for tests; by default the question goes to everybody on the network (255.255.255.255) from each own address of
    /// a local network, or on a computer with several network cards it would go into one of them only.
    public static List<Neighbour> FindNeighbours(string product, string version, double timeout = FindTimeout, int port = ShareProtocol.DiscoveryPortGui, IEnumerable<(string, int)>? targets = null, IEnumerable<string>? sources = null, bool allowLoopback = false, int limit = ShareProtocol.MaxNeighbours)
    {
        var destinations = targets?.ToList() ?? new List<(string, int)> { ("255.255.255.255", port) }; var origins = sources?.ToList() ?? LocalLanAddresses().Append("").ToList();
        var query = Pack(("op", "who"), ("product", product), ("version", version)); var sockets = new List<Socket>(); var found = new Dictionary<(string, int), Neighbour>();
        try
        {
            foreach (var origin in origins)
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); sockets.Add(s);
                try { s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, true); s.Bind(new IPEndPoint(origin.Length == 0 ? IPAddress.Any : IPAddress.Parse(origin), 0)); foreach (var (h, p) in destinations) s.SendTo(query, new IPEndPoint(IPAddress.Parse(h), p)); }
                catch (SocketException) { s.Dispose(); sockets.Remove(s); }   // this network is not there now: the others work
            }
            var deadline = Environment.TickCount64 + (long)(Math.Max(timeout, 0) * 1000); var buffer = new byte[ShareProtocol.MaxPacket + 1];
            while (found.Count < limit && Environment.TickCount64 < deadline && sockets.Count > 0)
            {
                var ready = sockets.ToList(); try { Socket.Select(ready, null, null, (int)Math.Max(1, Math.Min(100_000, (deadline - Environment.TickCount64) * 1000))); } catch (SocketException) { break; }
                foreach (var s in ready)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n; try { n = s.ReceiveFrom(buffer, ref from); } catch (SocketException) { continue; }
                    var neighbour = Accept(buffer, n, ((IPEndPoint)from).Address.ToString(), product, version, allowLoopback);
                    if (neighbour is not null) { found.TryAdd((neighbour.Host, neighbour.Port), neighbour); deadline = Math.Min(deadline, Environment.TickCount64 + (long)(SettleAfterFirst * 1000)); }
                }
            }
            return found.Values.Take(limit).ToList();
        }
        finally { foreach (var s in sockets) s.Dispose(); }
    }

    static Neighbour? Accept(byte[] data, int length, string host, string product, string version, bool allowLoopback)
    {
        var m = Unpack(data, length); if (m is null || m["op"]?.ToString() != "here" || !Same(m, product, version)) return null;
        if (!ShareProtocol.IsLanAddress(host, allowLoopback)) return null;
        return m["port"] is JsonValue v && v.TryGetValue<long>(out var port) && port is >= 1024 and <= 65535 && m["port"]!.GetValueKind() == JsonValueKind.Number ? new Neighbour(host, (int)port) : null;
    }
}
