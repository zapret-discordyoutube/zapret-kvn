namespace Kvn.Cores;

public sealed class CoreMissingException(string exe, string dir) : Exception($"Не найден {exe} в папке ядер {dir}");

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
