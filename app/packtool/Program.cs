// kvn-packtool: the release side of the file-level updater (a thin shell over Kvn.Services.Updates.PackBuilder).
//   package-<version>.pack   the Brotli-compressed bytes of every file of app\, one after another
//   update-manifest.json     the list to be SIGNED: files with size, SHA-256, offset and compressed size in the pack, the pack itself, the installer
// Usage: kvn-packtool <app-folder> <out-folder> <version> <product> <channel> <key-id> [<installer-file>]
// The signature (`update-manifest.json.sig`) is made elsewhere with the owner's key; this tool never sees a key.
if (args.Length < 6) { Console.Error.WriteLine("usage: kvn-packtool <app-folder> <out-folder> <version> <product> <channel> <key-id> [<installer-file>]"); return 2; }
var r = Kvn.Services.Updates.PackBuilder.Build(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), args[2], args[3], args[4], args[5], args.Length > 6 ? Path.GetFullPath(args[6]) : null);
Console.WriteLine($"{r.Files} files, {r.Bytes / 1048576} MB -> pack {r.PackedBytes / 1048576} MB; manifest {new FileInfo(r.ManifestPath).Length} bytes");
return 0;
