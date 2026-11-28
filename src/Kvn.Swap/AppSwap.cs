using System.Text;
using System.Text.Json;
namespace Kvn.Swap;

/// Where the update stands, kept in `<root>\update\journal.json`. `Phase`: staged (a verified new `app` waits in `update\stage`), swapped (it is in place, not confirmed yet), confirmed, rolledback (it did not start, the previous one is back), failed (the swap itself could not be done and was undone).
/// `BadVersion` is a version that was rolled back: the app does not offer it again.
public sealed record SwapJournal(string Phase, string Version, int Attempts = 0, string BadVersion = "");

public enum SwapOutcome { Nothing, Swapped, StillRunning, Launch, Confirmed, RolledBack, Failed }

/// The one place that replaces the program folder. It lives in its own tiny library because two programs use it: the launcher in the package root (the only thing that can swap, because a folder with a running exe cannot be renamed and the launcher is not inside it)
/// and the app (which stages and writes the journal). Layout of a package root: `ZapretKVN.exe` (launcher), `app\`, `update\` (journal, `stage\`, the `ok` marker), and the one previous generation `app.prev`. User data lives outside `app\` and is never touched.
/// No JSON reflection and no dependencies: the launcher is a trimmed single file.
public static class AppSwap
{
    public const string App = "app", Prev = "app.prev", Bad = "app.bad", UpdateDir = "update", StageDir = "stage", JournalName = "journal.json", OkName = "ok", LauncherName = "ZapretKVN.exe";
    public const int MaxUnconfirmedStarts = 3;

    public static string AppPath(string root) => Path.Combine(root, App);
    public static string StagePath(string root) => Path.Combine(root, UpdateDir, StageDir);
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
            return new SwapJournal(S("phase"), S("version"), attempts, S("bad_version"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// Written whole beside the journal and moved over it, so a crash never leaves half a file.
    public static void Write(string root, SwapJournal j)
    {
        Directory.CreateDirectory(Path.Combine(root, UpdateDir)); var path = JournalPath(root); var tmp = path + ".tmp";
        using (var s = File.Create(tmp)) using (var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true }))
        { w.WriteStartObject(); w.WriteString("phase", j.Phase); w.WriteString("version", j.Version); w.WriteNumber("attempts", j.Attempts); w.WriteString("bad_version", j.BadVersion); w.WriteEndObject(); }
        File.Move(tmp, path, true);
    }

    /// The new folder is built and verified in `update\stage`: record it so the launcher swaps it in.
    public static void MarkStaged(string root, string version) { var old = Read(root); Write(root, new SwapJournal("staged", version, 0, old?.BadVersion ?? "")); try { File.Delete(OkPath(root)); } catch (IOException) { } }

    /// The running app says it is healthy (it reached its window and stayed up): the swap is confirmed for the next launcher start.
    public static void WriteOk(string root, string version) { Directory.CreateDirectory(Path.Combine(root, UpdateDir)); File.WriteAllText(OkPath(root), version, new UTF8Encoding(false)); }

    public static bool IsBad(string root, string version) => Read(root) is { } j && j.BadVersion.Length > 0 && j.BadVersion == version;

    /// Called by the launcher before it starts the app. Never throws for a busy folder: that is `StillRunning` (the caller may wait and ask again).
    public static SwapOutcome Resolve(string root)
    {
        var j = Read(root); if (j is null) return SwapOutcome.Nothing;
        switch (j.Phase)
        {
            case "staged": return Swap(root, j);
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
        if (!TryDelete(prev)) return SwapOutcome.StillRunning;
        try { Directory.Move(app, prev); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SwapOutcome.StillRunning; }   // a folder with a running exe cannot be renamed: that is the check
        try { Directory.Move(stage, app); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { Directory.Move(prev, app); } catch (Exception) { } Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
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
}
