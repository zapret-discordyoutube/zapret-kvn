namespace Kvn.Swap;

/// The rules of the installer about the chosen folder (docs/design/install-update-1.0.md). A PORTABLE copy (owner 2026-12-22: a mode of the installer instead of a separate zip) is the same files with a `data` folder beside the launcher:
/// the app keeps its settings there as soon as that folder exists (Kvn.Services.AppPaths). So `data` may never appear beside an ordinary copy: its settings in %APPDATA% would seem lost.
public static class SetupFolder
{
    public const string DataDir = "data", ProgramFolder = "Zapret KVN";
    public enum Holds { Nothing, PortableCopy, InstalledCopy }

    static bool HasProgram(string dir) => File.Exists(Path.Combine(dir, AppSwap.LauncherName)) || File.Exists(OwnFiles.LedgerPath(dir));
    static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// What stands in the folder. `registered`: the folders of the copies Windows knows (an ordinary install laid over a portable copy has a `data` folder too, and is still an installed one).
    public static Holds Look(string dir, params string?[] registered)
    {
        if (registered.Any(r => r is { Length: > 0 } && Same(r, dir))) return Holds.InstalledCopy;
        if (!HasProgram(dir)) return Holds.Nothing;
        return Directory.Exists(Path.Combine(dir, DataDir)) ? Holds.PortableCopy : Holds.InstalledCopy;
    }

    /// A folder that is not empty and holds no Zapret KVN gets its own subfolder: the program never shares a folder with other files (its uninstaller removes only its own files, but the person should not have to sort them out).
    public static string Own(string chosen)
    {
        var d = chosen.Trim().TrimEnd('\\'); if (d.Length == 2 && d[1] == ':') return d + "\\" + ProgramFolder; if (d.Length < 3) return d;   // the root of a drive (a stick) is never the program's own folder
        bool empty = !Directory.Exists(d) || !Directory.EnumerateFileSystemEntries(d).Any();
        return HasProgram(d) || empty || Path.GetFileName(d).Equals(ProgramFolder, StringComparison.OrdinalIgnoreCase) ? d : Path.Combine(d, ProgramFolder);
    }

    /// The folder offered for a portable copy: beside the installer itself (on a stick that is the stick); the installer lying in a portable copy offers to update that copy.
    public static string OfferPortable(string setupFolder, params string?[] registered)
    {
        var own = Own(setupFolder);
        return Look(own, registered) == Holds.InstalledCopy ? Path.Combine(setupFolder, ProgramFolder + " Portable") : own;
    }

    /// Makes the folder a portable one BEFORE the files come: an install cut in the middle must not leave a copy that looks like an ordinary one.
    public static void MakePortable(string dir, params string?[] registered)
    {
        if (Look(dir, registered) == Holds.InstalledCopy) throw new InvalidOperationException("В этой папке стоит обычная копия программы. Для портативной версии выберите другую папку.");
        var data = Path.Combine(dir, DataDir); Directory.CreateDirectory(data); var note = Path.Combine(data, "README.txt");
        if (!File.Exists(note)) File.WriteAllText(note, "Здесь хранятся настройки, подписки и журнал портативной версии Zapret KVN.\r\n", new System.Text.UTF8Encoding(true));
    }
}
