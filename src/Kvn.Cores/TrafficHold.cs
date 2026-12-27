using System.Net;
using System.Runtime.InteropServices;
using System.Text;
namespace Kvn.Cores;

/// Holds the traffic of the computer for the seconds of a move between two cores in the TUN mode: the old adapter is gone, the next one does not stand yet, and Windows would send the requests of every program straight, from the
/// person's own address (3 to 4 requests each way, measured 2026-12-27; the owner allowed the hold the same day).
/// Filters of the Windows Filtering Platform in a DYNAMIC session: Windows itself removes them when the handle closes or the process ends, however it ends, so a crash can never leave the computer without a network.
/// Let through: the loopback, our own programs (they bring the next connection up), the local network and the service addresses of a network (DHCP, neighbours). A question to a DNS server of the local network is held too: the router passes it on.
/// Nested holds are one hold; it opens with the last of them or after `Limit`. A hold that cannot be made is logged and changes nothing: the move goes on as before.
public static class TrafficHold
{
    /// A move that takes longer has gone wrong, and a computer without a network is worse than what the hold prevents.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    static readonly object Gate = new(); static int _users, _dnsUsers; static IntPtr _engine; static ulong[] _dns = []; static Timer? _limit; static DateTime _since; static Action<string>? _log;
    public static bool Active { get { lock (Gate) return _engine != IntPtr.Zero; } }

    public static IDisposable Begin(IEnumerable<string> programs, Action<string> log)
    {
        lock (Gate)
        {
            if (_users++ == 0)
            {
                _log = log;
                try { _engine = Open(programs); _since = DateTime.UtcNow; if (_dnsUsers > 0) PermitDns(); _limit = new Timer(_ => Lift($"снята через {Limit.TotalSeconds:0} с, замена ещё идёт"), null, Limit, Timeout.InfiniteTimeSpan); log("[hold] трафик мимо VPN остановлен на время замены"); }
                catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { log("[hold] остановить трафик на время замены не удалось: " + e.Message); }
            }
        }
        return new Scope(() => { lock (Gate) if (--_users == 0) Lift(null); });
    }

    /// The system resolver is the last way to the name of a server (the protected one did not answer): for that one question the DNS service of Windows is let out.
    public static IDisposable LetSystemDnsOut()
    {
        lock (Gate) if (_dnsUsers++ == 0 && _engine != IntPtr.Zero) try { PermitDns(); } catch (InvalidOperationException e) { _log?.Invoke("[hold] " + e.Message); }
        return new Scope(() => { lock (Gate) if (--_dnsUsers == 0) { if (_engine != IntPtr.Zero) foreach (var id in _dns) FwpmFilterDeleteById0(_engine, id); _dns = []; } });
    }

    static void Lift(string? why)
    {
        lock (Gate)
        {
            _limit?.Dispose(); _limit = null; if (_engine == IntPtr.Zero) return;
            FwpmEngineClose0(_engine); _engine = IntPtr.Zero; _dns = []; _log?.Invoke($"[hold] {why ?? $"трафик снова идёт, остановка длилась {(DateTime.UtcNow - _since).TotalSeconds:0.0} с"}");
        }
    }

    sealed class Scope(Action end) : IDisposable { Action? _end = end; public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke(); }

