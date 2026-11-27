using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
namespace Kvn.Services;

/// The Windows system proxy for "proxy" mode. The previous values are saved to disk before the first change and put back on disconnect,
/// and also at the next launch if the app died while the proxy was on (otherwise the user is left with a dead proxy and no internet).
public sealed class SystemProxy(string backupFile)
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    sealed class Backup { public int ProxyEnable { get; set; } public string? ProxyServer { get; set; } public string? ProxyOverride { get; set; } public string Ours { get; set; } = ""; }

    [DllImport("wininet.dll", SetLastError = true)] static extern bool InternetSetOption(IntPtr h, int option, IntPtr buffer, int length);
    static void Refresh() { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); }

    public void Enable(string host, int port)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key, true);
        var ours = $"{host}:{port}";
        if (!File.Exists(backupFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
            File.WriteAllText(backupFile, JsonSerializer.Serialize(new Backup { ProxyEnable = (int)(k.GetValue("ProxyEnable") ?? 0), ProxyServer = k.GetValue("ProxyServer") as string, ProxyOverride = k.GetValue("ProxyOverride") as string, Ours = ours }));
        }
        k.SetValue("ProxyServer", ours); k.SetValue("ProxyOverride", "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.2*;172.30.*;172.31.*;192.168.*;<local>"); k.SetValue("ProxyEnable", 1, RegistryValueKind.DWord); Refresh();
    }

    /// Puts the saved values back. Safe to call any time; with no backup it does nothing.
    public void Restore()
    {
        if (!File.Exists(backupFile)) return;
        Backup? b; try { b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(backupFile)); } catch (JsonException) { b = null; }
        using (var k = Registry.CurrentUser.CreateSubKey(Key, true))
        {
            // Only undo our own change: if the user or another program set a different proxy meanwhile, leave theirs alone.
            if (b is not null && (k.GetValue("ProxyServer") as string) == b.Ours)
            {
                k.SetValue("ProxyEnable", b.ProxyEnable, RegistryValueKind.DWord);
                if (b.ProxyServer is null) k.DeleteValue("ProxyServer", false); else k.SetValue("ProxyServer", b.ProxyServer);
                if (b.ProxyOverride is null) k.DeleteValue("ProxyOverride", false); else k.SetValue("ProxyOverride", b.ProxyOverride);
                Refresh();
            }
        }
        try { File.Delete(backupFile); } catch (IOException) { }
    }
}
