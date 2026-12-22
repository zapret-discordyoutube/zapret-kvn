// zipdir --pack <folder> <out.kvnp>: the installer's payload (Kvn.Swap.PayloadPack: the file list, then all the files as one .xz stream made by 7-Zip); a `data` folder (left by a run from the stage) is left out.
// (Until 1.0.5 it also made the portable zip; since then the installer makes the portable copy itself, owner 2026-12-22.)
if (args.Length == 3 && args[0] == "--pack")
{
    if (File.Exists(args[2])) File.Delete(args[2]);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    using (var output = File.Create(args[2])) { var (files, bytes) = Kvn.Swap.PayloadPack.Write(args[1], output, new[] { "data" }); Console.WriteLine($"packed {files} files, {bytes / 1048576.0:0.0} MB -> {new FileInfo(args[2]).Length / 1048576.0:0.0} MB in {watch.Elapsed.TotalSeconds:0} s"); }
    return 0;
}
Console.Error.WriteLine("usage: zipdir --pack <folder> <out.kvnp>"); return 2;
