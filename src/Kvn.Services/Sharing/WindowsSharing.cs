using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
namespace Kvn.Services.Sharing;

/// One network connection as the «Общий доступ» of Windows (ICS) sees it. `Side`: 0 = the way out («public»), 1 = the network that is served («private»), null = not shared.
public sealed record SharedConnection(Guid Id, string Name, int? Side);

/// The classic connection sharing of Windows (ICS): address translation, DHCP and names for one served network. It takes any adapter as the way out, the TUN too. While the Mobile Hotspot of Windows runs it refuses everything with
/// 0x80040201 (measured on 2026-12-24 without any VPN: the hotspot holds the only sharing there is), so our access point is made without that hotspot (`WindowsHotspot`).
public static class WindowsSharing
{
    public const int Public = 0, Private = 1;

    public static IReadOnlyList<SharedConnection> Read() => With((_, c, p) => { bool on = c.SharingEnabled; return new SharedConnection(Guid.Parse(p.Guid), p.Name, on ? c.SharingConnectionType : null); });

    /// The way out becomes `way`, the served network `served`; whatever was shared before is switched off first (Windows allows one of each).
    public static void Share(Guid way, Guid served)
    {
        Off();
        try { Both(); }
        catch (COMException e) when (e.HResult == unchecked((int)0x80040201))
        {   // the way out before this one ended by itself (the core crashed): the service itself still holds it until it is asked to start anew
            Net("stop SharedAccess /y"); Net("start SharedAccess"); Off(); Both();
        }
        void Both() { Enable(way, Public); Enable(served, Private); }
        static void Enable(Guid id, int side) { if (!With((_, c, p) => { if (Guid.Parse(p.Guid) != id) return false; c.EnableSharing(side); return true; }).Contains(true)) throw new InvalidOperationException("Windows не видит сетевое подключение для общего доступа"); }
    }

    static void Net(string line)
    {
        using var net = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe"), line) { UseShellExecute = false, CreateNoWindow = true });
        if (net is not null && !net.WaitForExit(TimeSpan.FromSeconds(20))) net.Kill();
    }

    public static void Off() { With((_, c, _) => { if (c.SharingEnabled) c.DisableSharing(); return 0; }); ForgetGone(); }

    /// Windows keeps the role of an adapter that is gone. Our way out is a TUN, a new adapter at every connect: once the TUN of a sharing has vanished, every `EnableSharing` answers 0x80040201, for any adapter and after a restart of the
    /// program too, and the list of connections does not show why (found on the owner's PC on 2026-12-24). The record is in WMI only. Called after everything that exists has been switched off, so whatever is still marked is gone.
    static void ForgetGone()
    {
        var made = new List<object>(); object Keep(object? o) { made.Add(o ?? throw new InvalidOperationException("WMI не ответила")); return o; }
        static object? Call(object on, string name, System.Reflection.BindingFlags how, params object[] with) => on.GetType().InvokeMember(name, how, null, on, with, System.Globalization.CultureInfo.InvariantCulture);
        const System.Reflection.BindingFlags Do = System.Reflection.BindingFlags.InvokeMethod, Get = System.Reflection.BindingFlags.GetProperty, Set = System.Reflection.BindingFlags.SetProperty;
        try
        {
            var locator = Keep(Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)); var home = Keep(Call(locator, "ConnectServer", Do, ".", @"root\Microsoft\HomeNet"));
            var marked = Keep(Call(home, "ExecQuery", Do, "SELECT * FROM HNet_ConnectionProperties WHERE IsIcsPublic = TRUE OR IsIcsPrivate = TRUE")); var each = (System.Collections.IEnumerator)Keep(Call(marked, "_NewEnum", Get));   // the runtime hands the enumerator over as a .NET one
            while (each.MoveNext())
            {
                var record = Keep(each.Current); var fields = Keep(Call(record, "Properties_", Get));
                foreach (var name in new[] { "IsIcsPublic", "IsIcsPrivate" }) Call(Keep(Call(fields, "Item", Do, name)), "Value", Set, false);
                Call(record, "Put_", Do, 1);   // 1 = change what is there, never create
            }
        }
        finally { foreach (var o in made) if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
    }

