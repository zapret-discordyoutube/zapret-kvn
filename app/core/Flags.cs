namespace Kvn.Core;
/// Real flag images (flagcdn.com / flag-icons set, bundled under flags\xx.png). Windows does not draw emoji flags.
public static class Flags
{
    static readonly Dictionary<string, string?> Cache = new();
    public static string? File(string cc)
    {
        cc = (cc ?? "").Trim().ToLowerInvariant(); if (cc.Length != 2) return null;
        lock (Cache) { if (!Cache.TryGetValue(cc, out var p)) { var f = Path.Combine(AppContext.BaseDirectory, "flags", cc + ".png"); p = System.IO.File.Exists(f) ? f : null; Cache[cc] = p; } return p; }
    }
}
