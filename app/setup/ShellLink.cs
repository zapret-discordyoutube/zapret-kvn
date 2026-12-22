using System.Runtime.InteropServices;

namespace Setup;

/// A Windows shortcut through IShellLinkW and IPersistFile, called straight by their slots. The installer is trimmed (its own .NET went from 47 to 15 MB): `dynamic` over WScript.Shell needs reflection the trimmer cuts away.
static unsafe class ShellLink
{
    [DllImport("ole32.dll", ExactSpelling = true)] static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint obj);
    static readonly Guid Clsid = new("00021401-0000-0000-C000-000000000046"), IidLink = new("000214F9-0000-0000-C000-000000000046"), IidFile = new("0000010b-0000-0000-C000-000000000046");
    // IShellLinkW: SetDescription 7, SetWorkingDirectory 9, SetIconLocation 17, SetPath 20. IPersistFile: Save 6. IUnknown: QueryInterface 0, Release 2.
    static nint Slot(nint obj, int n) => (*(nint**)obj)[n];
    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    static void Text(nint obj, int slot, string value) { fixed (char* p = value) Check(((delegate* unmanaged[Stdcall]<nint, char*, int>)Slot(obj, slot))(obj, p)); }
    static void Release(nint obj) { if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj); }

    /// The shell's link object lives in a single-threaded apartment, the wizard installs on a pool thread: the shortcut is made on a thread of its own.
    public static void Create(string link, string target, string workDir, string description)
    {
        Exception? failed = null;
        var t = new Thread(() => { try { Make(link, target, workDir, description); } catch (Exception e) { failed = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (failed is not null) throw new IOException($"Не удалось создать ярлык {link}: {failed.Message}", failed);
    }

    static void Make(string link, string target, string workDir, string description)
    {
        nint obj = 0, disk = 0;
        try
        {
            Check(CoCreateInstance(Clsid, 0, 1 /* INPROC_SERVER */, IidLink, out obj));
            Text(obj, 20, target); Text(obj, 9, workDir); Text(obj, 7, description);
            fixed (char* p = target) Check(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(obj, 17))(obj, p, 0));
            var iid = IidFile; nint file; Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &file)); disk = file;
            fixed (char* p = link) Check(((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(disk, 6))(disk, p, 1));
        }
        finally { Release(disk); Release(obj); }
    }
}
