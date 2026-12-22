using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Link;

/// A device that answered in the network. The id is only its word here; the TLS key proves it when it is called.
public sealed record LinkFound(string Id, string Name, string Kind, IPAddress Address, int Port);

/// The words of the search (UDP, docs/design/device-link.md, «Finding each other»). Pure: text in, text out.
public static class LinkDiscovery
{
    public const int RepliesPerSecond = 20;

    public static byte[] Who(string myId) => Pack(new JsonObject { ["op"] = "who", ["id"] = myId });
    /// The PC has started or came to another network: paired phones call it now instead of asking again and again.
    public static byte[] Up(string myId, int port) => Pack(new JsonObject { ["op"] = "up", ["id"] = myId, ["port"] = port });
    /// The PC asks a phone whose page «Устройства» is open to call it for a pairing: a phone has no listening port.
    public static byte[] Pair(string myId, string name, int port) => Pack(new JsonObject { ["op"] = "pair", ["id"] = myId, ["name"] = LinkProtocol.CleanName(name), ["port"] = port });
    public static byte[] Here(string myId, string name, string kind, int port) => Pack(new JsonObject { ["op"] = "here", ["id"] = myId, ["name"] = LinkProtocol.CleanName(name), ["kind"] = kind, ["port"] = port });
    static byte[] Pack(JsonObject o) { o["z"] = LinkProtocol.Magic; o["v"] = LinkProtocol.Version; return JsonSerializer.SerializeToUtf8Bytes(o); }

    public static JsonObject? Unpack(ReadOnlySpan<byte> packet)
    {
        if (packet.Length is 0 or > LinkProtocol.MaxPacket) return null;
        try { return JsonNode.Parse(packet) is JsonObject o && o.Text("z") == LinkProtocol.Magic && o.Number("v") is >= 1 && LinkIdentity.IsId(o.Text("id")) ? o : null; } catch (JsonException) { return null; }
    }

    /// The answer to a packet, or null = silence. The name goes only to a paired device or while the person looks for devices here (`visible`).
    public static byte[]? Reply(ReadOnlySpan<byte> packet, IPAddress from, string myId, string name, string kind, int port, bool visible, Func<string, bool> paired)
    {
        if (!IsHomeAddress(from) || Unpack(packet) is not { } m || m.Text("op") != "who") return null; var asker = m.Text("id")!;
        return asker != myId && (visible || paired(asker)) ? Here(myId, name, kind, port) : null;
    }

    public static LinkFound? Read(ReadOnlySpan<byte> packet, IPAddress from, string myId)
    {
        if (!IsHomeAddress(from) || Unpack(packet) is not { } m || m.Text("op") != "here" || m.Text("id") == myId || m.Number("port") is not (>= 1024 and <= 65535)) return null;
        return new LinkFound(m.Text("id")!, LinkProtocol.CleanName(m.Text("name")), m.Text("kind") is "windows" or "android" ? m.Text("kind")! : "other", from, (int)m.Number("port")!.Value);
    }

    /// An address of a home network: private IPv4 or link-local. A foreign address is neither asked nor answered.
    public static bool IsHomeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4(); if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || (address.GetAddressBytes()[0] & 0xfe) == 0xfc;
        var b = address.GetAddressBytes(); return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// Asks everybody on the networks of these own addresses and collects the answers for `wait`.
    public static async Task<IReadOnlyList<LinkFound>> FindAsync(string myId, IEnumerable<IPAddress> ownAddresses, TimeSpan wait, IPEndPoint? to = null, CancellationToken ct = default)
    {
        var target = to ?? new IPEndPoint(IPAddress.Broadcast, LinkProtocol.DiscoveryPort); var found = new Dictionary<string, LinkFound>(); var who = Who(myId);
        async Task Ask(IPAddress own)
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(wait);
            try
            {
                udp.EnableBroadcast = true; udp.Client.Bind(new IPEndPoint(own, 0)); await udp.SendAsync(who, target, limit.Token).ConfigureAwait(false);
                while (true) { var r = await udp.ReceiveAsync(limit.Token).ConfigureAwait(false); if (Read(r.Buffer, r.RemoteEndPoint.Address, myId) is { } f) lock (found) found.TryAdd(f.Id, f); }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException) { }   // the time is over, or this adapter has gone
        }
        await Task.WhenAll(ownAddresses.Distinct().Select(Ask)).ConfigureAwait(false); ct.ThrowIfCancellationRequested(); lock (found) return found.Values.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// Answers `who` and hears `up` on the discovery port.
public sealed class LinkResponder : IDisposable
{
    readonly Socket _socket; readonly CancellationTokenSource _cts = new(); readonly Func<byte[], IPAddress, byte[]?> _reply; long _second; int _count;
    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;
    /// `reply`: the packet and its sender, the answer or null.
    public LinkResponder(Func<byte[], IPAddress, byte[]?> reply, IPAddress? on = null, int port = LinkProtocol.DiscoveryPort)
    {
        _reply = reply; _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); try { _socket.Bind(new IPEndPoint(on ?? IPAddress.Any, port)); } catch { _socket.Dispose(); throw; }
        _ = Task.Run(RunAsync);
    }
    async Task RunAsync()
    {
        var buffer = new byte[LinkProtocol.MaxPacket + 1];
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _cts.Token).ConfigureAwait(false); var from = (IPEndPoint)got.RemoteEndPoint;
                var now = Environment.TickCount64 / 1000; if (now != _second) { _second = now; _count = 0; } if (_count >= LinkDiscovery.RepliesPerSecond) continue;
                if (_reply(buffer[..got.ReceivedBytes], from.Address) is { } answer) { _count++; await _socket.SendToAsync(answer, SocketFlags.None, from, _cts.Token).ConfigureAwait(false); }
            }
            catch (SocketException) { try { await Task.Delay(50, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; } }   // a receiver that has gone (Windows reports it on the next receive), or a packet that is too long
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
        }
    }
    public void Dispose() { _cts.Cancel(); _socket.Dispose(); }
}
