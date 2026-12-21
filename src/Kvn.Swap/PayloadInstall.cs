using System.IO.Compression;
using System.Security.Cryptography;
namespace Kvn.Swap;

/// The installer's copy step (owner 2026-12-21: «установка поверх без удаления»; `docs/design/install-update-1.0.md`): the payload zip is laid over the folder FILE BY FILE. A file already there with the same size and SHA-256 is left alone; a different
/// one is written beside itself (`name.kvn-new`) and moved over the old one; a file the old ledger names and the new payload does not is deleted by its name. The `app\` folder is never deleted, and nothing that is not the program's is touched (the
/// 0.9.x installer deleted `app\` whole first). User data (`%APPDATA%`, a portable `data\`) is outside all of this.
public static class PayloadInstall
{
    public sealed record Result(int Written, int Same, int Removed, IReadOnlyList<string> Files, IReadOnlyList<string> NotRemoved);

    /// `zip`: the payload (the package root: `ZapretKVN.exe`, `app\...`; a `data/` entry is for the portable build and never installed).
    public static Result Install(string dir, ZipArchive zip, IProgress<(int Percent, string Text)>? progress = null)
    {
        Directory.CreateDirectory(dir); var root = Path.GetFullPath(dir);
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase) && !e.FullName.Equals(OwnFiles.LedgerName, StringComparison.OrdinalIgnoreCase))
            .Select(e => (Entry: e, Rel: e.FullName.Replace('/', '\\'))).Where(x => OwnFiles.IsUnder(Path.Combine(root, x.Rel), root)).ToList();
        var newPaths = entries.Select(x => x.Rel).ToList(); var old = OwnFiles.ReadLedger(root);
        OwnFiles.WriteLedger(root, old.Concat(newPaths));   // first: a crash in the middle leaves a list that names more than is there, never less
        long total = Math.Max(1, entries.Sum(x => x.Entry.Length)), done = 0; int written = 0, same = 0;
        foreach (var (entry, rel) in entries)
        {
            var target = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (IsSame(target, entry)) same++;
            else
            {
                var fresh = target + ".kvn-new"; OwnFiles.TryDeleteFile(fresh);
                using (var src = entry.Open()) using (var dst = File.Create(fresh)) src.CopyTo(dst);
                File.SetLastWriteTime(fresh, entry.LastWriteTime.DateTime);
                MoveOver(fresh, target); written++;
            }
            done += entry.Length; progress?.Report((5 + (int)(85.0 * done / total), "Копирование файлов…"));
        }
        // what the old version had and the new one does not: by name, never more
        var gone = old.Where(p => !p.Equals(OwnFiles.LedgerName, StringComparison.OrdinalIgnoreCase) && !newPaths.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        var stuck = OwnFiles.DeleteFiles(root, gone);
        OwnFiles.WriteLedger(root, newPaths);
        ResetUpdate(root);
        return new Result(written, same, gone.Count - stuck.Count, newPaths, stuck);
    }

    /// A staged or half-applied update of the copy that was there is obsolete after an install: its plan, its files, its backup and the folders of the 0.9.x scheme go (file by file), the journal starts clean.
    public static void ResetUpdate(string root)
    {
        AppSwap.InvalidateStaged(root);
        OwnFiles.TryDeleteFile(AppSwap.PlanPath(root)); OwnFiles.TryDeleteFile(Path.Combine(root, AppSwap.UpdateDir, AppSwap.OkName));
        foreach (var d in new[] { AppSwap.FilesPath(root), AppSwap.BackupPath(root), AppSwap.StagePath(root), Path.Combine(root, AppSwap.UpdateDir, "peer-work"), Path.Combine(root, AppSwap.Prev), Path.Combine(root, AppSwap.Bad) }) OwnFiles.DeleteTree(d, root);
        if (Directory.Exists(Path.Combine(root, AppSwap.UpdateDir))) AppSwap.Write(root, new SwapJournal("idle", ""));
    }

    static bool IsSame(string target, ZipArchiveEntry entry)
    {
        try
        {
            if (!File.Exists(target) || new FileInfo(target).Length != entry.Length) return false;
            using var a = File.OpenRead(target); using var b = entry.Open();
            return SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    /// The new file replaces the old one in one move; a file held for a moment (an antivirus scan) gets a few more tries.
    static void MoveOver(string fresh, string target)
    {
        for (int i = 0; ; i++)
        {
            try { var a = File.Exists(target) ? File.GetAttributes(target) : (FileAttributes)0; if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(target, a & ~FileAttributes.ReadOnly); File.Move(fresh, target, true); return; }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && i < 10) { Thread.Sleep(300); }
        }
    }
}
