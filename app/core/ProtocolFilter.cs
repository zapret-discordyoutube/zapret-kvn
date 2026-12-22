namespace Kvn.Core;

/// The protocol list of the servers page (owner 2026-12-22: NaiveProxy was hidden under «Прочие»). One table: the names shown and what each of them holds, so a new protocol is one line and «Прочие» is always what no
/// other line took. The label of a server may say more than its protocol («VLESS WS TLS», «Hysteria2 Gecko»): the first word decides.
public static class ProtocolFilter
{
    static readonly (string Name, string[] Families)[] Lines =
    {
        ("VLESS", new[] { "VLESS" }), ("Hysteria2", new[] { "Hysteria2" }), ("NaiveProxy", new[] { "NaiveProxy" }), ("VMess / Trojan", new[] { "VMess", "Trojan" }), ("WireGuard", new[] { "WireGuard", "AmneziaWG" }),
    };
    public const string All = "Все протоколы", Other = "Прочие";
    public static readonly string[] Names = new[] { All }.Concat(Lines.Select(l => l.Name)).Append(Other).ToArray();

    /// Whether a server with this label is shown under line `index` of `Names`.
    public static bool Matches(int index, string label)
    {
        if (index <= 0 || index >= Names.Length) return true;
        var family = (label ?? "").Split(' ', 2)[0]; int line = Array.FindIndex(Lines, l => l.Families.Contains(family, StringComparer.OrdinalIgnoreCase));
        return line < 0 ? index == Names.Length - 1 : index == line + 1;
    }
}
