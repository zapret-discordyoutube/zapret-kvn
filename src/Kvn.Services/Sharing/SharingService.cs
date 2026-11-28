using System.Diagnostics;
using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// Windows side of the sharing (port of the second half of `share_service.py`): which networks count as private and the firewall rule. The rule is «incoming» for this program only, from the own subnet only (`remoteip=localsubnet`)
/// and only in private and domain networks; without it Windows would show a question window at the first sharing.
public static class ShareWindows
{
    public const string FirewallRuleName = "Zapret KVN Next: update sharing (local network)", FirewallRuleNameInternet = "Zapret KVN Next: update sharing (internet)";
    static readonly HashSet<string> PrivateCategories = new() { "private", "domainauthenticated" };

    /// Is there a connected private or domain network. Lines are `Private:Internet` (the category of the network : the connectivity). A public network alone does not turn the sharing on; if there are both a public and a private one,
    /// the firewall rule still lets only the private one in.
    public static bool LanAllowed(IEnumerable<string> profileLines)
    {
        foreach (var line in profileLines)
        {
            var text = line.Trim(); var colon = text.IndexOf(':'); var category = (colon >= 0 ? text[..colon] : text).Trim().ToLowerInvariant(); var connectivity = (colon >= 0 ? text[(colon + 1)..] : "").Trim().ToLowerInvariant();
            if (PrivateCategories.Contains(category) && connectivity is not ("" or "disconnected")) return true;
        }
        return false;
    }

    public delegate (int Code, string Output) Runner(string exe, IReadOnlyList<string> args, int timeoutSeconds);

