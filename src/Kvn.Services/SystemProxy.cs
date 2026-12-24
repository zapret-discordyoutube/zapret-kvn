using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
namespace Kvn.Services;

/// The values of the Windows system proxy that we read and write (per-user WinINet settings of the LAN connection).
public sealed record ProxyValues(int ProxyEnable, string? ProxyServer, string? ProxyOverride);

/// What we changed: the user's values before our first change (put back on release) and every value we wrote since then. Kept on disk BEFORE the registry is touched, so a crash,
/// a kill or a Windows shutdown never loses the user's own settings.
public sealed class ProxyMarker
{
    public ProxyValues Previous { get; set; } = new(0, null, null);
    /// Every `host:port` we have written while we owned the setting: a later connect may use another port (a busy port moves on by 2, the person changes the ports),
    /// and a release must recognise all of them as ours (0.9.2-0.9.11 kept only the first, so a second port made the release think the user had set it, and the dead proxy stayed).
    public List<string> Ours { get; set; } = new();
}

public enum ProxyReleaseOutcome { NothingToDo, Restored, LeftUserValue }

/// The pure decisions of the system proxy (field report 2026-12-03: "after the VPN is off nothing opens until I switch the proxy off by hand"). No registry here: the tests feed it real values.
public static class ProxyPlan
{
    public const string Bypass = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.2*;172.30.*;172.31.*;192.168.*;<local>";

    /// Taking the setting: the marker to keep (the user's values are recorded only the first time; a second take while we own it adds the new value) and the values to write.
    public static (ProxyMarker Marker, ProxyValues Write) Apply(ProxyMarker? marker, ProxyValues current, string ours, string bypass = Bypass)
    {
        var next = marker is null ? new ProxyMarker { Previous = current } : new ProxyMarker { Previous = marker.Previous, Ours = new List<string>(marker.Ours) };
        if (!next.Ours.Contains(ours)) next.Ours.Add(ours);
        return (next, new ProxyValues(1, ours, bypass));
    }

    /// Giving the setting back: the user's values return when the registry still shows a proxy we wrote; when it shows anything else, the user (or another program) changed it while we
    /// owned it, and theirs is left alone. Either way the marker is dropped.
    public static (ProxyReleaseOutcome Outcome, ProxyValues? Write) Release(ProxyMarker? marker, ProxyValues current)
    {
        if (marker is null) return (ProxyReleaseOutcome.NothingToDo, null);
        bool ours = current.ProxyServer is { } server && marker.Ours.Contains(server);
        if (!ours) return (ProxyReleaseOutcome.LeftUserValue, null);
        return (ProxyReleaseOutcome.Restored, marker.Previous);
    }
}

/// The Windows system proxy for "proxy" mode: the registry side of `ProxyPlan`. Every path that ends a connection calls `Release` (disconnect, a failed attempt after the proxy was set,
/// the core dying, the app closing, Windows ending the session) and the next start calls it too, for a run that ended without any of them.
public sealed class SystemProxy(string markerFile)
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    readonly object _gate = new();

    [DllImport("wininet.dll", SetLastError = true)] static extern bool InternetSetOption(IntPtr h, int option, IntPtr buffer, int length);
    const int SettingsChanged = 39, Refresh = 37;
    static void Announce() { InternetSetOption(IntPtr.Zero, SettingsChanged, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, Refresh, IntPtr.Zero, 0); }

    public static ProxyValues Read()
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key, true);
        return new ProxyValues(k.GetValue("ProxyEnable") is int e ? e : 0, k.GetValue("ProxyServer") as string, k.GetValue("ProxyOverride") as string);
    }

    static void Write(ProxyValues v)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key, true);
        if (v.ProxyServer is null) k.DeleteValue("ProxyServer", false); else k.SetValue("ProxyServer", v.ProxyServer);
        if (v.ProxyOverride is null) k.DeleteValue("ProxyOverride", false); else k.SetValue("ProxyOverride", v.ProxyOverride);
        k.SetValue("ProxyEnable", v.ProxyEnable, RegistryValueKind.DWord);
        Announce();
    }

    ProxyMarker? LoadMarker()
    {
        if (!File.Exists(markerFile)) return null;
        try { return JsonSerializer.Deserialize<ProxyMarker>(File.ReadAllText(markerFile)); }
        catch (JsonException)
        {
            // the file of 0.9.2-0.9.11: { ProxyEnable, ProxyServer, ProxyOverride, Ours }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(markerFile)); var r = doc.RootElement;
                string? S(string n) => r.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                return new ProxyMarker { Previous = new(r.TryGetProperty("ProxyEnable", out var e) && e.TryGetInt32(out var i) ? i : 0, S("ProxyServer"), S("ProxyOverride")), Ours = S("Ours") is { } o ? new() { o } : new() };
            }
            catch (JsonException) { return null; }
        }
    }

    void SaveMarker(ProxyMarker marker)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(markerFile)!); var tmp = markerFile + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { JsonSerializer.Serialize(f, marker); f.Flush(true); }   // on the disk before the registry changes
        File.Move(tmp, markerFile, true);
    }

    /// Sets the system proxy to `host:port`, recording the user's values first.
    public void Enable(string host, int port, string bypass = ProxyPlan.Bypass)
    {
        lock (_gate)
        {
            var (marker, write) = ProxyPlan.Apply(LoadMarker(), Read(), $"{host}:{port}", bypass);
            SaveMarker(marker); Write(write);
        }
    }

    /// Gives the setting back (safe to call any time; with no marker it does nothing). The outcome goes to the journal.
    public ProxyReleaseOutcome Restore()
    {
        lock (_gate)
        {
            var marker = LoadMarker(); var (outcome, write) = ProxyPlan.Release(marker, Read());
            if (write is not null) Write(write);
            if (marker is not null) try { File.Delete(markerFile); } catch (IOException) { }
            return outcome;
        }
    }
}
