namespace Kvn.Cores;

/// A core file that should be in the package is not there. Most often an antivirus took it (unsigned helper programs such as naive.exe are the usual victims), so the text says so and says how to get it back: the installer
/// rewrites the whole package, and the antivirus must be told to leave the program folder alone or the file will vanish again (a tester's PC, 2026-12-02: a healthy package, naive.exe absent, pings «н/д» without a reason).
public sealed class CoreMissingException(string exe, string dir) : Exception($"Не найден {exe} в папке ядер {dir}. Скорее всего, его удалил антивирус: добавьте папку программы в исключения и переустановите Zapret KVN (установщик вернёт все файлы).")
{
    public string File { get; } = exe;
}

/// The pinned native cores in one folder (same bundle as the Python app: sing-box, Xray, Hysteria, Amnezia, Naive, wintun, geo data).
public sealed class CoreBundle(string directory)
{
    public string Directory { get; } = directory;
    public string SingBox => Require("sing-box.exe");
    public string Xray => Require("xray.exe");
    public string Hysteria => Require("hysteria.exe");
    public string Amnezia => Require("zapret-amnezia.exe");
    public string Naive => Require("naive.exe");
    public string PathOf(string file) => System.IO.Path.Combine(Directory, file);
    string Require(string file) { var p = PathOf(file); return File.Exists(p) ? p : throw new CoreMissingException(file, Directory); }
}
