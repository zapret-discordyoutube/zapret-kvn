using System.Runtime.InteropServices;
using System.Text;
namespace Kvn.Swap;

/// Which programs hold a file, from the Restart Manager of Windows (what an installer asks before «close these programs»). For the record only: nothing is closed. Plain buffers instead of marshalled structures: the launcher is native code.
public static class FileHolders
{
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, char[] key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr appList, uint services, IntPtr serviceList);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, byte[] info, out uint reasons);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    const int InfoSize = 668, NameAt = 12, NameBytes = 512;   // RM_PROCESS_INFO: the process id and its start time (12), the name (256 characters), the service name (64), four numbers

    /// «ZapretKVN (1234), MsMpEng (567)», or an empty string when Windows names nobody.
    public static string Of(string path)
    {
        try
        {
            if (RmStartSession(out var session, 0, new char[33]) != 0) return "";
            try
            {
                if (RmRegisterResources(session, 1, new[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return "";
                uint count = 8; var info = new byte[InfoSize * count]; if (RmGetList(session, out _, ref count, info, out _) != 0) return "";
                return string.Join(", ", Enumerable.Range(0, (int)count).Select(i => $"{Encoding.Unicode.GetString(info, i * InfoSize + NameAt, NameBytes).Split('\0')[0]} ({BitConverter.ToUInt32(info, i * InfoSize)})"));
            }
            finally { RmEndSession(session); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException) { return ""; }
    }
}
