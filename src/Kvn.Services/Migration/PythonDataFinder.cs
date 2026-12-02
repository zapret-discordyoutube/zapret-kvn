using System.Text.Json;
namespace Kvn.Services.Migration;

/// Where the old (Python) app keeps its data: `data\state.enc` next to its exe (the app is portable). The new app looks in the places such an app lives in, shallowly (two levels, no whole-disk walk), plus the hint file the bridge writes
/// (`import-from-python.json` in the new app's data folder: `{"data": "<folder or file>"}`). The new app's own state is `state.dat`, so the two are never confused. Nothing is read here, only the existence of files is checked.
public static class PythonDataFinder
{
    public const string StateName = "state.enc", HintName = "import-from-python.json";

    /// The state files found, newest first. `roots` are extra folders to look in (the tests pass a temporary tree); the standard ones are always included.
    public static IReadOnlyList<string> Find(string? newAppDataDirectory, IEnumerable<string>? roots = null)
    {
        var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        void Consider(string? path) { try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) found[Path.GetFullPath(path)] = File.GetLastWriteTimeUtc(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { } }
        if (!string.IsNullOrEmpty(newAppDataDirectory)) foreach (var hint in HintOf(Path.Combine(newAppDataDirectory, HintName))) Consider(Directory.Exists(hint) ? Path.Combine(hint, StateName) : hint);
        foreach (var root in StandardRoots().Concat(roots ?? Array.Empty<string>())) Scan(root, 2, Consider);
        return found.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
    }

    static IEnumerable<string> HintOf(string file)
    {
        if (!File.Exists(file)) yield break;
        string? value = null; try { using var doc = JsonDocument.Parse(File.ReadAllText(file)); if (doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String) value = d.GetString(); } catch (Exception e) when (e is JsonException or IOException) { }
        if (!string.IsNullOrWhiteSpace(value)) yield return value;
    }

    static IEnumerable<string> StandardRoots()
    {
        string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
        var local = Env("LOCALAPPDATA"); var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var r in new[] { Path.Combine(local, "Programs"), Env("ProgramFiles"), Env("ProgramFiles(x86)"), Path.Combine(profile, "Desktop"), Path.Combine(profile, "Downloads"), Path.Combine(profile, "Documents"), profile, "C:\\", "D:\\" })
            if (r.Length > 0 && Directory.Exists(r)) yield return r;
    }

    /// `depth` levels of folders whose name looks like the app (Zapret, KVN, Xray) are entered; a state file in `data` of a folder is taken.
    static void Scan(string root, int depth, Action<string> consider)
    {
        consider(Path.Combine(root, "data", StateName));
        if (depth <= 0) return;
        IEnumerable<string> children; try { children = Directory.EnumerateDirectories(root); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var child in children)
        {
            var name = Path.GetFileName(child); if (!(name.Contains("zapret", StringComparison.OrdinalIgnoreCase) || name.Contains("kvn", StringComparison.OrdinalIgnoreCase) || name.Contains("xray", StringComparison.OrdinalIgnoreCase))) continue;
            Scan(child, depth - 1, consider);
        }
    }
}

/// What reading one state file gave: the plan to show, or why it could not be read.
public sealed record PythonReadResult(PythonImportPlan? Plan, System.Text.Json.Nodes.JsonObject? State, string Error, bool NeedsPassword);

public static class PythonImportSession
{
    /// Reads and plans without changing anything: the person sees what would come over before anything is written.
    public static PythonReadResult Read(string path, string password)
    {
        try
        {
            var state = PythonStateReader.Read(path, password); return new PythonReadResult(PythonImport.Plan(state), state, "", false);
        }
        catch (PythonStatePasswordException) { return new PythonReadResult(null, null, password.Length == 0 ? "Данные защищены паролем: введите пароль прежнего приложения." : "Пароль не подошёл или данные повреждены.", true); }
        catch (PythonStateFormatException e) { return new PythonReadResult(null, null, "Файл не прочитать: " + e.Message + ".", false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new PythonReadResult(null, null, "Файл не открывается: " + e.Message, false); }
    }
}
