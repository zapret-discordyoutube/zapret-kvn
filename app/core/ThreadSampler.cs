using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Kvn.Core;

/// Where a thread of THIS process is, by Windows module, while it is stuck: «outside tracked operations» in a stall line (owner 2026-12-06: the window went black for seconds after a long time
/// in the background, the journal could only say that no tracked operation was open). Each sample takes the thread's instruction pointer and scans a copy of its stack for return addresses that
/// point into executable code of a loaded module, right after a call instruction; the module names, innermost first, say whether the window thread was drawing text (DWrite), in the graphics
/// driver, in XAML, in the .NET runtime, or waiting (ntdll at the top).
///
/// Safe by construction: the thread is never suspended (GetThreadContext on a running thread is served by the kernel through an APC, so a profiler-style deadlock with the garbage collector
/// cannot happen), and the stack is read only between the sampled stack pointer and the stack base, a range that is always committed. A sample of a thread that moved on is just stale, never a fault.
public sealed class ThreadSampler : IDisposable
{
    const uint ThreadGetContext = 0x0008, ThreadQueryLimited = 0x0800, ContextControl = 0x00100001; const int ContextSize = 1232, FlagsAt = 0x30, RspAt = 0x98, RipAt = 0xF8, StackBytes = 64 * 1024, Frames = 5;
    readonly IntPtr _thread; readonly unsafe void* _context; readonly ulong _stackBase; readonly byte[] _stack = new byte[StackBytes];
    readonly Dictionary<string, int> _signatures = new(); string? _example; int _samples;
    (ulong Start, ulong End, string Name, ulong Base)[] _code = Array.Empty<(ulong, ulong, string, ulong)>(); readonly List<IntPtr> _pinned = new();

