using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
namespace Kvn.Services;

/// What the user's proxy variables held before we set them (null = the variable did not exist) and every proxy address we wrote since (a later connect may use another port).
public sealed class EnvProxyMarker
{
    public Dictionary<string, string?> Previous { get; set; } = new();
    public List<string> Ours { get; set; } = new();
}

/// The pure decisions of the proxy variables (owner 2026-12-18, field case «ChatGPT.exe и codex.exe в режиме Proxy не работают»): programs that never read the Windows proxy, such as Codex, Claude Code and
/// Gemini CLI, read `HTTPS_PROXY` / `HTTP_PROXY` / `ALL_PROXY`. While a proxy-mode tunnel is up and the Windows proxy is ours, the user's variables point at the same local port, with the local networks left out,
/// and are put back exactly like the Windows proxy (`ProxyPlan`): only when they still hold a value we wrote. No registry here: the tests feed it values.
public static class EnvProxyPlan
{
    public static readonly string[] Names = { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" };
    /// localhost and the private networks never go through the proxy (an agent talks to its own local processes: Илья's «codex пытается общаться со своими процессами через localhost»).
    public const string NoProxy = "localhost,127.0.0.1,::1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16,.local";
    public static string Url(string host, int port) => $"http://{host}:{port}";

    public static (EnvProxyMarker Marker, Dictionary<string, string?> Write) Apply(EnvProxyMarker? marker, IReadOnlyDictionary<string, string?> current, string url, string noProxy = NoProxy)
    {
        var next = marker is null ? new EnvProxyMarker { Previous = Names.ToDictionary(n => n, n => current.GetValueOrDefault(n)) } : new EnvProxyMarker { Previous = new(marker.Previous), Ours = new(marker.Ours) };
        if (!next.Ours.Contains(url)) next.Ours.Add(url);
        return (next, new Dictionary<string, string?> { ["HTTP_PROXY"] = url, ["HTTPS_PROXY"] = url, ["ALL_PROXY"] = url, ["NO_PROXY"] = noProxy });
    }

    /// The user's values come back when `HTTPS_PROXY` still holds an address we wrote; anything else means the user (or another program) set it while we owned it, and theirs stays.
    public static (ProxyReleaseOutcome Outcome, Dictionary<string, string?>? Write) Release(EnvProxyMarker? marker, IReadOnlyDictionary<string, string?> current)
    {
        if (marker is null) return (ProxyReleaseOutcome.NothingToDo, null);
        if (current.GetValueOrDefault("HTTPS_PROXY") is not { } now || !marker.Ours.Contains(now)) return (ProxyReleaseOutcome.LeftUserValue, null);
        return (ProxyReleaseOutcome.Restored, Names.ToDictionary(n => n, n => marker.Previous.GetValueOrDefault(n)));
    }

    /// The variables a program started through the tunnel gets (the launch button of the page «Сервисы»), whatever the user's own variables say.
    public static Dictionary<string, string> ForChild(string host, int port, string noProxy = NoProxy) { var url = Url(host, port); return new() { ["HTTP_PROXY"] = url, ["HTTPS_PROXY"] = url, ["ALL_PROXY"] = url, ["NO_PROXY"] = noProxy }; }
}

/// The registry side of `EnvProxyPlan`: the user's environment (`HKCU\Environment`). The marker is on disk before the registry changes, so a crash or a kill never loses the user's own values; every path
/// that gives the Windows proxy back gives these back too. Windows is told the environment changed, so programs started from the Start menu after the connect get the variables.
public sealed class EnvProxy(string markerFile)
{
    const string Key = "Environment";
    readonly object _gate = new();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
    static void Announce() { try { SendMessageTimeout((IntPtr)0xffff, 0x001A, UIntPtr.Zero, "Environment", 0x0002, 1000, out _); } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { } }

    public static Dictionary<string, string?> Read()
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key, true);
        return EnvProxyPlan.Names.ToDictionary(n => n, n => k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
    }

    static void Write(IReadOnlyDictionary<string, string?> values)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Key, true))
            foreach (var (name, value) in values) { if (value is null) k.DeleteValue(name, false); else k.SetValue(name, value, RegistryValueKind.String); }
        Announce();
    }

    EnvProxyMarker? LoadMarker()
    {
        if (!File.Exists(markerFile)) return null;
        try { return JsonSerializer.Deserialize<EnvProxyMarker>(File.ReadAllText(markerFile)); } catch (JsonException) { return null; }
    }

    void SaveMarker(EnvProxyMarker marker)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(markerFile)!); var tmp = markerFile + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { JsonSerializer.Serialize(f, marker); f.Flush(true); }
        File.Move(tmp, markerFile, true);
    }

    public void Enable(string host, int port, string noProxy = EnvProxyPlan.NoProxy)
    {
        lock (_gate) { var (marker, write) = EnvProxyPlan.Apply(LoadMarker(), Read(), EnvProxyPlan.Url(host, port), noProxy); SaveMarker(marker); Write(write); }
    }

    public ProxyReleaseOutcome Restore()
    {
        lock (_gate)
        {
            var marker = LoadMarker(); var (outcome, write) = EnvProxyPlan.Release(marker, Read());
            if (write is not null) Write(write);
            if (marker is not null) try { File.Delete(markerFile); } catch (IOException) { }
            return outcome;
        }
    }
}
