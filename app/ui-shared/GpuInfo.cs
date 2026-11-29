#if !WPF
using System.Runtime.InteropServices;
namespace Kvn.Ui;

/// Is there a real graphics adapter? The Windows App SDK compositor runs INSIDE the app: with a GPU it hands every animation frame to the card, without one it paints each frame on the CPU at the display rate (60 a second), so an animation that is free on a GPU
/// is expensive on a machine without one (measured on the GPU-less test VM, 2026-11-29: compositor loops 33-52 % of a core against 27 % for code at 20 frames). Asked once through DXGI; the software adapters (Basic Render Driver, WARP, the Hyper-V and remote-desktop display
/// adapters) do not count.
public static class GpuInfo
{
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1Fn(IntPtr self, IntPtr desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);

    static readonly Lazy<(bool Hardware, string Summary)> Probe = new(Detect);
    public static bool Hardware => Probe.Value.Hardware;
    /// Adapter names and the verdict, for the log.
    public static string Summary => Probe.Value.Summary;

    static IntPtr Method(IntPtr obj, int slot) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
    static (bool, string) Detect()
    {
        var names = new List<string>(); bool hardware = false; IntPtr factory = IntPtr.Zero;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");   // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero) return (false, "DXGI unavailable");
            var enumerate = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Fn>(Method(factory, 12));
            var desc = Marshal.AllocHGlobal(512);
            try
            {
                for (uint i = 0; enumerate(factory, i, out var adapter) == 0; i++)
                {
                    try
                    {
                        if (Marshal.GetDelegateForFunctionPointer<GetDesc1Fn>(Method(adapter, 10))(adapter, desc) != 0) continue;
                        string name = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0'); uint flags = (uint)Marshal.ReadInt32(desc, 128 * 2 + 4 * 4 + IntPtr.Size * 3 + 8);   // after Description, 4 UINTs, 3 SIZE_T, LUID
                        bool software = (flags & 2) != 0 || name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) || name.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) || name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("WARP", StringComparison.OrdinalIgnoreCase);
                        names.Add(name + (software ? " (software)" : "")); if (!software) hardware = true;
                    }
                    finally { Marshal.GetDelegateForFunctionPointer<ReleaseFn>(Method(adapter, 2))(adapter); }
                }
            }
            finally { Marshal.FreeHGlobal(desc); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException or AccessViolationException or InvalidOperationException) { return (false, "DXGI failed: " + e.GetType().Name); }
        finally { if (factory != IntPtr.Zero) Marshal.GetDelegateForFunctionPointer<ReleaseFn>(Method(factory, 2))(factory); }
        return (hardware, (hardware ? "GPU: " : "no GPU: ") + (names.Count == 0 ? "no adapters" : string.Join("; ", names)));
    }
}
#endif
