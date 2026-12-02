namespace Kvn.Services;

/// Where the app keeps things. Portable build: a `data` folder next to the exe wins; tests and dev can point `KVN_DATA` anywhere.
public sealed class AppPaths(string appDirectory, string dataDirectory)
{
    public string AppDirectory { get; } = appDirectory;
    public string DataDirectory { get; } = dataDirectory;
    /// Tests and dev point this at a private core bundle.
    public string? CoreDirectoryOverride { get; init; }
    public string CoreDirectory => CoreDirectoryOverride ?? (Environment.GetEnvironmentVariable("KVN_CORE_DIR") is { Length: > 0 } d ? d : Path.Combine(AppDirectory, "core"));
    /// winws2, the WinDivert driver, presets, lists and strategy catalogs (`<app>/zapret`); tests and dev point `KVN_ZAPRET_DIR` at another bundle.
    public string ZapretDirectory => Environment.GetEnvironmentVariable("KVN_ZAPRET_DIR") is { Length: > 0 } d ? d : Path.Combine(AppDirectory, "zapret");
    /// The editable sing-box template (the original core JSON is the routing and DNS source of truth). Shipped copy: `<app>/templates/sing-box/default.json`.
    public string TemplateFile => Path.Combine(DataDirectory, "templates", "sing-box", "default.json");
    public string ShippedTemplate => Path.Combine(AppDirectory, "templates", "sing-box", "default.json");
    /// Own copies of the native cores that carry the service slots (`<core>-slot-<id>.exe`): a copy per slot keeps the path-based rules and the orphan cleanup of the main helpers apart from the slots'. Persistent: not part of the session's runtime folder.
    public string SlotHelperDirectory => Path.Combine(DataDirectory, "slot-helpers");
    public string StateFile => Path.Combine(DataDirectory, "state.dat");
    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public string RuntimeDirectory => Path.Combine(DataDirectory, "runtime");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static AppPaths Discover()
    {
        var app = AppContext.BaseDirectory.TrimEnd('\\', '/');
        if (Environment.GetEnvironmentVariable("KVN_DATA") is { Length: > 0 } env) return new AppPaths(app, env);
        var root = Directory.GetParent(app)?.FullName;
        if (root is not null && Directory.Exists(Path.Combine(root, "data"))) return new AppPaths(app, Path.Combine(root, "data"));
        return new AppPaths(app, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapretKVN-next"));
    }

    /// The shipped template may change with a release while the user's own edits must survive: a section the user left equal to the previously shipped template follows the new one, every section they
    /// edited stays. `<data>/templates-installed` remembers the shipped template of the previous run (the base of the three-way merge). Call once at start.
    public Kvn.Routing.TemplateSyncResult SyncTemplates()
    {
        EnsureTemplate();
        // bundle: <app>/templates/sing-box/*.json, installed snapshot: <data>/templates-installed/sing-box/*.json, active: <data>/templates/sing-box/*.json
        return Kvn.Routing.TemplateSync.SyncPackagedTemplates(Path.Combine(AppDirectory, "templates"), Path.Combine(DataDirectory, "templates-installed"), Path.Combine(DataDirectory, "templates"), "sing-box");
    }

    /// First run: the shipped template becomes the user's editable one. Never overwrites an existing file.
    public void EnsureTemplate()
    {
        if (File.Exists(TemplateFile) || !File.Exists(ShippedTemplate)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(TemplateFile)!); File.Copy(ShippedTemplate, TemplateFile);
    }
}
