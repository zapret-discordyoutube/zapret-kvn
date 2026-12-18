using System.Runtime.InteropServices;

namespace Kvn.Services;

/// Windows' own verdict on the network: the Network List Manager (the same NCSI check that draws the globe or the «Нет доступа к интернету» mark in the tray).
/// Used only after a connect failed and while the app waits for the network to come back (owner 2026-12-19: after a failed manual reconnect the app connects by itself once the PC's network is back):
/// on 2026-12-18 the owner's PC lost its network for a minute, its adapter kept an address and a gateway, so the adapter list alone said «network present» and no retry was armed.
public static class NetworkConnectivity
{
    const int Ipv4Internet = 0x40, Ipv6Internet = 0x400;

    /// True = Windows sees the internet, false = it does not, null = the question could not be asked (no NLM, a COM failure): the caller then trusts the adapter list alone.
    public static bool? InternetUp()
    {
        object? nlm = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: false); if (type is null) return null;
            nlm = Activator.CreateInstance(type); if (nlm is not INetworkListManager m) return null;
            return m.GetConnectivity(out var flags) < 0 ? null : (flags & (Ipv4Internet | Ipv6Internet)) != 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or NotSupportedException or PlatformNotSupportedException or TypeLoadException) { return null; }
        finally { if (nlm is not null && Marshal.IsComObject(nlm)) Marshal.ReleaseComObject(nlm); }
    }

    /// The network cannot carry a tunnel now: no adapter with an address and a gateway, or Windows says there is no internet.
    public static bool Down(Func<bool?>? internetUp = null) => NetworkFingerprint.Current().Length == 0 || (internetUp ?? InternetUp)() == false;

    /// netlistmgr.h, in vtable order after IDispatch; only GetConnectivity is called, the slots before it keep the order.
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetworkListManager
    {
        [PreserveSig] int GetNetworks(int flags, out IntPtr networks);
        [PreserveSig] int GetNetwork(Guid id, out IntPtr network);
        [PreserveSig] int GetNetworkConnections(out IntPtr connections);
        [PreserveSig] int GetNetworkConnection(Guid id, out IntPtr connection);
        [PreserveSig] int IsConnectedToInternet(out short connected);
        [PreserveSig] int IsConnected(out short connected);
        [PreserveSig] int GetConnectivity(out int connectivity);
    }
}
