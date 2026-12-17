using System.Security.Cryptography;
namespace Kvn.Services.Sharing;

/// A phone that uses this PC's VPN (owner 2026-12-17): its own SOCKS5 login on the PC, made when it was paired.
public sealed record SharedPhone(string Name, string User, string Password, long AddedAt);

/// The rules of sharing the PC's VPN with the phones of the home (owner 2026-12-17, conditions from vpnbot the same day). Pure: the settings keep the state, the planner and the UI ask here.
/// - Every phone pairs once (a QR code with a `socks5://` link) and gets its own login, so one phone can be removed without the others noticing, and the PC knows how many phones use it.
/// - The running core always carries one SPARE login that no phone has yet: pairing hands it out, so a phone added while connected works at once, without a reconnect. The next spare is made at
///   the same moment and joins the core at the next connection.
/// - The cap: phones + the PC itself never exceed the devices the tariff allows. The subscription tells the number (see `TariffDevices`); without it (a foreign subscription) there is no cap.
public static class PhoneShare
{
    public const int DefaultPort = 1392;
    public const string InboundTag = Kvn.Runtime.SingboxContracts.PhonesInboundTag;

    /// A new random login. The alphabet has no look-alike characters and nothing a URL would need to escape.
    public static SharedPhone NewLogin(string name, DateTimeOffset now)
    {
        const string alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        string Random(int length) { var bytes = RandomNumberGenerator.GetBytes(length); return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray()); }
        return new SharedPhone(name, "phone-" + Random(6), Random(20), now.ToUnixTimeSeconds());
    }

    /// How many more phones may be paired: null = no cap known. The PC counts as one device (vpnbot 2026-12-17).
    public static int? Room(int paired, int? tariffDevices) => tariffDevices is not { } limit ? null : Math.Max(limit - 1 - paired, 0);

    public static bool CanPair(int paired, int? tariffDevices) => Room(paired, tariffDevices) is not 0;

    /// The logins the core must accept: every paired phone, and the spare while there is room for one more.
    public static IReadOnlyList<(string User, string Password)> CoreLogins(IReadOnlyList<SharedPhone> paired, SharedPhone? spare, int? tariffDevices)
    {
        var logins = paired.Select(p => (p.User, p.Password)).ToList();
        if (spare is not null && CanPair(paired.Count, tariffDevices)) logins.Add((spare.User, spare.Password));
        return logins;
    }

    /// The default name of the next phone: «Телефон N» with the lowest N not taken.
    public static string NextName(IEnumerable<SharedPhone> paired)
    {
        var taken = paired.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int n = 1; ; n++) if (!taken.Contains($"Телефон {n}")) return $"Телефон {n}";
    }

    /// The link a phone scans: `socks5://login:password@address:port#name`. The login and password need no escaping (see `NewLogin`); the name is escaped.
    public static string Link(string address, int port, SharedPhone phone, string pcName)
    {
        var host = address.Contains(':') ? $"[{address}]" : address;
        return $"socks5://{phone.User}:{phone.Password}@{host}:{port}#{Uri.EscapeDataString(pcName)}";
    }
}

/// Which phones really used this PC (vpnbot 2026-12-17: the count it gets is «paired phones seen in the last 24 h»). It reads the list of connections the app already takes every two seconds while a tunnel runs
/// (`ConnectionService.ConnectionsRead`, no request of its own): a connection that came in on the phones' port names its source address. A phone is counted by its address, never more than the phones paired.
/// Memory only: after a restart of the app a phone counts again from its next connection.
public sealed class PhonesSeen
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    readonly Dictionary<string, DateTimeOffset> _last = new(); readonly object _gate = new();

    public void Observe(System.Text.Json.JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("connections", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        List<string>? sources = null;
        foreach (var c in list.EnumerateArray())
        {
            if (c.ValueKind != System.Text.Json.JsonValueKind.Object || !c.TryGetProperty("metadata", out var meta) || meta.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            if (!meta.TryGetProperty("type", out var type) || type.ValueKind != System.Text.Json.JsonValueKind.String || !(type.GetString() ?? "").EndsWith("/" + PhoneShare.InboundTag, StringComparison.Ordinal)) continue;
            if (meta.TryGetProperty("sourceIP", out var ip) && ip.ValueKind == System.Text.Json.JsonValueKind.String && ip.GetString() is { Length: > 0 } address) (sources ??= new()).Add(address);
        }
        if (sources is null) return;
        lock (_gate) { foreach (var s in sources) _last[s] = now; foreach (var old in _last.Where(kv => now - kv.Value > Window).Select(kv => kv.Key).ToList()) _last.Remove(old); }
    }

    /// Phones seen within the last 24 hours, at most `paired`.
    public int Count(DateTimeOffset now, int paired) { lock (_gate) return Math.Min(paired, _last.Count(kv => now - kv.Value <= Window)); }
}
