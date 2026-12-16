namespace Kvn.Services.Updates;

/// The old (Python, 0.8.x) app kept the pieces of every release it downloaded in `<data>/runtime/app_update/store-<version>` and never removed one: a person
/// who came to this app through the bridge still carries them in the same data folder (owner 2026-12-17: 91 folders, more than 6 GB). This app never reads them
/// (its own update keeps only `app` and `app.prev`), so at start the newest <see cref="Keep"/> stay (owner: «ограничьте хранение хотя бы 10 версиями») and the
/// rest go. A folder that cannot be removed now (a file held open) stays for the next start; nothing outside `store-*` is touched.
public static class LegacyStorePrune
{
    public const int Keep = 10;
    public const string Folder = "app_update", Prefix = "store-";

    public sealed record Result(int Removed, long FreedBytes, int Kept, int Failed);

    public static Result Run(string dataDirectory, int keep = Keep)
    {
        var root = Path.Combine(dataDirectory, "runtime", Folder);
        if (!Directory.Exists(root)) return new Result(0, 0, 0, 0);
        DirectoryInfo[] stores;
        try { stores = new DirectoryInfo(root).GetDirectories(Prefix + "*"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Result(0, 0, 0, 0); }
        // Newest first by the version in the name ("store-0.8.146" after "store-0.8.99"); a name without a version sorts last, by its date.
        var ordered = stores.OrderByDescending(d => VersionOf(d.Name) ?? new Version(0, 0)).ThenByDescending(d => d.LastWriteTimeUtc).ToList();
        int removed = 0, failed = 0; long freed = 0;
        foreach (var store in ordered.Skip(Math.Max(0, keep)))
        {
            var size = SizeOf(store);
            try { store.Delete(true); removed++; freed += size; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        }
        return new Result(removed, freed, Math.Min(ordered.Count, Math.Max(0, keep)), failed);
    }

    /// "store-0.8.28" → 0.8.28; a suffix after the numbers ("-dev3") is ignored; no numbers → null.
    public static Version? VersionOf(string name)
    {
        if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var digits = new string(name[Prefix.Length..].TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var v) ? v : null;
    }

    static long SizeOf(DirectoryInfo dir)
    {
        try { return dir.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch (IOException) { return 0L; } }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
