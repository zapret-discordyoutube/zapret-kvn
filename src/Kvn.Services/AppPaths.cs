namespace Kvn.Services;

/// Where the app keeps things. Portable build: a `data` folder next to the exe wins; tests and dev can point `KVN_DATA` anywhere.
public sealed class AppPaths(string appDirectory, string dataDirectory)
{
    public string AppDirectory { get; } = appDirectory;
    public string DataDirectory { get; } = dataDirectory;
    /// Tests and dev point this at a private core bundle.
    public string? CoreDirectoryOverride { get; init; }
    public string CoreDirectory => CoreDirectoryOverride ?? (Environment.GetEnvironmentVariable("KVN_CORE_DIR") is { Length: > 0 } d ? d : Path.Combine(AppDirectory, "core"));
    /// The editable sing-box template (the original core JSON is the routing and DNS source of truth). Shipped copy: `<app>/templates/sing-box/default.json`.
    public string TemplateFile => Path.Combine(DataDirectory, "templates", "sing-box", "default.json");
    public string ShippedTemplate => Path.Combine(AppDirectory, "templates", "sing-box", "default.json");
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

    /// First run: the shipped template becomes the user's editable one. Never overwrites an existing file.
    public void EnsureTemplate()
    {
        if (File.Exists(TemplateFile) || !File.Exists(ShippedTemplate)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(TemplateFile)!); File.Copy(ShippedTemplate, TemplateFile);
    }
}
