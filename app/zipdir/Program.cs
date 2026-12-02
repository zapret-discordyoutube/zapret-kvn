// zipdir <folder> <zip>: zip a folder's contents with forward-slash entry names (Windows PowerShell 5.1 writes backslashes).
using System.IO.Compression;
if (args.Length != 2) { Console.Error.WriteLine("usage: zipdir <folder> <zip>"); return 2; }
if (File.Exists(args[1])) File.Delete(args[1]);
ZipFile.CreateFromDirectory(args[0], args[1], CompressionLevel.Optimal, includeBaseDirectory: false);
return 0;
