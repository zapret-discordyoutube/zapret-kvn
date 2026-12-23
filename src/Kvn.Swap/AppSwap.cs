using System.Text;
using System.Text.Json;
namespace Kvn.Swap;

/// Where the update stands, kept in `<root>\update\journal.json`. `Phase`: staged (the new files wait in `update\files` with their plan), swapped (they are in place, not confirmed yet), confirmed, rolledback (it did not start, the previous files are back),
/// failed (the apply could not be done; the working program was left as it was), idle. `BadVersion` is a version that was rolled back: the app does not offer it again.
public sealed record SwapJournal(string Phase, string Version, int Attempts = 0, string BadVersion = "", string ApplyAt = "");

public enum SwapOutcome { Nothing, Swapped, StillRunning, Launch, Confirmed, RolledBack, Failed }

/// One change of a file of `app\`: `add` (a path the old version did not have), `replace` (other content), `remove` (a path the new version no longer has). Paths are relative to `app\` with `/`.
public sealed record StagedOp(string Op, string Path);

/// What an apply does, written by the app when every new file is in `update\files` and verified against the signed list. `Files` are all paths of the new version, `Previous` all paths of the installed one (the ledger before and after).
public sealed record StagedPlan(string Version, IReadOnlyList<StagedOp> Ops, IReadOnlyList<string> Files, IReadOnlyList<string> Previous);

/// The update of a package root, FILE BY FILE (owner 2026-12-21: «нормальное обновление», «без удаления всей папки»; design: `docs/design/install-update-1.0.md`). Until 0.9.x the app built a full copy of the program in `update\stage` (hard links to the
/// running app's files, which made the folder undeletable while the app ran) and the launcher swapped whole folders. Now only the files that change are staged, the launcher moves each old file into `update\backup` and the new one into `app\`,
/// a confirmed start deletes the backup by name and a build that never confirms itself is put back file by file. Nothing here deletes a directory with anything in it.
/// Two programs use this library: the launcher in the package root (the only one that applies, because the app cannot replace its own loaded files) and the app (which stages and writes the journal). No JSON reflection and no dependencies: the launcher
/// is a trimmed single file.
public static class AppSwap
{
    public const string App = "app", UpdateDir = "update", FilesDir = "files", BackupDir = "backup", PlanName = "plan.json", JournalName = "journal.json", OkName = "ok", LauncherName = "ZapretKVN.exe", CompleteName = "stage.complete";
    /// The folders of the 0.9.x scheme: the previous generation, a rolled-back one, the full staging copy. A 1.0 launcher still confirms or rolls back a swap that a 0.9.x launcher made, then removes these file by file.
    public const string Prev = "app.prev", Bad = "app.bad", StageDir = "stage";
    public const int MaxUnconfirmedStarts = 3; public const string ApplyAtLogin = "login";
    const string AppExe = "ZapretKVN.exe";

    public static string AppPath(string root) => Path.Combine(root, App);
    public static string FilesPath(string root) => Path.Combine(root, UpdateDir, FilesDir);
    public static string BackupPath(string root) => Path.Combine(root, UpdateDir, BackupDir);
    public static string PlanPath(string root) => Path.Combine(root, UpdateDir, PlanName);
    /// Written only when every new file is in `update\files` AND verified against the signed list: the version it holds. A plan without it, or with another version, is never applied.
    public static string CompletePath(string root) => Path.Combine(root, UpdateDir, CompleteName);
    /// The full staging copy of 0.9.x (only cleaned up now).
    public static string StagePath(string root) => Path.Combine(root, UpdateDir, StageDir);
    static string JournalPath(string root) => Path.Combine(root, UpdateDir, JournalName);
    static string LedgerBeforePath(string root) => Path.Combine(root, UpdateDir, "ledger.before");
    /// Files at the root of a package that every version has besides the launcher (the uninstaller of a copy without a ledger names them too).
    public static readonly string[] KnownRootFiles = { LauncherName, "GUIDE-ru.md" };

