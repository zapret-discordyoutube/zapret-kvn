namespace Kvn.Slots;

/// A program the person added on the page «Сервисы» (owner 2026-12-25, a person's wish: «любое приложение на ПК через нужный мне сервер»): `Exe` is the file name as Windows writes it, the routes match it exactly.
public sealed record OwnApp(string Id, string Title, string Exe);

/// The rules of the person's own programs: each becomes a service like the built-in ones, with a program name and nothing else to match.
public static class OwnApps
{
    public const string Prefix = "own-", Group = "Мои приложения";
    /// Programs of this app and of Windows itself: a route of their own would cut the tunnel or the system off.
    static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase) { "ZapretKVN.exe", "sing-box.exe", "xray.exe", "hysteria.exe", "naive.exe", "zapret-amnezia.exe", "winws.exe", "winws2.exe", "svchost.exe", "System", "lsass.exe", "services.exe", "wininit.exe", "winlogon.exe", "csrss.exe", "smss.exe" };

    /// Programs of torrents: their traffic never goes through a server (owner 2026-12-25), the shipped template sends exactly these directly. A server of their own would only be a promise that is not kept, or a torrent on the server.
    static readonly HashSet<string> Torrents = new(StringComparer.OrdinalIgnoreCase) { "qbittorrent.exe", "utorrent.exe", "bittorrent.exe", "deluge.exe", "transmission-qt.exe", "tixati.exe", "vuze.exe", "biglybt.exe", "bitcomet.exe", "webtorrent.exe", "FrostWire.exe" };

    /// The same program always gets the same id, so a server pinned for it is found again after it was removed and added.
    public static string IdOf(string exe)
    {
        var lower = exe.ToLowerInvariant(); var name = lower.EndsWith(".exe", StringComparison.Ordinal) ? lower[..^4] : lower;
        var slug = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-'); if (slug.Length > 24) slug = slug[..24];
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(lower))).ToLowerInvariant()[..6]; return Prefix + (slug.Length > 0 ? slug + "-" : "") + hash;
    }

    /// Why this file cannot be added, in words; empty = it can.
    public static string Obstacle(string exe, IEnumerable<OwnApp> have) =>
        !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? "Нужен файл программы .exe"
        : Refused.Contains(exe) ? "Это служебная программа, её трафик должен идти как обычно"
        : Torrents.Contains(exe) ? "Торрент-программы всегда идут мимо VPN, свой сервер им не назначить"
        : have.Any(a => a.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) ? "Эта программа уже добавлена"
        : SlotCatalog.BuiltIn.FirstOrDefault(s => s.ProcessNames.Contains(exe, StringComparer.OrdinalIgnoreCase)) is { } known ? $"Эта программа уже есть в готовых настройках: «{known.Title}»" : "";

    public static SlotSpec SpecOf(OwnApp app) => new(app.Id, app.Title, Array.Empty<string>(), new[] { app.Exe }, Array.Empty<string>(), app.Exe, Group, ServiceMode.Own);

    /// The built-in services first: a site that has a service of its own (YouTube in a browser) goes the way of that service, the rest of the program the way chosen here.
    public static IReadOnlyList<SlotSpec> Catalog(IEnumerable<OwnApp> apps) => SlotCatalog.BuiltIn.Concat(apps.Select(SpecOf)).ToList();
}