    static List<T> With<T>(Func<INetConnection, INetSharingConfiguration, INetConnectionProps, T> read)
    {
        var type = Type.GetTypeFromCLSID(new Guid("5C63C1AD-3956-4FF8-8486-40034758315B")) ?? throw new InvalidOperationException("Общий доступ Windows недоступен");
        var manager = (INetSharingManager)Activator.CreateInstance(type)!; var result = new List<T>();
        try
        {
            var each = (IEnumVARIANT)manager.EnumEveryConnection.NewEnum; var one = new object[1];
            while (each.Next(1, one, IntPtr.Zero) == 0) { var connection = (INetConnection)one[0]; result.Add(read(connection, manager.ConfigurationOf(connection), manager.PropsOf(connection))); }
            return result;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    // netcon.h; the order of the members is the order of the table of the interface
    [ComImport, Guid("C08956A1-1CD3-11D1-B1C5-00805FC1270E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface INetConnection { }
    [ComImport, Guid("C08956B7-1CD3-11D1-B1C5-00805FC1270E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetSharingManager
    {
        bool SharingInstalled { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
        [return: MarshalAs(UnmanagedType.IUnknown)] object EnumPublicConnections(int flags);
        [return: MarshalAs(UnmanagedType.IUnknown)] object EnumPrivateConnections(int flags);
        INetSharingConfiguration ConfigurationOf(INetConnection connection);
        INetSharingEveryConnectionCollection EnumEveryConnection { get; }
        INetConnectionProps PropsOf(INetConnection connection);
    }
    [ComImport, Guid("33C4643C-7811-46FA-A89A-768597BD7223"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetSharingEveryConnectionCollection { object NewEnum { [return: MarshalAs(UnmanagedType.IUnknown)] get; } int Count { get; } }
    [ComImport, Guid("C08956B6-1CD3-11D1-B1C5-00805FC1270E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetSharingConfiguration { bool SharingEnabled { [return: MarshalAs(UnmanagedType.VariantBool)] get; } int SharingConnectionType { get; } void DisableSharing(); void EnableSharing(int type); }
    [ComImport, Guid("F4277C95-CE5B-463D-8167-5662D9BCAA72"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetConnectionProps { string Guid { [return: MarshalAs(UnmanagedType.BStr)] get; } string Name { [return: MarshalAs(UnmanagedType.BStr)] get; } }
}

/// The packet forwarding of one adapter. With it on, Windows ignores the binding of a socket to that adapter (`IP_UNICAST_IF`), and the core's own connections to the VPN server fall back into the TUN.
public static class AdapterForwarding
{
    const int RowSize = 168, FamilyAt = 0, IndexAt = 16, ForwardingAt = 41, SitePrefixAt = 144;
    [DllImport("iphlpapi.dll")] static extern int GetIpInterfaceEntry(byte[] row);
    [DllImport("iphlpapi.dll")] static extern int SetIpInterfaceEntry(byte[] row);

    static byte[]? Row(int index, bool v6)
    {
        var row = new byte[RowSize]; BitConverter.GetBytes((ushort)(v6 ? 23 : 2)).CopyTo(row, FamilyAt); BitConverter.GetBytes(index).CopyTo(row, IndexAt);
        return GetIpInterfaceEntry(row) == 0 ? row : null;
    }
    /// Null = the adapter has no such family.
    public static bool? Read(int index, bool v6) => Row(index, v6) is { } row ? row[ForwardingAt] != 0 : null;

    /// True when something was changed.
    public static bool Switch(int index, bool v6, bool on)
    {
        if (Row(index, v6) is not { } row || row[ForwardingAt] != 0 == on) return false;
        row[ForwardingAt] = (byte)(on ? 1 : 0); BitConverter.GetBytes(0).CopyTo(row, SitePrefixAt);   // the documentation: 0 for IPv4, else the call is refused; nothing here depends on it for IPv6
        int code = SetIpInterfaceEntry(row); if (code != 0) throw new System.ComponentModel.Win32Exception(code); return true;
    }
}
