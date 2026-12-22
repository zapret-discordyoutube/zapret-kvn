// zipdir <folder> <zip>: zip a folder's contents with forward-slash entry names (Windows PowerShell 5.1 writes backslashes) — the portable build.
// zipdir --pack <folder> <out.kvnp>: the installer's payload (Kvn.Swap.PayloadPack: the file list, then all the files as one .xz stream made by 7-Zip); the portable `data` folder is left out.
if (args.Length == 3 && args[0] == "--pack")
{
    if (File.Exists(args[2])) File.Delete(args[2]);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    using (var output = File.Create(args[2])) { var (files, bytes) = Kvn.Swap.PayloadPack.Write(args[1], output, new[] { "data" }); Console.WriteLine($"packed {files} files, {bytes / 1048576.0:0.0} MB -> {new FileInfo(args[2]).Length / 1048576.0:0.0} MB in {watch.Elapsed.TotalSeconds:0} s"); }
    return 0;
}
if (args.Length != 2) { Console.Error.WriteLine("usage: zipdir <folder> <zip> | zipdir --pack <folder> <out.kvnp>"); return 2; }
if (File.Exists(args[1])) File.Delete(args[1]);
// by 7-Zip at its strongest Deflate: 4 MB less than .NET makes, and still a plain zip Windows opens by itself (entry names with forward slashes, non-Latin ones in UTF-8)
var start = new System.Diagnostics.ProcessStartInfo(Kvn.Swap.PayloadPack.SevenZip, ["a", "-tzip", "-mm=Deflate", "-mx=9", "-mcu=on", "-bso0", "-bsp0", Path.GetFullPath(args[1]), "."]) { WorkingDirectory = Path.GetFullPath(args[0]), UseShellExecute = false };
using (var p = System.Diagnostics.Process.Start(start)!) { p.WaitForExit(); if (p.ExitCode != 0) { Console.Error.WriteLine($"7-Zip ended with {p.ExitCode}"); return 1; } }
return 0;
