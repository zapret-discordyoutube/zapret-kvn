using System.Text.Json;
namespace Kvn.Services.Updates;

/// What one update attempt tells the statistics server afterwards, kept in files so that a restart in the middle loses nothing (the old app does the same: `auto_update.py`).
/// Success: `prev` (the version it came from), `took` (seconds from the start of the update to the first run of the new version), `via` (`files`: this app updates by files) and `dl` (KiB that had to be fetched).
/// Failure: `fail` (the version that did not stay) and `why` (a short code the server accepts: lowercase letters and digits, at most 16). Delivered once.
public static class UpdateReports
{
    public sealed record Attempt(string Version, string From, double StartedAt, string Via, long DlKib);
    const string AttemptFile = "update-attempt.json", PendingFile = "update-report.json"; const double MaxTookSeconds = 7 * 24 * 3600;
    static string Path(string dir, string name) => System.IO.Path.Combine(dir, name);
    static double Now(DateTime? now) => new DateTimeOffset(now ?? DateTime.UtcNow).ToUnixTimeMilliseconds() / 1000.0;

    /// Staging of `version` starts (the app now runs `from`): the clock of «took» starts here.
    public static void Begin(string dir, string version, string from, long fetchBytes, DateTime? now = null)
    {
        try { Directory.CreateDirectory(dir); File.WriteAllText(Path(dir, AttemptFile), JsonSerializer.Serialize(new Attempt(version, from, Now(now), "files", Math.Max(0, fetchBytes / 1024)))); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// The first run after an update attempt: turns the record into a report (or none). `isBad` says whether the launcher rolled the version back.
    public static void OnStart(string dir, string running, Func<string, bool> isBad, DateTime? now = null)
    {
        Attempt? a; try { var f = Path(dir, AttemptFile); if (!File.Exists(f)) return; a = JsonSerializer.Deserialize<Attempt>(File.ReadAllText(f)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return; }
        if (a is null || a.Version.Length == 0) { Drop(dir, AttemptFile); return; }
        var report = new Dictionary<string, string>();
        if (ReleaseManifest.CompareVersions(running, a.Version) >= 0 && ReleaseManifest.CompareVersions(running, a.From) > 0)
        {
            report["prev"] = a.From; var took = Now(now) - a.StartedAt; if (a.StartedAt > 0 && took >= 0 && took <= MaxTookSeconds) report["took"] = ((long)took).ToString();
            if (a.Via.Length > 0) { report["via"] = a.Via; report["dl"] = a.DlKib.ToString(); }
        }
        else if (isBad(a.Version)) { report["fail"] = a.Version; report["why"] = "swap"; }
        else return;   // staged but not applied yet (the person has not restarted): the record stays
        Drop(dir, AttemptFile); try { File.WriteAllText(Path(dir, PendingFile), JsonSerializer.Serialize(report)); } catch (IOException) { }
    }

    public static IReadOnlyDictionary<string, string> Pending(string dir)
    {
        try { var f = Path(dir, PendingFile); return File.Exists(f) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f)) ?? new() : new Dictionary<string, string>(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Dictionary<string, string>(); }
    }
    public static void Delivered(string dir) => Drop(dir, PendingFile);
    static void Drop(string dir, string name) { try { File.Delete(Path(dir, name)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
