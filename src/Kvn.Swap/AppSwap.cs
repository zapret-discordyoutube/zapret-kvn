using System.Text;
using System.Text.Json;
namespace Kvn.Swap;

/// Where the update stands, kept in `<root>\update\journal.json`. `Phase`: staged (a verified new `app` waits in `update\stage`), swapped (it is in place, not confirmed yet), confirmed, rolledback (it did not start, the previous one is back), failed (the swap itself could not be done and was undone).
/// `BadVersion` is a version that was rolled back: the app does not offer it again.
public sealed record SwapJournal(string Phase, string Version, int Attempts = 0, string BadVersion = "", string ApplyAt = "");

public enum SwapOutcome { Nothing, Swapped, StillRunning, Launch, Confirmed, RolledBack, Failed }

/// The one place that replaces the program folder. It lives in its own tiny library because two programs use it: the launcher in the package root (the only thing that can swap, because a folder with a running exe cannot be renamed and the launcher is not inside it)
/// and the app (which stages and writes the journal). Layout of a package root: `ZapretKVN.exe` (launcher), `app\`, `update\` (journal, `stage\`, the `ok` marker), and the one previous generation `app.prev`. User data lives outside `app\` and is never touched.
/// No JSON reflection and no dependencies: the launcher is a trimmed single file.
public static class AppSwap
{
    public const string App = "app", Prev = "app.prev", Bad = "app.bad", UpdateDir = "update", StageDir = "stage", JournalName = "journal.json", OkName = "ok", LauncherName = "ZapretKVN.exe";
    public const int MaxUnconfirmedStarts = 3; public const string CompleteName = "stage.complete"; public const string ApplyAtLogin = "login";

    public static string AppPath(string root) => Path.Combine(root, App);
    /// Written only when the staged folder has been built AND verified against the signed list: the version it holds. A staged folder without it, or with another version, is never swapped in.
    public static string CompletePath(string root) => Path.Combine(root, UpdateDir, CompleteName);
    public static string StagePath(string root) => Path.Combine(root, UpdateDir, StageDir);

