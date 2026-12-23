namespace Kvn.Services.Subscriptions;

/// The name a subscription is SHOWN under in the server list. Folders, sorting and the «Подписка» column all work on this text, so two subscriptions that happen to carry the same name used to fall into ONE
/// folder and one of them vanished from the list (owner 2026-12-02: two «vpnbot-xray», his own and a two-line test one, showed as one folder of 1482). The first subscription of a name keeps it; every later one with the
/// same name (compared without regard to case and surrounding blanks) gets « (2)», « (3)», … in the order of the library, which does not change when servers are refreshed. The stored names are not touched.
public static class SubscriptionLabels
{
    /// The name a subscription used to get when nobody named it.
    public const string Generic = "Подписка";

    /// The name of a subscription its provider did not name: its protocols by count, «Hysteria2», «VLESS · Hysteria2», the first three and «+N»
    /// (owner 2026-12-16: «подписка просто пишется подпиской, по умолчанию давай писать название протокола»). No servers: «Подписка».
    public static string DefaultName(IEnumerable<string> schemes)
    {
        var ranked = schemes.Select(Family).Where(f => f.Length > 0).GroupBy(f => f).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        if (ranked.Count == 0) return Generic;
        var shown = string.Join(" · ", ranked.Take(3));
        return ranked.Count > 3 ? $"{shown} · +{ranked.Count - 3}" : shown;
    }

    /// The protocol family of a link scheme, named as the server table names it (without transport and disguise).
    public static string Family(string scheme) => (scheme ?? "").Trim().ToLowerInvariant() switch
    {
        "" => "", "vless" => "VLESS", "vmess" => "VMess", "trojan" => "Trojan", "hy2" or "hysteria2" => "Hysteria2", "hysteria" => "Hysteria",
        "wireguard" or "wg" => "WireGuard", "awg" or "amneziawg" => "AmneziaWG", "ss" or "shadowsocks" => "Shadowsocks", "tuic" => "TUIC",
        "naive" or "naive+https" => "NaiveProxy", "socks" or "socks5" => "SOCKS", "http" or "https" => "HTTP", "anytls" => "AnyTLS", var s => s,
    };

    public static IReadOnlyDictionary<string, string> Unique(IEnumerable<(string Id, string Name)> subscriptions)
    {
        var shown = new Dictionary<string, string>(); var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var list = subscriptions.ToList();
        foreach (var (_, name) in list) taken.Add(name.Trim());   // every real name is taken, so a suffix never lands on another subscription's own name
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in list)
        {
            var plain = name.Trim(); string label = plain; int copy = Math.Max(1, seen.GetValueOrDefault(plain));
            if (used.Contains(plain)) { do { copy++; label = $"{plain} ({copy})"; } while (used.Contains(label) || taken.Contains(label)); }
            seen[plain] = copy; used.Add(label); shown[id] = label;
        }
        return shown;
    }
}