    /// Run without a window with the output captured.
    public static (int, string) Run(string exe, IReadOnlyList<string> args, int timeoutSeconds = 15)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException(exe + " не запустился"); p.StandardInput.Close(); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutSeconds * 1000)) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new TimeoutException(exe); }
        return (p.ExitCode, o.Result);
    }

    static string System32 => Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows", "System32");

    /// Asks Windows for the categories of the connected networks; if it did not work, «no».
    public static bool PrivateNetwork(Runner? run = null)
    {
        run ??= (e, a, t) => Run(e, a, t);
        try
        {
            var (code, output) = run(Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe"), new[] { "-NoProfile", "-NonInteractive", "-Command", "Get-NetConnectionProfile | ForEach-Object { $_.NetworkCategory.ToString() + ':' + $_.IPv4Connectivity.ToString() }" }, 15);
            return code == 0 && LanAllowed(output.Split('\n').Select(l => l.TrimEnd('\r')));
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// The «incoming» rule for the program in private and domain networks; by default from the own subnet only (the sharing over the local network). The internet sharing asks `remote = "any"` and its own port: a separate rule, not wider than needed.
    public static bool OpenFirewall(string exe, Runner? run = null, string name = FirewallRuleName, string remote = "localsubnet", int? port = null)
    {
        run ??= (e, a, t) => Run(e, a, t); var netsh = Path.Combine(System32, "netsh.exe"); string[] baseArgs = { "advfirewall", "firewall" };
        try
        {
            var (code, text) = run(netsh, baseArgs.Concat(new[] { "show", "rule", $"name={name}", "verbose" }).ToList(), 15); var lower = text.ToLowerInvariant();
            if (code == 0 && lower.Contains(exe.ToLowerInvariant()) && lower.Contains(remote.ToLowerInvariant()) && (port is null || lower.Contains(port.ToString()!))) return true;
            run(netsh, baseArgs.Concat(new[] { "delete", "rule", $"name={name}" }).ToList(), 15);
            var add = baseArgs.Concat(new[] { "add", "rule", $"name={name}", "dir=in", "action=allow", $"program={exe}", "enable=yes", "profile=private,domain", $"remoteip={remote}" }).ToList();
            if (port is not null) { add.Add("protocol=TCP"); add.Add($"localport={port}"); }
            return run(netsh, add, 15).Code == 0;
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// Removes the own firewall rule by name; no rule is no trouble either.
    public static bool CloseFirewall(string name, Runner? run = null)
    {
        run ??= (e, a, t) => Run(e, a, t);
        try { return run(Path.Combine(System32, "netsh.exe"), new[] { "advfirewall", "firewall", "delete", "rule", $"name={name}" }, 15).Code == 0; } catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}

/// The signed list of the installed version for a program put by an installer (port of `share_adopt.py`). Only files of the signed list of one's own version may be shared; an installer does not lay it (the list holds the checksum of the
/// installer itself, so it cannot be put inside it). So the program takes it: if there is no list or it is of another version, it asks the sources for the newest release of the channel and, if that is exactly the running version,
/// saves its signed list beside itself. No extra downloads: it is the same small list as the check for updates; the signature is checked the same way; a foreign version is never taken.
public static class ShareAdopt
{
    /// A release as the sources name it: the version and a way to fetch its signed list (with bytes and signature, to be saved).
    public sealed record Release(string Version, Func<Task<SignedRelease>> Fetch);
    public sealed record Lookup(Release? Release, string Error = "");

    public static async Task<Manifest?> AdoptInstalledListAsync(string root, string version, string[] listPath, Func<Task<Lookup>> lookup, Action<string>? report = null)
    {
        report ??= _ => { }; var found = await lookup();
        if (found.Release is null) { report($"Список установленной версии не взят: {(found.Error.Length > 0 ? found.Error : "источники не ответили")}"); return null; }
        if (found.Release.Version != version) { report($"Список установленной версии не взят: новейший выпуск {found.Release.Version}, а запущена {version}"); return null; }
        var signed = await found.Release.Fetch();
        if (signed.Manifest.Version != version) { report("Список установленной версии не взят: версия в подписанном списке другая"); return null; }
        var target = Path.Combine(new[] { root }.Concat(listPath).ToArray()); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        foreach (var (path, data) in new[] { (target + ".sig", System.Text.Encoding.ASCII.GetBytes(signed.Signature)), (target, signed.Raw) }) { var tmp = path + ".tmp"; await File.WriteAllBytesAsync(tmp, data); File.Move(tmp, path, true); }
        report($"Подписанный список версии {version} сохранён: программа сможет делиться обновлениями");
        return signed.Manifest;
    }
}

/// Sharing updates on this computer: when to start, how to open and close (port of `SharingService`). It shares while all of this holds: the person did not switch off «Делиться обновлениями с компьютерами в моей сети»; the program has the
/// signed list of its own version (without it it is unknown which files may be given; it appears after an update by files or by `ShareAdopt`); the computer is in a private or domain network now, not in a public Wi-Fi; ports were found
/// (the file server takes any free one, the responder its own). Nothing here throws outward: sharing is a gift to the neighbours, the program works the same without it. Two independent sharings: over the local network (`enabled`) and
/// over the internet (`internetEnabled`).
public sealed class SharingService(string? root, Func<bool> enabled, Func<Manifest?> loadInstalled, string product, string? currentVersion = null, Func<Task<Manifest?>>? adopt = null, string? exePath = null, Func<bool>? privateNetwork = null,
    Func<string, bool>? openFirewall = null, int discoveryPort = ShareProtocol.DiscoveryPortNext, string host = "0.0.0.0", bool allowLoopback = false, Action<string>? report = null, Func<bool>? internetEnabled = null,
    InternetSide? internet = null, Func<(byte[], byte[])?>? manifestBlob = null, Func<string?>? hashCachePath = null) : IAsyncDisposable
{
    readonly SemaphoreSlim _gate = new(1, 1); ShareServer? _server; ShareDiscover.Responder? _responder;
    public const int NotesKept = 8;
    readonly Queue<(double, string)> _notes = new();   // the latest words of the service about itself («the network is not private», «the rule was not added»): the page shows them
    public ActivityLog Activity { get; } = new();   // who came to us: shown by the page «Кто подключается»
    public InternetSide? Internet => internet;

    void Report(string text) { lock (_notes) { _notes.Enqueue((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, text)); while (_notes.Count > NotesKept) _notes.Dequeue(); } report?.Invoke(text); }
    public IReadOnlyList<string> Notes() { lock (_notes) return _notes.Select(n => n.Item2).ToList(); }

    public bool InternetRunning => internet is { Running: true };
    public bool Running => _server is not null || InternetRunning;
    public int? Port => _server?.Port;
    public int? DiscoveryPort => _responder?.Port;
    /// What the person switched on: (over the local network, over the internet). Tells «off» from «did not work».
    public (bool Lan, bool Internet) Switches => Wanted();

    (bool, bool) Wanted()
    {
        bool lan, net;
        try { lan = enabled(); } catch (Exception e) { Report($"Раздача обновлений: настройка не прочиталась ({e.Message})"); lan = false; }
        try { net = (internetEnabled?.Invoke() ?? false) && internet is not null; } catch (Exception e) { Report($"Раздача по интернету: настройка не прочиталась ({e.Message})"); net = false; }
        return (lan, net);
    }

    /// Brings the sharing in line with the settings; true = something is shared.
    public async Task<bool> RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var (lan, net) = Wanted();
            if (!lan) StopLocked(_server is not null ? "выключена в настройках" : "");
            if (!net) await StopInternetLocked(InternetRunning ? "выключена в настройках" : "");
            if (!((lan && _server is null) || (net && !InternetRunning))) return Running;
        }
        finally { _gate.Release(); }
        // the list of the version is taken without the lock: it is a trip to the network and the lock is needed by the switch that a person may click meanwhile
        Manifest? installed; try { installed = await InstalledListAsync(); } catch (Exception e) { Report($"Раздача обновлений: список установленной версии не прочитался ({e.Message})"); return Running; }
        await _gate.WaitAsync();
        try
        {
            var (lan, net) = Wanted();   // the person might have switched the sharing off during the trip
            if (lan && _server is null) { try { StartLocked(installed); } catch (Exception e) { StopLocked(""); Report($"Раздача обновлений не запустилась: {e.Message}"); } }
            if (net && !InternetRunning) { try { await StartInternetLocked(installed); } catch (Exception e) { await StopInternetLocked(""); Report($"Раздача по интернету не запустилась: {e.Message}"); } }
            return Running;
        }
        finally { _gate.Release(); }
    }

    /// The signed list of the running version: its own or one taken from the sources.
    async Task<Manifest?> InstalledListAsync()
    {
        if (root is null) return null;
        var installed = loadInstalled(); bool fits = installed is not null && (string.IsNullOrEmpty(currentVersion) || installed.Version == currentVersion);
        if (!fits && adopt is not null) { var adopted = await adopt(); if (adopted is not null) return adopted; }
        return fits ? installed : null;
    }

    public async Task StopAsync() { await _gate.WaitAsync(); try { StopLocked(""); await StopInternetLocked(""); } finally { _gate.Release(); } }
    public async ValueTask DisposeAsync() => await StopAsync();

    bool Ready(Manifest? installed, string what)
    {
        if (root is null) return false;
        if (installed is null) { Report($"{what}: нет подписанного списка установленной версии — раздавать нечего"); return false; }
        if (!(privateNetwork ?? (() => true))()) { Report($"{what}: сеть не частная (публичный Wi-Fi или неизвестна) — не раздаём"); return false; }
        return true;
    }

    InstalledFiles Files(Manifest installed) { var cache = hashCachePath?.Invoke(); return new InstalledFiles(root!, installed.Files, new HashCache(cache ?? Path.Combine(root!, ".update", "hashes.json"))); }

    bool StartLocked(Manifest? installed)
    {
        if (!Ready(installed, "Раздача обновлений")) return false;
        if (openFirewall is not null && exePath is not null && !openFirewall(exePath)) Report("Раздача обновлений: правило брандмауэра не добавилось, работаем без него");
        var server = new ShareServer(Files(installed!), host, 0, null, allowLoopback, ShareServer.MaxStreams, null, null, null, manifestBlob, Activity, "lan");
        ShareDiscover.Responder responder; try { responder = new ShareDiscover.Responder(product, installed!.Version, server.Port, host, discoveryPort, null, allowLoopback, Activity); } catch (Exception) { server.Dispose(); throw; }
        server.Start(); responder.Start(); _server = server; _responder = responder; Report($"Раздача обновлений включена: версия {installed.Version}, порт {server.Port}");
        return true;
    }

    async Task<bool> StartInternetLocked(Manifest? installed)
    {
        if (!Ready(installed, "Раздача по интернету") || internet is null) return false;
        return await internet.StartAsync(Files(installed!), installed!.Version, manifestBlob, Activity);
    }

    void StopLocked(string why)
    {
        var server = _server; var responder = _responder; _server = null; _responder = null;
        foreach (var part in new IDisposable?[] { responder, server }) { try { part?.Dispose(); } catch (Exception) { } }
        if (why.Length > 0 && server is not null) Report($"Раздача обновлений остановлена: {why}");
    }

    async Task StopInternetLocked(string why)
    {
        if (internet is { Running: true }) { try { await internet.StopAsync(); } catch (Exception) { } if (why.Length > 0) Report($"Раздача по интернету остановлена: {why}"); }
    }

    /// What the page «Кто подключается» shows: the state of the sharing and the journal. Only reads what is already in memory.
    public ShareStatus Status()
    {
        var notes = Notes().Concat(internet?.NoteTexts() ?? new List<string>()).TakeLast(6).ToList(); var map = internet?.Mapping;
        return new ShareStatus(true, Port, Switches.Lan, Switches.Internet, InternetRunning, map is null ? "" : $"{map.ExternalIp}:{map.ExternalPort}", notes, Activity.Snapshot(), Activity.Summary());
    }
}