    // ---- the filters ----
    static readonly Guid SubLayer = new("6b0f3d52-0e0b-4c0f-9a55-7a1d1f0c9e31");
    static readonly Guid ConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82"), ConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    static readonly Guid AppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971"), RemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045"), RemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b"), Flags = new("632ce23b-5167-435c-86d7-e903684aa80c");
    const uint Block = 0x1001, Permit = 0x1002; const int U8 = 1, U16 = 2, U32 = 3, Blob = 12, MaskV4 = 0x100, MaskV6 = 0x101, Equal = 0, AllSet = 6;
    static readonly string[] LocalV4 = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "224.0.0.0/4", "255.255.255.255/32"], LocalV6 = ["fe80::/10", "fc00::/7", "ff00::/8"];

    /// One condition of a filter: conditions with the same field are alternatives, different fields must all hold.
    readonly record struct Condition(Guid Field, int Match, int Type, long Value);

    static IntPtr Open(IEnumerable<string> programs)
    {
        using var memory = new Memory(); var engine = IntPtr.Zero;
        var session = memory.Take(72); Marshal.WriteInt32(session, 32, 1);   // FWPM_SESSION0 with FWPM_SESSION_FLAG_DYNAMIC
        Check(FwpmEngineOpen0(null, 10, IntPtr.Zero, session, out engine), "служба фильтрации Windows не открылась"); var ids = new List<IntPtr>();
        try
        {
            var layer = memory.Take(72); memory.Guid(layer, 0, SubLayer); Marshal.WriteIntPtr(layer, 16, memory.Text("Zapret KVN: замена сервера")); Marshal.WriteInt16(layer, 64, unchecked((short)0xFFFF));
            Check(FwpmSubLayerAdd0(engine, layer, IntPtr.Zero), "слой фильтров не добавлен");
            var ours = new List<Condition>(); foreach (var file in programs.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)) if (FwpmGetAppIdFromFileName0(file, out var id) == 0) { ids.Add(id); ours.Add(new(AppId, Equal, Blob, id.ToInt64())); }
            Check(FwpmTransactionBegin0(engine, 0), "фильтры не добавлены");
            foreach (var (at, local, mask) in new[] { (ConnectV4, LocalV4, MaskV4), (ConnectV6, LocalV6, MaskV6) })
            {
                Add(engine, at, 15, Permit, [new(Flags, AllSet, U32, 1)]); if (ours.Count > 0) Add(engine, at, 15, Permit, ours);
                Add(engine, at, 12, Block, [new(RemotePort, Equal, U16, 53)]); Add(engine, at, 10, Permit, local.Select(n => new Condition(RemoteAddress, Equal, mask, memory.Network(n).ToInt64())).ToList());
                Add(engine, at, 1, Block, []);
            }
            Check(FwpmTransactionCommit0(engine), "фильтры не приняты"); return engine;
        }
        catch (InvalidOperationException) { FwpmEngineClose0(engine); throw; }
        finally { foreach (var id in ids) { var p = id; FwpmFreeMemory0(ref p); } }
    }

    static void PermitDns() => _dns = [Add(_engine, ConnectV4, 14, Permit, [new(RemotePort, Equal, U16, 53)]), Add(_engine, ConnectV6, 14, Permit, [new(RemotePort, Equal, U16, 53)])];

    /// FWPM_FILTER0 (200 bytes on x64) with its conditions (FWPM_FILTER_CONDITION0, 40 bytes each).
    static ulong Add(IntPtr engine, Guid layer, byte weight, uint action, IReadOnlyList<Condition> conditions)
    {
        using var memory = new Memory(); var filter = memory.Take(200); var list = memory.Take(Math.Max(1, conditions.Count) * 40);
        for (int i = 0; i < conditions.Count; i++) { int o = i * 40; var c = conditions[i]; memory.Guid(list, o, c.Field); Marshal.WriteInt32(list, o + 16, c.Match); Marshal.WriteInt32(list, o + 24, c.Type); Marshal.WriteInt64(list, o + 32, c.Value); }
        Marshal.WriteIntPtr(filter, 16, memory.Text("Zapret KVN: замена сервера")); memory.Guid(filter, 64, layer); memory.Guid(filter, 80, SubLayer); Marshal.WriteInt32(filter, 96, U8); Marshal.WriteInt64(filter, 104, weight);
        Marshal.WriteInt32(filter, 112, conditions.Count); if (conditions.Count > 0) Marshal.WriteIntPtr(filter, 120, list); Marshal.WriteInt32(filter, 128, unchecked((int)action));
        Check(FwpmFilterAdd0(engine, filter, IntPtr.Zero, out var id), "фильтр не добавлен"); return id;
    }

    static void Check(uint code, string what) { if (code != 0) throw new InvalidOperationException($"{what} (0x{code:x8})"); }

    /// Zeroed native memory of one call, freed together.
    sealed class Memory : IDisposable
    {
        readonly List<IntPtr> _taken = new();
        public IntPtr Take(int size) { var p = Marshal.AllocHGlobal(size); _taken.Add(p); Marshal.Copy(new byte[size], 0, p, size); return p; }
        public IntPtr Text(string s) { var bytes = Encoding.Unicode.GetBytes(s + "\0"); var p = Take(bytes.Length); Marshal.Copy(bytes, 0, p, bytes.Length); return p; }
        public void Guid(IntPtr at, int offset, Guid value) => Marshal.Copy(value.ToByteArray(), 0, at + offset, 16);
        /// FWP_V4_ADDR_AND_MASK (address and mask in host order) or FWP_V6_ADDR_AND_MASK (16 bytes and the prefix length).
        public IntPtr Network(string cidr)
        {
            var n = IPNetwork.Parse(cidr); var bytes = n.BaseAddress.GetAddressBytes(); if (bytes.Length == 16) { var six = Take(20); Marshal.Copy(bytes, 0, six, 16); Marshal.WriteByte(six, 16, (byte)n.PrefixLength); return six; }
            var four = Take(8); Marshal.WriteInt32(four, 0, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes)); Marshal.WriteInt32(four, 4, unchecked((int)(uint.MaxValue << (32 - n.PrefixLength)))); return four;
        }
        public void Dispose() { foreach (var p in _taken) Marshal.FreeHGlobal(p); _taken.Clear(); }
    }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] static extern uint FwpmEngineOpen0(string? server, uint authentication, IntPtr identity, IntPtr session, out IntPtr engine);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerAdd0(IntPtr engine, IntPtr subLayer, IntPtr security);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterAdd0(IntPtr engine, IntPtr filter, IntPtr security, out ulong id);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterDeleteById0(IntPtr engine, ulong id);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
    [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionCommit0(IntPtr engine);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] static extern uint FwpmGetAppIdFromFileName0(string file, out IntPtr id);
    [DllImport("fwpuclnt.dll")] static extern void FwpmFreeMemory0(ref IntPtr memory);
}
