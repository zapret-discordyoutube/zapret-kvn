using System.Runtime.InteropServices;
namespace Kvn.Services.Sharing;

/// A device tried to join the access point of this PC and did not get in. The Wi-Fi Direct API tells only of those that did (`ConnectionRequested` comes after the password), so the page said «устройств пока нет» while a phone two rooms away
/// failed for two minutes (owner's PC, 2026-12-25: -74 dBm, the exchange of the keys ran out of time). Windows writes each such try into its Wi-Fi journal; every user may read it, and it calls us: nothing is polled.
/// A lost packet and a wrong password look the same there (0x48005), so the words name both.
public sealed class JoinRefusals : IDisposable
{
    public const string Journal = "Microsoft-Windows-WLAN-AutoConfig/Operational", Refused = "*[System[(EventID=20021)]]";
    const int FutureEvents = 1, Deliver = 1;
    delegate uint Callback(int action, IntPtr context, IntPtr entry);
    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr EvtSubscribe(IntPtr session, IntPtr signal, string channel, string query, IntPtr bookmark, IntPtr context, Callback callback, int flags);
    [DllImport("wevtapi.dll")] static extern bool EvtClose(IntPtr handle);

    readonly Callback _callback; IntPtr _handle; volatile bool _ended;   // the field keeps the callback alive for as long as Windows may call it
    JoinRefusals(Action seen) => _callback = (action, _, _) => { if (action == Deliver && !_ended) try { seen(); } catch (Exception) { } return 0; };   // the entry belongs to Windows and is not read: it names the device

    /// `seen` is called on a thread of Windows. Null and `why`: the journal is switched off or closed on this PC, the page then says what it always said.
    public static JoinRefusals? Watch(Action seen, out string why, string journal = Journal, string query = Refused)
    {
        why = ""; var watch = new JoinRefusals(seen);
        try { watch._handle = EvtSubscribe(IntPtr.Zero, IntPtr.Zero, journal, query, IntPtr.Zero, IntPtr.Zero, watch._callback, FutureEvents); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { why = e.Message; return null; }
        if (watch._handle != IntPtr.Zero) return watch; why = $"код {Marshal.GetLastWin32Error()}"; return null;
    }
    public void Dispose() { _ended = true; var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero); if (handle != IntPtr.Zero) EvtClose(handle); GC.KeepAlive(_callback); }
}