    /// The person's own Zapret presets live in `app\zapret\presets` (the program's folder): when a whole `app\` of the 0.9.x scheme is about to go (its previous generation, or a per-user copy being moved), a preset that the new folder lacks is copied over
    /// first. Built-in presets are already there; nothing is overwritten.
    public static int RescueUserFiles(string fromApp, string toApp)
    {
        int n = 0; var from = Path.Combine(fromApp, "zapret", "presets"); var to = Path.Combine(toApp, "zapret", "presets"); if (!Directory.Exists(from)) return 0;
        foreach (var f in Directory.EnumerateFiles(from, "*.txt"))
        {
            var target = Path.Combine(to, Path.GetFileName(f)); if (File.Exists(target)) continue;
            try { Directory.CreateDirectory(to); File.Copy(f, target); n++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return n;
    }
    static string OkPath(string root) => Path.Combine(root, UpdateDir, OkName);
    static string Native(string rel) => rel.Replace('/', Path.DirectorySeparatorChar);

    /// The package root of a running app: the parent of `app\` when the launcher is beside it; null for a development run (then the updater works by installer only).
    public static string? RootOf(string appDirectory)
    {
        var dir = appDirectory.TrimEnd('\\', '/'); if (!string.Equals(Path.GetFileName(dir), App, StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetDirectoryName(dir); return root is not null && File.Exists(Path.Combine(root, LauncherName)) ? root : null;
    }

    // ---------- journal ----------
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

    // ---------- the plan ----------
    public static void WritePlan(string root, StagedPlan plan)
    {
        Directory.CreateDirectory(Path.Combine(root, UpdateDir)); var path = PlanPath(root); var tmp = path + ".tmp";
        using (var s = File.Create(tmp)) using (var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject(); w.WriteString("version", plan.Version);
            w.WriteStartArray("ops"); foreach (var op in plan.Ops) { w.WriteStartObject(); w.WriteString("op", op.Op); w.WriteString("path", op.Path); w.WriteEndObject(); } w.WriteEndArray();
            w.WriteStartArray("files"); foreach (var f in plan.Files) w.WriteStringValue(f); w.WriteEndArray();
            w.WriteStartArray("previous"); foreach (var f in plan.Previous) w.WriteStringValue(f); w.WriteEndArray();
            w.WriteEndObject();
        }
        File.Move(tmp, path, true);
    }

    public static StagedPlan? ReadPlan(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PlanPath(root), Encoding.UTF8)); var o = doc.RootElement;
            List<string> Strings(string n) => o.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();
            var ops = new List<StagedOp>();
            if (o.TryGetProperty("ops", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                {
                    string op = x.TryGetProperty("op", out var v1) ? v1.GetString() ?? "" : "", p = x.TryGetProperty("path", out var v2) ? v2.GetString() ?? "" : "";
                    if (op is "add" or "replace" or "remove" && p.Length > 0 && !p.Contains("..")) ops.Add(new StagedOp(op, p));
                }
            return new StagedPlan(o.TryGetProperty("version", out var ver) ? ver.GetString() ?? "" : "", ops, Strings("files"), Strings("previous"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// Every new file is in `update\files` and verified: record the plan so the launcher applies it.
    public static void MarkStaged(string root, StagedPlan plan, string applyAt = "")
    {
        WritePlan(root, plan); File.WriteAllText(CompletePath(root), plan.Version, new UTF8Encoding(false));
        var old = Read(root); Write(root, new SwapJournal("staged", plan.Version, 0, old?.BadVersion ?? "", applyAt)); try { File.Delete(OkPath(root)); } catch (IOException) { }
    }

    /// The running app says it is healthy (it reached its window and stayed up): the update is confirmed for the next launcher start.
    public static void WriteOk(string root, string version) { Directory.CreateDirectory(Path.Combine(root, UpdateDir)); File.WriteAllText(OkPath(root), version, new UTF8Encoding(false)); }

    public static bool IsBad(string root, string version) => Read(root) is { } j && j.BadVersion.Length > 0 && j.BadVersion == version;

    /// A new staging begins: whatever was staged before is no longer complete, so the claim «staged» is withdrawn FIRST (owner's PC 2026-11-29: a half-built stage was applied once and the app had no ZapretKVN.exe).
    public static void InvalidateStaged(string root)
    {
        try { File.Delete(CompletePath(root)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Read(root) is { Phase: "staged" } j) Write(root, j with { Phase = "idle" });
    }

    /// The program of `app\` is running: its exe cannot be opened exclusively. Nothing is moved then.
    public static bool IsRunning(string root)
    {
        var exe = Path.Combine(AppPath(root), AppExe); if (!File.Exists(exe)) return false;
        try { using var _ = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// The app folder has no program in it (an apply that went wrong, or files lost): bring the previous files back at once instead of waiting for three failed starts. True when a working program is there afterwards.
    public static bool Repair(string root)
    {
        string exe = Path.Combine(AppPath(root), AppExe);
        if (File.Exists(exe)) return true;
        var j = Read(root) ?? new SwapJournal("swapped", "");
        if (j.Phase == "swapped" && ReadPlan(root) is { } plan && plan.Version == j.Version) { RollbackFiles(root, j, plan); return File.Exists(exe); }
        if (File.Exists(Path.Combine(root, Prev, AppExe))) { RollbackLegacy(root, j); return File.Exists(exe); }
        return false;
    }

    /// The file the last `StillRunning` was about (a full path): the program itself, or a file that could not be moved.
    public static string Held { get; private set; } = "";
    static string WaitPath(string root) => Path.Combine(root, UpdateDir, "wait.txt");
    /// The launcher waited for the files of the program: how long, for which file, who held it. The new version writes it into its journal (`TakeWait`); on the owner's PC the swap of 2026-12-23 took 35 s and nothing said why.
    public static void NoteWait(string root, long milliseconds, string file, string holders)
    { try { File.WriteAllText(WaitPath(root), $"{milliseconds} мс, файл {Path.GetFileName(file)}, держал: {(holders.Length > 0 ? holders : "неизвестно")}"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    public static string TakeWait(string root)
    { try { var p = WaitPath(root); if (!File.Exists(p)) return ""; var t = File.ReadAllText(p).Trim(); File.Delete(p); return t; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }

    /// Called by the launcher before it starts the app. Never throws for a busy folder: that is `StillRunning` (the caller may wait and ask again).
    public static SwapOutcome Resolve(string root, bool loginStart = true)
    {
        var j = Read(root); if (j is null) return SwapOutcome.Nothing;
        switch (j.Phase)
        {
            case "staged": return j.ApplyAt == ApplyAtLogin && !loginStart ? SwapOutcome.Nothing : Apply(root, j);   // «при первой загрузке ПК»: only the start made by the sign-in (autostart) or by the app's own restart request applies it
            case "swapped":
            {
                string ok = ""; try { ok = File.ReadAllText(OkPath(root)).Trim(); } catch (IOException) { }
                var plan = ReadPlan(root) is { } p && p.Version == j.Version ? p : null;
                if (ok.Length > 0 && ok == j.Version)
                {
                    Write(root, j with { Phase = "confirmed", Attempts = 0 });
                    if (plan is not null) { OwnFiles.DeleteFiles(BackupPath(root), plan.Ops.Where(o => o.Op is "replace" or "remove").Select(o => o.Path)); OwnFiles.TryRemoveEmptyDir(BackupPath(root)); TryDeleteFile(PlanPath(root)); TryDeleteFile(LedgerBeforePath(root)); }
                    if (Directory.Exists(Path.Combine(root, Prev))) { RescueUserFiles(Path.Combine(root, Prev), AppPath(root)); OwnFiles.DeleteTree(Path.Combine(root, Prev), root); }   // the previous generation of a 0.9.x swap: the person's own presets come over first
                    return SwapOutcome.Confirmed;
                }
                if (j.Attempts + 1 < MaxUnconfirmedStarts) { Write(root, j with { Attempts = j.Attempts + 1 }); return SwapOutcome.Launch; }
                return plan is not null ? RollbackFiles(root, j, plan) : RollbackLegacy(root, j);
            }
            default: return SwapOutcome.Nothing;
        }
    }

    /// Every new file goes in, every replaced or removed one goes into `update\backup` under the same path. Moves on one volume are renames: one file at a time, each one whole. A file that cannot be moved (held by a process) undoes what was
    /// done and the launcher tries again; the working program is never left half-replaced.
    static SwapOutcome Apply(string root, SwapJournal j)
    {
        var plan = ReadPlan(root); string marker = ""; try { marker = File.ReadAllText(CompletePath(root)).Trim(); } catch (IOException) { }
        if (plan is null || plan.Version != j.Version || marker != j.Version) { Write(root, j with { Phase = "failed" }); TryDeleteFile(CompletePath(root)); return SwapOutcome.Failed; }
        if (!File.Exists(Path.Combine(AppPath(root), AppExe)) && !plan.Ops.Any(o => o.Op != "remove" && o.Path.Equals(AppExe, StringComparison.OrdinalIgnoreCase))) { Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
        // only a complete set of new files may go in: every added or replaced file is there, and the new version has its program
        if (plan.Ops.Any(o => o.Op != "remove" && !File.Exists(Path.Combine(FilesPath(root), Native(o.Path)))) || !plan.Files.Any(f => f.Equals(AppExe, StringComparison.OrdinalIgnoreCase)))
        { Write(root, j with { Phase = "failed" }); TryDeleteFile(CompletePath(root)); return SwapOutcome.Failed; }
        if (IsRunning(root)) { Held = Path.Combine(AppPath(root), AppExe); return SwapOutcome.StillRunning; }   // a running program cannot be replaced: that is the check
        // the ledger first, naming both versions: a crash in the middle leaves a list that names MORE than is there, never less. The list before is kept for a rollback.
        var before = OwnFiles.ReadLedger(root); if (before.Count == 0) before = Ledger(plan.Previous).ToList();
        File.WriteAllLines(LedgerBeforePath(root), before);
        OwnFiles.WriteLedger(root, before.Concat(Ledger(plan.Files)));
        var done = new List<StagedOp>();
        foreach (var op in plan.Ops)
        {
            string target = Path.Combine(AppPath(root), Native(op.Path)), backup = Path.Combine(BackupPath(root), Native(op.Path)), incoming = Path.Combine(FilesPath(root), Native(op.Path));
            try
            {
                var effective = op;
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!); TryDeleteFile(backup); File.Move(target, backup);
                    if (op.Op == "add") effective = op with { Op = "replace" };   // a stray file at a new path is kept in the backup too
                }
                if (op.Op != "remove") { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(incoming, target); }
                done.Add(effective);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Held = target; Undo(root, done); OwnFiles.WriteLedger(root, before); return SwapOutcome.StillRunning;
            }
        }
        WritePlan(root, plan with { Ops = done });   // what was really done is what a rollback undoes
        foreach (var op in done.Where(o => o.Op == "remove")) PruneEmptyParents(Path.Combine(AppPath(root), Native(op.Path)), AppPath(root));
        // everything the program owned before stays named (files outside app\, like the guide, and files the signed list does not carry), minus what this update removed, plus the new version's files
        var removed = new HashSet<string>(done.Where(o => o.Op == "remove").Select(o => App + "\\" + Native(o.Path)), StringComparer.OrdinalIgnoreCase);
        OwnFiles.WriteLedger(root, before.Where(p => !removed.Contains(p)).Concat(Ledger(plan.Files)));
        TryDeleteFile(CompletePath(root)); OwnFiles.TryRemoveEmptyDir(FilesPath(root));
        Write(root, j with { Phase = "swapped", Attempts = 0 }); return SwapOutcome.Swapped;
    }

    /// Puts back what an apply did, newest first: new files go back to `update\files`, the old ones come back from `update\backup`.
    static void Undo(string root, IReadOnlyList<StagedOp> done)
    {
        foreach (var op in done.Reverse())
        {
            string target = Path.Combine(AppPath(root), Native(op.Path)), backup = Path.Combine(BackupPath(root), Native(op.Path)), incoming = Path.Combine(FilesPath(root), Native(op.Path));
            try
            {
                if (op.Op != "remove" && File.Exists(target)) { Directory.CreateDirectory(Path.GetDirectoryName(incoming)!); TryDeleteFile(incoming); File.Move(target, incoming); }
                if (op.Op != "add" && File.Exists(backup)) { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(backup, target); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (op.Op == "add") PruneEmptyParents(target, AppPath(root));
            PruneEmptyParents(backup, BackupPath(root));
        }
    }

    static SwapOutcome RollbackFiles(string root, SwapJournal j, StagedPlan plan)
    {
        if (IsRunning(root)) return SwapOutcome.StillRunning;
        Undo(root, plan.Ops);
        OwnFiles.DeleteFiles(FilesPath(root), plan.Ops.Where(o => o.Op != "remove").Select(o => o.Path));   // the rejected version's files: named, deleted
        OwnFiles.TryRemoveEmptyDir(FilesPath(root)); OwnFiles.TryRemoveEmptyDir(BackupPath(root));
        var before = File.Exists(LedgerBeforePath(root)) ? File.ReadAllLines(LedgerBeforePath(root)).Where(l => l.Trim().Length > 0).ToList() : Ledger(plan.Previous).ToList();
        OwnFiles.WriteLedger(root, before); TryDeleteFile(PlanPath(root)); TryDeleteFile(LedgerBeforePath(root));
        Write(root, new SwapJournal("rolledback", j.Version, 0, j.Version)); return SwapOutcome.RolledBack;
    }

    /// A swap of the 0.9.x scheme (whole folders) that never confirmed itself: the folders are renamed back, as that launcher would have done; the rejected folder is then emptied file by file.
    static SwapOutcome RollbackLegacy(string root, SwapJournal j)
    {
        string app = AppPath(root), prev = Path.Combine(root, Prev), bad = Path.Combine(root, Bad);
        if (!Directory.Exists(prev)) { Write(root, j with { Phase = "failed" }); return SwapOutcome.Failed; }
        if (Directory.Exists(bad) && OwnFiles.DeleteTree(bad, root) > 0) return SwapOutcome.StillRunning;
        try { Directory.Move(app, bad); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SwapOutcome.StillRunning; }
        try { Directory.Move(prev, app); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { Directory.Move(bad, app); } catch (Exception) { } return SwapOutcome.Failed; }
        OwnFiles.DeleteTree(bad, root);
        Write(root, new SwapJournal("rolledback", j.Version, 0, j.Version)); return SwapOutcome.RolledBack;
    }

    /// The ledger lines of a package root whose `app\` holds these files.
    public static IEnumerable<string> Ledger(IEnumerable<string> appFiles) => appFiles.Select(f => App + "\\" + Native(f).TrimStart('\\')).Prepend(LauncherName);

    /// A copy laid out as a package but without a ledger (a portable zip, a copy that reached 1.0 through the 0.9.x updater): the files of `app\` and the launcher are the program's by construction, so they make the first ledger.
    public static void EnsureLedger(string root)
    {
        if (File.Exists(OwnFiles.LedgerPath(root)) || !Directory.Exists(AppPath(root))) return;
        var files = Directory.EnumerateFiles(AppPath(root), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(AppPath(root), f).Replace('\\', '/'));
        OwnFiles.WriteLedger(root, Ledger(files).Concat(KnownRootFiles.Where(f => File.Exists(Path.Combine(root, f)))));
    }

    /// Leftovers that no running code holds: the 0.9.x staging copy and its moved-aside folders, the neighbours' work folder, a rejected 0.9.x folder, and (once an update is confirmed or abandoned) the backup. File by file, at the START of the launcher,
    /// when nothing of the app is loaded. A plan that waits to be applied or confirmed is never touched.
    public static void CleanLeftovers(string root)
    {
        try
        {
            var j = Read(root); var update = Path.Combine(root, UpdateDir); if (!Directory.Exists(update) && !Directory.Exists(Path.Combine(root, Bad))) return;
            OwnFiles.DeleteTree(StagePath(root), root); OwnFiles.DeleteTree(Path.Combine(update, "peer-work"), root);
            if (Directory.Exists(update)) foreach (var d in Directory.GetDirectories(update, StageDir + ".old-*")) OwnFiles.DeleteTree(d, root);
            OwnFiles.DeleteTree(Path.Combine(root, Bad), root);
            if (j is null || j.Phase is not ("staged" or "swapped")) { OwnFiles.DeleteTree(BackupPath(root), root); OwnFiles.DeleteTree(Path.Combine(root, Prev), root); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void PruneEmptyParents(string file, string stopAt) { for (var d = Path.GetDirectoryName(file); d is not null && OwnFiles.IsUnder(d, stopAt); d = Path.GetDirectoryName(d)) if (!OwnFiles.TryRemoveEmptyDir(d)) break; }
    static void TryDeleteFile(string path) => OwnFiles.TryDeleteFile(path);

    /// The launcher (`ZapretKVN.exe` at the package root) is outside `app\`, so it used to stay as it was installed. A build carries its own launcher inside the signed pack (`app\launcher\ZapretKVN.exe`); the app, running from `app\`, compares it
    /// with the one at the root and replaces it by renames (a running exe can be renamed, so the launcher need not be closed): the old one is moved aside, the new one moved in, and any failure puts the old one back. Returns true when replaced.
    public static bool RefreshLauncher(string root)
    {
        var fresh = Path.Combine(root, App, "launcher", LauncherName); var current = Path.Combine(root, LauncherName);
        var staged = current + ".new"; var aside = current + ".old"; TryDeleteFile(aside); TryDeleteFile(staged);   // a leftover of an earlier refresh (the old launcher was still running then)
        if (!File.Exists(fresh) || !File.Exists(current) || Sha(fresh) == Sha(current)) return false;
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