    /// A stale `update\stage` (left by an aborted staging) is removed at the START of the launcher, when no file of the app is loaded: while the app runs, the hard links in it to its own loaded DLLs can be neither deleted nor renamed
    /// (found on the owner's PC 2026-12-02: no update could be prepared any more). A folder that waits to be applied (journal phase `staged`) is never touched; the caller does not call this while the app runs.
    public static void CleanStaleStage(string root)
    {
        try
        {
            var stage = StagePath(root); if (!Directory.Exists(stage) || Read(root) is { Phase: "staged" }) return;
            try { Directory.Delete(stage, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Directory.Move(stage, stage + ".old-" + Guid.NewGuid().ToString("N")[..8]);   // a folder that cannot be deleted may still be moved out of the way; `CleanLeftovers` deletes it later
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    static string JournalPath(string root) => Path.Combine(root, UpdateDir, JournalName);
    static string OkPath(string root) => Path.Combine(root, UpdateDir, OkName);

    /// The package root of a running app: the parent of `app\` when the launcher is beside it; null for a development run (then the updater works by installer only).
    public static string? RootOf(string appDirectory)
    {
        var dir = appDirectory.TrimEnd('\\', '/'); if (!string.Equals(Path.GetFileName(dir), App, StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetDirectoryName(dir); return root is not null && File.Exists(Path.Combine(root, LauncherName)) ? root : null;
    }

    public static SwapJournal? Read(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(JournalPath(root), Encoding.UTF8)); var o = doc.RootElement;
            string S(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            int attempts = o.TryGetProperty("attempts", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out var n) ? n : 0;
            return new SwapJournal(S("phase"), S("version"), attempts, S("bad_version"), S("apply_at"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// Written whole beside the journal and moved over it, so a crash never leaves half a file.
    public static void Write(string root, SwapJournal j)
    {
        Directory.CreateDirectory(Path.Combine(root, UpdateDir)); var path = JournalPath(root); var tmp = path + ".tmp";
        using (var s = File.Create(tmp)) using (var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true }))
        { w.WriteStartObject(); w.WriteString("phase", j.Phase); w.WriteString("version", j.Version); w.WriteNumber("attempts", j.Attempts); w.WriteString("bad_version", j.BadVersion); w.WriteString("apply_at", j.ApplyAt); w.WriteEndObject(); }
        File.Move(tmp, path, true);
    }

    /// The new folder is built and verified in `update\stage`: record it so the launcher swaps it in.
    public static void MarkStaged(string root, string version, string applyAt = "") { Directory.CreateDirectory(Path.Combine(root, UpdateDir)); File.WriteAllText(CompletePath(root), version, new UTF8Encoding(false)); var old = Read(root); Write(root, new SwapJournal("staged", version, 0, old?.BadVersion ?? "", applyAt)); try { File.Delete(OkPath(root)); } catch (IOException) { } }

    /// The running app says it is healthy (it reached its window and stayed up): the swap is confirmed for the next launcher start.
    public static void WriteOk(string root, string version) { Directory.CreateDirectory(Path.Combine(root, UpdateDir)); File.WriteAllText(OkPath(root), version, new UTF8Encoding(false)); }

    public static bool IsBad(string root, string version) => Read(root) is { } j && j.BadVersion.Length > 0 && j.BadVersion == version;

    /// A new staging begins: whatever was staged before is no longer a complete folder (it is about to be deleted and rebuilt), so the claim «staged» is withdrawn FIRST. Found on the owner's PC (2026-11-29): a second staging failed halfway, the journal still said
    /// «staged» over a folder with 101 of 929 files, the launcher swapped it in and the app had no ZapretKVN.exe.
    public static void InvalidateStaged(string root)
    {
        try { File.Delete(CompletePath(root)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Read(root) is { Phase: "staged" } j) Write(root, j with { Phase = "idle" });
    }

    /// The app folder has no program in it (a swap that went wrong, or files lost): bring the previous generation back at once instead of waiting for three failed starts. True when a working folder is there afterwards.
    public static bool Repair(string root)
    {
        string exe = Path.Combine(AppPath(root), LauncherNameOfApp);
        if (File.Exists(exe)) return true;
        var prevExe = Path.Combine(root, Prev, LauncherNameOfApp); if (!File.Exists(prevExe)) return false;
        var j = Read(root) ?? new SwapJournal("swapped", ""); Rollback(root, j); return File.Exists(exe);
    }
    const string LauncherNameOfApp = "ZapretKVN.exe";

    /// Called by the launcher before it starts the app. Never throws for a busy folder: that is `StillRunning` (the caller may wait and ask again).
    public static SwapOutcome Resolve(string root, bool loginStart = true)
    {
        var j = Read(root); if (j is null) return SwapOutcome.Nothing;
        switch (j.Phase)
        {
            case "staged": return j.ApplyAt == ApplyAtLogin && !loginStart ? SwapOutcome.Nothing : Swap(root, j);   // «при первой загрузке ПК»: only the start made by the sign-in (autostart) or by the app's own restart request applies it
            case "swapped":
            {
                string ok = ""; try { ok = File.ReadAllText(OkPath(root)).Trim(); } catch (IOException) { }
                if (ok.Length > 0 && ok == j.Version) { Write(root, j with { Phase = "confirmed", Attempts = 0 }); TryDelete(Path.Combine(root, Prev)); return SwapOutcome.Confirmed; }
                if (j.Attempts + 1 < MaxUnconfirmedStarts) { Write(root, j with { Attempts = j.Attempts + 1 }); return SwapOutcome.Launch; }
                return Rollback(root, j);
            }
            default: return SwapOutcome.Nothing;
        }
    }

    static SwapOutcome Swap(string root, SwapJournal j)
    {
        string app = AppPath(root), prev = Path.Combine(root, Prev), stage = StagePath(root);
        if (!Directory.Exists(stage) || !Directory.Exists(app)) { Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
        // only a folder that was verified whole may replace the working one: the marker names this version and the program is in it
        string marker = ""; try { marker = File.ReadAllText(CompletePath(root)).Trim(); } catch (IOException) { }
        if (marker != j.Version || !File.Exists(Path.Combine(stage, LauncherNameOfApp))) { Write(root, j with { Phase = "failed" }); TryDelete(stage); return SwapOutcome.Failed; }
        if (!TryDelete(prev)) return SwapOutcome.StillRunning;
        try { Directory.Move(app, prev); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SwapOutcome.StillRunning; }   // a folder with a running exe cannot be renamed: that is the check
        try { Directory.Move(stage, app); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { Directory.Move(prev, app); } catch (Exception) { } Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
        try { File.Delete(CompletePath(root)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Write(root, j with { Phase = "swapped", Attempts = 0 }); return SwapOutcome.Swapped;
    }

    static SwapOutcome Rollback(string root, SwapJournal j)
    {
        string app = AppPath(root), prev = Path.Combine(root, Prev), bad = Path.Combine(root, Bad);
        if (!Directory.Exists(prev)) { Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
        if (!TryDelete(bad)) return SwapOutcome.StillRunning;
        try { Directory.Move(app, bad); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SwapOutcome.StillRunning; }
        try { Directory.Move(prev, app); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { Directory.Move(bad, app); } catch (Exception) { } return SwapOutcome.Failed; }
        Write(root, new SwapJournal("rolledback", j.Version, 0, j.Version)); return SwapOutcome.RolledBack;
    }

    static bool TryDelete(string dir) { if (!Directory.Exists(dir)) return true; try { Directory.Delete(dir, true); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }

    /// The launcher (`ZapretKVN.exe` at the package root) is outside the folder that an update swaps, so it used to stay as it was installed (an old icon, old fixes). A build now carries its own launcher inside the signed pack
    /// (`app\launcher\ZapretKVN.exe`); the app, running from `app\`, compares it with the one at the root and replaces it by renames (a running exe can be renamed, so the launcher need not be closed): the old one is moved aside, the new one moved in,
    /// and any failure puts the old one back. Returns true when the launcher was replaced.
    public static bool RefreshLauncher(string root)
    {
        var fresh = Path.Combine(root, App, "launcher", LauncherName); var current = Path.Combine(root, LauncherName);
        if (!File.Exists(fresh) || !File.Exists(current) || Sha(fresh) == Sha(current)) return false;
        var staged = current + ".new"; var aside = current + ".old";
        try
        {
            File.Copy(fresh, staged, true); if (File.Exists(aside)) File.Delete(aside);
            File.Move(current, aside); File.Move(staged, current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { if (!File.Exists(current) && File.Exists(aside)) File.Move(aside, current); if (File.Exists(staged)) File.Delete(staged); } catch (Exception) { }
            return false;
        }
        try { File.Delete(aside); } catch (Exception) { }   // a copy that is still running keeps it: it goes at the next start
        return true;
    }
    static string Sha(string file) { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)); }
}
