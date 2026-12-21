// zipdir <folder> <zip>: zip a folder's contents with forward-slash entry names (Windows PowerShell 5.1 writes backslashes) — the portable build.
// zipdir --pack <folder> <out.kvnp>: the installer's payload (Kvn.Swap.PayloadPack: the file list, then every file Brotli-compressed alone, from the shared pack cache); the portable `data` folder is left out.
using System.IO.Compression;
if (args.Length == 3 && args[0] == "--pack")
{
    if (File.Exists(args[2])) File.Delete(args[2]);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    using (var output = File.Create(args[2])) { var (files, bytes, fresh) = Kvn.Swap.PayloadPack.Write(args[1], output, new[] { "data" }); Console.Write($"{fresh} compressed now, the rest from the cache; "); Console.WriteLine($"packed {files} files, {bytes / 1048576.0:0.0} MB -> {new FileInfo(args[2]).Length / 1048576.0:0.0} MB in {watch.Elapsed.TotalSeconds:0} s"); }
    return 0;
}
if (args.Length != 2) { Console.Error.WriteLine("usage: zipdir <folder> <zip> | zipdir --pack <folder> <out.kvnp>"); return 2; }
if (File.Exists(args[1])) File.Delete(args[1]);
ZipFile.CreateFromDirectory(args[0], args[1], CompressionLevel.Optimal, includeBaseDirectory: false);
return 0;
