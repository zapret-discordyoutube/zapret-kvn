namespace Kvn.Swap;

/// The program deletes only files it can name (owner 2026-12-21: «без удаления всей папки», after the 0.9.x uninstaller deleted the install folder recursively: a copy unpacked straight into Downloads would have taken the whole Downloads folder).
/// Nothing here calls a recursive directory delete. A directory goes only when it is EMPTY after its own files went, and every path is checked to stay under the folder it belongs to.
public static class OwnFiles
{
    /// The ledger of a package root: every file the program put there, one relative path per line (`\` separators). The installer writes it and every applied update rewrites it.
    public const string LedgerName = "install-files.txt";
    public static string LedgerPath(string root) => Path.Combine(root, LedgerName);

    /// True when `path` is inside `parent` (not the parent itself).
    public static bool IsUnder(string path, string parent)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\', '/'); var d = Path.GetFullPath(parent).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase) && p.Length > d.Length;
    }

    static string Norm(string relative) => relative.Replace('/', '\\').TrimStart('\\');

    public static IReadOnlyList<string> ReadLedger(string root)
    {
        try { return File.ReadAllLines(LedgerPath(root)).Select(l => l.Trim()).Where(l => l.Length > 0).Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// Written whole beside the ledger and moved over it, so a crash never leaves half a list. The ledger names itself.
    public static void WriteLedger(string root, IEnumerable<string> relativePaths)
    {
        var lines = relativePaths.Select(Norm).Append(LedgerName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var path = LedgerPath(root); var tmp = path + ".tmp"; File.WriteAllLines(tmp, lines, new System.Text.UTF8Encoding(false)); File.Move(tmp, path, true);
    }

    /// Deletes the named files under `root` one by one, then the directories that became empty (never `root` itself, never a directory with anything else left in it). Returns the files that could not be deleted.
    public static List<string> DeleteFiles(string root, IEnumerable<string> relativePaths)
    {
        var left = new List<string>(); var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in relativePaths.Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = Path.GetFullPath(Path.Combine(root, rel)); if (!IsUnder(full, root)) continue;   // a ledger line that points outside the root is ignored, never followed
            if (!TryDeleteFile(full)) { left.Add(rel); continue; }
            for (var d = Path.GetDirectoryName(full); d is not null && IsUnder(d, root); d = Path.GetDirectoryName(d)) dirs.Add(d);
        }
        foreach (var d in dirs.OrderByDescending(d => d.Length)) TryRemoveEmptyDir(d);
        return left;
    }

    /// Empties a folder that only the program creates (the update cache, the backup, the leftovers of the 0.9.x scheme, the program's own data folder when the person asks to remove settings): file by file, then the empty directories bottom-up, then
    /// the folder itself if it is empty. Refuses a folder that is not strictly inside `mustBeUnder`. Returns how many files stayed (held by a running process).
    public static int DeleteTree(string dir, string mustBeUnder)
    {
        if (!Directory.Exists(dir) || !IsUnder(dir, mustBeUnder)) return 0;
        int left = 0;
        foreach (var f in SafeFiles(dir)) if (!TryDeleteFile(f)) left++;
        foreach (var d in SafeDirs(dir).OrderByDescending(d => d.Length)) TryRemoveEmptyDir(d);
        TryRemoveEmptyDir(dir); return left;
    }

    /// Removes `dir` only when nothing is in it.
    public static bool TryRemoveEmptyDir(string dir)
    {
        try { if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return false; Directory.Delete(dir, false); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool TryDeleteFile(string path)
    {
        try { if (!File.Exists(path)) return true; var a = File.GetAttributes(path); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly); File.Delete(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Files below `dir`, not following directory links (a junction inside an own folder must not lead the delete elsewhere).
    static IEnumerable<string> SafeFiles(string dir)
    {
        var stack = new Stack<string>(); stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop(); string[] files, subs;
            try { files = Directory.GetFiles(d); subs = Directory.GetDirectories(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files) yield return f;
            foreach (var s in subs) { try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } stack.Push(s); }
        }
    }
    static IEnumerable<string> SafeDirs(string dir)
    {
        var stack = new Stack<string>(); stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop(); string[] subs; try { subs = Directory.GetDirectories(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var s in subs) { try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } yield return s; stack.Push(s); }
        }
    }
}
