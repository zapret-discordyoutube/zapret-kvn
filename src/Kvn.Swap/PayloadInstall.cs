using System.IO.Compression;
namespace Kvn.Swap;

/// The installer's copy step (owner 2026-12-21: «установка поверх без удаления»; `docs/design/install-update-1.0.md`): the payload zip is laid over the folder FILE BY FILE. A file already there with the same size and SHA-256 is left alone; a different
/// one is written beside itself (`name.kvn-new`) and moved over the old one; a file the old ledger names and the new payload does not is deleted by its name. The `app\` folder is never deleted, and nothing that is not the program's is touched (the
/// 0.9.x installer deleted `app\` whole first). User data (`%APPDATA%`, a portable `data\`) is outside all of this.
public static class PayloadInstall
{
    public sealed record Result(int Written, int Same, int Removed, IReadOnlyList<string> Files, IReadOnlyList<string> NotRemoved);

    /// One file of the payload: its place under the package root, its length and time, and its bytes (read once, in order: a compressed stream cannot go back).
    public sealed record PayloadFile(string Rel, long Length, DateTime Modified, Func<Stream> Open, string? Sha256 = null);

    /// `zip`: the payload (the package root: `ZapretKVN.exe`, `app\...`; a `data/` entry is for the portable build and never installed).
    public static Result Install(string dir, ZipArchive zip, IProgress<(int Percent, string Text)>? progress = null)
    {
        var files = zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => new PayloadFile(e.FullName, e.Length, e.LastWriteTime.DateTime, e.Open)).ToList();
        return Install(dir, files.Select(f => f.Rel).ToList(), files, files.Sum(f => f.Length), progress);
    }

    /// The installer's own payload (owner 2026-12-21: «размер пакета жирный», «сделай сжатие»; `PayloadPack`), read once from start to end; every file is checked against its SHA-256.
    public static Result InstallPacked(string dir, Stream packed, IProgress<(int Percent, string Text)>? progress = null)
    {
        var (names, bytes, files) = PayloadPack.Read(packed);
        return Install(dir, names, files, bytes, progress);
    }

    /// The copy step for any payload. `names`: every file of the payload (known before the bytes, so the ledger is widened first); `files` is walked ONCE, in its order; `total` is for the progress only.
    public static Result Install(string dir, IReadOnlyList<string> names, IEnumerable<PayloadFile> files, long total, IProgress<(int Percent, string Text)>? progress = null)
    {
        Directory.CreateDirectory(dir); var root = Path.GetFullPath(dir);
        bool Wanted(string name) => !name.StartsWith("data/", StringComparison.OrdinalIgnoreCase) && !name.Equals(OwnFiles.LedgerName, StringComparison.OrdinalIgnoreCase);
        string? RelOf(string name) { name = name.Replace('\\', '/'); if (!Wanted(name)) return null; var rel = name.Replace('/', '\\'); return OwnFiles.IsUnder(Path.Combine(root, rel), root) ? rel : null; }
        var newPaths = names.Select(RelOf).Where(r => r is not null).Select(r => r!).ToList(); var old = OwnFiles.ReadLedger(root);
        OwnFiles.WriteLedger(root, old.Concat(newPaths));   // first: a crash in the middle leaves a list that names more than is there, never less
        long done = 0; int written = 0, same = 0; total = Math.Max(1, total);
        foreach (var f in files)
        {
            if (RelOf(f.Rel) is not { } rel) continue;
            if (!newPaths.Contains(rel, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException($"payload file {rel} is not in its list");
            var target = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var src = f.Open()) { if (Lay(target, src, f.Length, f.Modified, f.Sha256)) same++; else written++; }
            done += f.Length; progress?.Report((5 + (int)(85.0 * Math.Min(done, total) / total), "Копирование файлов…"));
        }
        // what the old version had and the new one does not: by name, never more
        var gone = old.Where(p => !p.Equals(OwnFiles.LedgerName, StringComparison.OrdinalIgnoreCase) && !newPaths.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        var stuck = OwnFiles.DeleteFiles(root, gone);
        OwnFiles.WriteLedger(root, newPaths);
        ResetUpdate(root);
        return new Result(written, same, gone.Count - stuck.Count, newPaths, stuck);
    }

    /// Lays one file: an existing file of the same length is compared with the payload as it streams in; while they agree nothing is written; at the first difference the agreeing start is copied from the old file
    /// into `name.kvn-new`, the rest of the payload follows, and the new file replaces the old one in one move. True when the file was already right (left alone).
    static bool Lay(string target, Stream src, long length, DateTime modified, string? sha256 = null)
    {
        using var hash = sha256 is null ? null : System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buf = new byte[1 << 16]; var cmp = new byte[1 << 16]; var fresh = target + ".kvn-new"; OwnFiles.TryDeleteFile(fresh); long pos = 0;
        FileStream? old = null;
        try { if (File.Exists(target) && new FileInfo(target).Length == length) old = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { old = null; }
        FileStream? dst = null;
        try
        {
            while (true)
            {
                int n = src.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false); if (n == 0) break; hash?.AppendData(buf, 0, n);
                if (dst is null && old is not null)
                {
                    int m = old.ReadAtLeast(cmp.AsSpan(0, n), n, throwOnEndOfStream: false);
                    if (m == n && buf.AsSpan(0, n).SequenceEqual(cmp.AsSpan(0, n))) { pos += n; continue; }
                    dst = File.Create(fresh); old.Position = 0; CopyExactly(old, dst, pos, cmp);   // the agreeing start, from the old file
                    old.Dispose(); old = null;
                }
                dst ??= File.Create(fresh);
                dst.Write(buf, 0, n); pos += n;
            }
            if (hash is not null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase)) { dst?.Dispose(); dst = null; OwnFiles.TryDeleteFile(fresh); throw new InvalidDataException($"payload file {target} does not match its SHA-256"); }
            if (dst is null && old is not null && pos == length) return true;   // the whole file agreed: left alone
            dst ??= File.Create(fresh);   // an empty file
        }
        finally { old?.Dispose(); dst?.Dispose(); }
        if (pos != length) { OwnFiles.TryDeleteFile(fresh); throw new InvalidDataException($"payload file {target} is {pos} bytes, its entry says {length}"); }
        File.SetLastWriteTime(fresh, modified); MoveOver(fresh, target); return false;
    }

    static void CopyExactly(Stream from, Stream to, long count, byte[] buffer)
    {
        while (count > 0) { int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count)); if (n <= 0) throw new EndOfStreamException(); to.Write(buffer, 0, n); count -= n; }
    }

    /// A staged or half-applied update of the copy that was there is obsolete after an install: its plan, its files, its backup and the folders of the 0.9.x scheme go (file by file), the journal starts clean.
    public static void ResetUpdate(string root)
    {
        AppSwap.InvalidateStaged(root);
        OwnFiles.TryDeleteFile(AppSwap.PlanPath(root)); OwnFiles.TryDeleteFile(Path.Combine(root, AppSwap.UpdateDir, AppSwap.OkName));
        foreach (var d in new[] { AppSwap.FilesPath(root), AppSwap.BackupPath(root), AppSwap.StagePath(root), Path.Combine(root, AppSwap.UpdateDir, "peer-work"), Path.Combine(root, AppSwap.Prev), Path.Combine(root, AppSwap.Bad) }) OwnFiles.DeleteTree(d, root);
        if (Directory.Exists(Path.Combine(root, AppSwap.UpdateDir))) AppSwap.Write(root, new SwapJournal("idle", ""));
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
