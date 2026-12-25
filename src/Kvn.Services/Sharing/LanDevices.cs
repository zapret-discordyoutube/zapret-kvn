using System.Net;
using System.Text.Json;
using Kvn.Runtime;
namespace Kvn.Services.Sharing;

/// How a device came in: with the QR code of a phone, with the login of the other devices, through the ports without a password, through the Wi-Fi hotspot of this PC, or by its DNS field (`TvDoor`).
public enum LanDeviceWay { Phone, Login, Open, Hotspot, Dns }
/// One device of the network that uses this PC's VPN: its address, how it came in, when it was last seen and how many connections it has now.
public sealed record LanDevice(string Address, LanDeviceWay Way, DateTimeOffset LastSeen, int Connections);

/// The devices that use this PC's VPN, read from the list of connections the app already takes every two seconds (no request of its own). It answers the one question a person has after typing an address
/// into a TV or a console: did it work? Memory only, an address is forgotten after a day.
public sealed class LanDevices
{
    public const int DefaultPort = 1393;
    public static readonly TimeSpan Window = TimeSpan.FromHours(24), Fresh = TimeSpan.FromSeconds(30);
    const string Easy = "abcdefghjkmnpqrstuvwxyz23456789";
    /// The login of the devices: it is typed by hand on an iPhone or a second computer, so it is short and has no letters that look like digits (31 signs, 12 places: 59 bits, and only the home network reaches the port).
    public static SharedPhone NewLogin(DateTimeOffset now) => new("Устройства", "zapret", string.Concat(Enumerable.Range(0, 12).Select(_ => Easy[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Easy.Length)])), now.ToUnixTimeSeconds());

    readonly Dictionary<string, LanDevice> _seen = new(); readonly object _gate = new();

    public void Observe(JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("connections", out var list) || list.ValueKind != JsonValueKind.Array) return;
        var found = new Dictionary<string, (LanDeviceWay Way, int Count)>();
        foreach (var c in list.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Object) continue;
            var type = Text(meta, "type"); var address = Text(meta, "sourceIP");
            if (WayOf(type, address) is not { } way) continue;
            found[address] = (way, found.TryGetValue(address, out var was) ? was.Count + 1 : 1);
        }
        lock (_gate)
        {
            foreach (var key in _seen.Keys.ToList()) if (!found.ContainsKey(key)) { if (now - _seen[key].LastSeen > Window) _seen.Remove(key); else if (_seen[key].Connections > 0) _seen[key] = _seen[key] with { Connections = 0 }; }
            foreach (var (address, f) in found) _seen[address] = new(address, f.Way, now, f.Count);
        }
    }

    /// The way of a connection by the inbound it came through (`socks/lan-phones-in`) and its source; null = this PC itself.
    public static LanDeviceWay? WayOf(string type, string source)
    {
        if (!IPAddress.TryParse(source, out var ip) || IPAddress.IsLoopback(ip)) return null;
        var tag = type[(type.IndexOf('/') + 1)..];
        return tag switch
        {
            SingboxContracts.PhonesInboundTag => LanDeviceWay.Phone, SingboxContracts.DevicesInboundTag => LanDeviceWay.Login, "socks-in" or "http-in" => LanDeviceWay.Open,
            _ => type.StartsWith("tun/", StringComparison.Ordinal) && IsHotspot(ip) ? LanDeviceWay.Hotspot : null,
        };
    }

    /// The network Windows gives to its mobile hotspot (192.168.137.0/24, the PC itself is .1).
    public static bool IsHotspot(IPAddress ip) { var b = ip.GetAddressBytes(); return b.Length == 4 && b[0] == 192 && b[1] == 168 && b[2] == 137 && b[3] > 1; }

    static string Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public IReadOnlyList<LanDevice> Snapshot() { lock (_gate) return _seen.Values.OrderByDescending(d => d.LastSeen).ThenBy(d => d.Address, StringComparer.Ordinal).ToList(); }
    public void Clear() { lock (_gate) _seen.Clear(); }
}