    /// The native id of the thread to watch (GetCurrentThreadId on that thread). Disabled (Available false) on anything but x64 or when the thread cannot be opened.
    public unsafe ThreadSampler(uint nativeThreadId)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        _thread = OpenThread(ThreadGetContext | ThreadQueryLimited, false, nativeThreadId); if (_thread == IntPtr.Zero) return;
        var info = new ThreadBasicInformation();
        if (NtQueryInformationThread(_thread, 0, ref info, (uint)Marshal.SizeOf<ThreadBasicInformation>(), out _) != 0 || info.TebBaseAddress == IntPtr.Zero) { CloseHandle(_thread); _thread = IntPtr.Zero; return; }
        _stackBase = (ulong)Marshal.ReadIntPtr(info.TebBaseAddress, 8);   // NT_TIB.StackBase
        _context = NativeMemory.AlignedAlloc(ContextSize, 16);
    }

    public bool Available => _thread != IntPtr.Zero;

    /// Starts a new stall: forgets the previous samples and reads the module list again (a module loaded since the last stall is then known).
    public void Begin()
    {
        _signatures.Clear(); _example = null; _samples = 0; if (!Available) return;
        Unpin(); try { _code = CodeRanges(_pinned); } catch (Exception) { _code = Array.Empty<(ulong, ulong, string, ulong)>(); }
    }

    /// One sample; at most 400 per stall are kept.
    public unsafe void Sample()
    {
        if (!Available || _samples >= 400) return;
        new Span<byte>(_context, ContextSize).Clear(); *(uint*)((byte*)_context + FlagsAt) = ContextControl;
        if (!GetThreadContext(_thread, _context)) return;
        ulong rip = *(ulong*)((byte*)_context + RipAt), rsp = *(ulong*)((byte*)_context + RspAt);
        if (rsp == 0 || rsp >= _stackBase || _stackBase - rsp > 64UL * 1024 * 1024) return;
        int n = (int)Math.Min((ulong)StackBytes, _stackBase - rsp) & ~7; Marshal.Copy((IntPtr)(long)rsp, _stack, 0, n);
        var frames = new List<(string Name, ulong Offset)>(Frames) { Locate(rip) is { } top ? top : ("код .NET", 0) };
        for (int i = 0; i + 8 <= n && frames.Count < Frames; i += 8)
        {
            ulong value = BitConverter.ToUInt64(_stack, i);
            if (Locate(value) is { } f && f.Name != frames[^1].Name && AfterCall(value)) frames.Add(f);
        }
        var sig = string.Join(" ← ", frames.Select(f => f.Name)); _signatures[sig] = _signatures.GetValueOrDefault(sig) + 1; _samples++;
        if (_signatures[sig] == 1 && _signatures.Count == 1) _example = string.Join(" ← ", frames.Select(f => $"{f.Name}+0x{f.Offset:x}"));
    }

    /// The stall's picture for the journal, or null when nothing was sampled: the most frequent module chains with their share, and one sample with offsets (for a symbol lookup later).
    public string? Summary()
    {
        if (_samples == 0) return null;
        var top = _signatures.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {kv.Value * 100 / _samples}%");
        return $"окно было в (снимков {_samples}): {string.Join("; ", top)}" + (_example is null ? "" : $"; пример: {_example}");
    }

    /// The module (and the offset in it) that holds executable code at this address, or null.
    (string Name, ulong Offset)? Locate(ulong address) => Find(address) is int i and >= 0 ? (_code[i].Name, address - _code[i].Base) : null;
    int Find(ulong address)
    {
        int lo = 0, hi = _code.Length - 1;
        while (lo <= hi) { int mid = (lo + hi) >> 1; var r = _code[mid]; if (address < r.Start) hi = mid - 1; else if (address >= r.End) lo = mid + 1; else return mid; }
        return -1;
    }

    /// Whether the bytes right before this code address are a call instruction (so the value on the stack is a return address, not a stray pointer into code).
    unsafe bool AfterCall(ulong address)
    {
        int i = Find(address); if (i < 0 || address - _code[i].Start < 7) return false;
        byte* p = (byte*)address;
        if (p[-5] == 0xE8) return true;                                                     // call rel32
        if (p[-6] == 0xFF && p[-5] == 0x15) return true;                                    // call [rip+disp32]
        if (p[-2] == 0xFF && (p[-1] & 0xF8) == 0xD0) return true;                           // call reg
        if (p[-3] == 0xFF && (p[-2] & 0x38) == 0x10 && (p[-2] & 0xC0) == 0x40) return true; // call [reg+disp8]
        if (p[-6] == 0xFF && (p[-5] & 0x38) == 0x10 && (p[-5] & 0xC0) == 0x80) return true; // call [reg+disp32]
        if (p[-3] == 0xFF && (p[-2] & 0x38) == 0x10 && (p[-2] & 0xC0) == 0x00) return true; // call [reg] with a REX or SIB byte before
        return p[-2] == 0xFF && (p[-1] & 0x38) == 0x10 && (p[-1] & 0xC0) == 0x00;           // call [reg]
    }

    /// The executable sections of every loaded module, sorted by address (read from the PE headers in memory). Each module is pinned (its load count raised) until the next stall, so none can be
    /// unloaded while its headers or code bytes are read: reading an unloaded image would be an access violation, which ends the process.
    static (ulong, ulong, string, ulong)[] CodeRanges(List<IntPtr> pinned)
    {
        var list = new List<(ulong, ulong, string, ulong)>();
        using var me = Process.GetCurrentProcess();
        foreach (ProcessModule m in me.Modules)
        {
            var b = m.BaseAddress; string name = Path.GetFileNameWithoutExtension(m.ModuleName);
            if (!GetModuleHandleExW(FromAddress, b, out var handle) || handle != b) { if (handle != IntPtr.Zero) FreeLibrary(handle); continue; }   // gone since the list was taken: skipped
            pinned.Add(handle);
            int nt = Marshal.ReadInt32(b, 0x3C); if (Marshal.ReadInt32(b, nt) != 0x00004550) continue;
            int sections = Marshal.ReadInt16(b, nt + 6), optional = Marshal.ReadInt16(b, nt + 20); int table = nt + 24 + optional;
            for (int s = 0; s < sections; s++)
            {
                int at = table + s * 40; uint size = (uint)Marshal.ReadInt32(b, at + 8), rva = (uint)Marshal.ReadInt32(b, at + 12), flags = (uint)Marshal.ReadInt32(b, at + 36);
                if ((flags & 0x20000000) != 0 && size > 0) list.Add(((ulong)b + rva, (ulong)b + rva + size, name, (ulong)b));
            }
        }
        list.Sort((x, y) => x.Item1.CompareTo(y.Item1)); return list.ToArray();
    }

    void Unpin() { foreach (var h in _pinned) FreeLibrary(h); _pinned.Clear(); }
    public unsafe void Dispose() { Unpin(); if (_thread != IntPtr.Zero) CloseHandle(_thread); if (_context != null) NativeMemory.AlignedFree(_context); }

    [StructLayout(LayoutKind.Sequential)] struct ThreadBasicInformation { public int ExitStatus; public IntPtr TebBaseAddress; public IntPtr UniqueProcess, UniqueThread; public IntPtr AffinityMask; public int Priority, BasePriority; }
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    const uint FromAddress = 0x4;
    [DllImport("kernel32.dll")] static extern bool GetModuleHandleExW(uint flags, IntPtr address, out IntPtr module);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll")] static extern unsafe bool GetThreadContext(IntPtr thread, void* context);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr thread, int infoClass, ref ThreadBasicInformation info, uint length, out uint returned);
}
