// kvn-packtool: the release side of the file-level updater (a thin shell over Kvn.Services.Updates.PackBuilder), plus a developer check.
//
//   kvn-packtool <app-folder> <out-folder> <version> <product> <channel> <key-id> [<installer-file>]
//       writes package-<version>.pack (the Brotli-compressed bytes of every file of app\, one after another) and update-manifest.json (the list to be SIGNED:
//       files with size, SHA-256, offset and compressed size in the pack, the pack itself, the installer). The signature (update-manifest.json.sig) is made
//       elsewhere with the owner's key (tools/publish_dev_release.py); this tool never sees a key.
//
//   kvn-packtool stage <package-root> <release-folder>
//       the real update path on a real installed copy without the network: plans from the folder's list against <root>\app, takes the changed files out of the
//       pack file by the same range logic, writes and verifies the changed files in <root>\update\files with their plan and the journal. The launcher (ZapretKVN.exe --apply-update) then puts them in place.
using System.Net;
using Kvn.Services.Updates;
using Kvn.Swap;

if (args.Length >= 3 && args[0] == "stage")
{
    string root = Path.GetFullPath(args[1]), release = Path.GetFullPath(args[2]);
    var manifest = ReleaseManifest.Parse(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(Path.Combine(release, ReleaseManifest.ManifestName))));
    var app = AppSwap.AppPath(root); var plan = UpdatePlan.Make(manifest, PackageInventory.Scan(app));
    Console.WriteLine($"plan: keep {plan.Keep.Count}, reuse {plan.Reuse.Count}, fetch {plan.Fetch.Count} ({plan.FetchBytes / 1048576.0:0.#} MB of {plan.PackBytes / 1048576.0:0.#} MB), installer: {plan.UseInstaller} ({plan.Reason})");
    using var http = new HttpClient(new FilePackHandler(Path.Combine(release, manifest.Pack!.Name)));
    AppSwap.EnsureLedger(root); var previous = OwnFiles.ReadLedger(root).Where(p => p.StartsWith(AppSwap.App + "\\", StringComparison.OrdinalIgnoreCase)).Select(p => p[(AppSwap.App.Length + 1)..]).ToList();
    var staged = await new PackFetcher(http).StageAsync(plan, manifest, "http://pack.local/pack", app, AppSwap.FilesPath(root), previous);
    AppSwap.MarkStaged(root, staged); Console.WriteLine($"staged {manifest.Version}: {staged.Ops.Count(o => o.Op == "add")} added, {staged.Ops.Count(o => o.Op == "replace")} replaced, {staged.Ops.Count(o => o.Op == "remove")} removed"); return 0;
}

//   kvn-packtool stage-feed <package-root> <installed-version>
//       the same path as the app's «Обновления» button against the REAL public feed over the real network: check the feed, verify the signed list, plan against <root>\app, download the changed
//       files by HTTP ranges from the release assets, build and verify the stage. Prints every step with the time it took (this is where a blocked host or a slow redirect shows).
if (args.Length >= 3 && args[0] == "stage-feed")
{
    string root = Path.GetFullPath(args[1]), installed = args[2]; var clock = System.Diagnostics.Stopwatch.StartNew(); void T(string m) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0} s] {m}");
    var agent = "ZapretKVN-Next/" + installed;
    var offer = await ReleaseRoutes.RunAsync(TimeSpan.FromSeconds(40), agent, 0, http => new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl).CheckAsync(UpdateSettings.FeedUrl, installed), T);
    if (offer is null) { T("the feed offers nothing newer than " + installed); return 0; }
    T($"offer {offer.Version}, signed list verified: {offer.Signed is not null}");
    var app = AppSwap.AppPath(root); var plan = UpdatePlan.Make(offer.Manifest, PackageInventory.Scan(app)); T($"plan: fetch {plan.Fetch.Count} files ({plan.FetchBytes / 1048576.0:0.#} MB of {plan.PackBytes / 1048576.0:0.#} MB), installer: {plan.UseInstaller} ({plan.Reason})");
    if (plan.UseInstaller || offer.Signed is null) { T("this release goes by the installer: not staged"); return 0; }
    double last = -1; var progress = new Progress<double>(p => { if (p - last >= 0.1 || p >= 1) { last = p; T($"progress {p * 100:0} %"); } });
    Directory.CreateDirectory(Path.Combine(root, AppSwap.UpdateDir)); StagedPlan? staged = null;
    await ReleaseRoutes.RunAsync(TimeSpan.FromMinutes(10), agent, 0, async http =>
    {
        var stall = new CancellationTokenSource(TimeSpan.FromSeconds(75)); var over = false;
        var fetcher = new PackFetcher(http, UpdateSettings.IsTrustedUrl) { WorkDirectory = Path.Combine(root, AppSwap.UpdateDir, "peer-work") };
        staged = await fetcher.StageAsync(plan, offer.Manifest, offer.Signed.UrlOf(offer.Manifest.Pack!.Name), app, AppSwap.FilesPath(root), null, new Progress<double>(p => { if (!over) { try { stall.CancelAfter(TimeSpan.FromSeconds(75)); } catch (ObjectDisposedException) { } } ((IProgress<double>)progress).Report(p); }), stall.Token); over = true; stall.Dispose(); return 0;
    }, T);
    if (staged is null) { T("not staged"); return 1; }
    AppSwap.MarkStaged(root, staged); T($"staged {offer.Manifest.Version}"); return 0;
}

if (args.Length < 6) { Console.Error.WriteLine("usage: kvn-packtool <app-folder> <out-folder> <version> <product> <channel> <key-id> [<installer-file>] | stage <package-root> <release-folder>"); return 2; }
var r = PackBuilder.Build(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), args[2], args[3], args[4], args[5], args.Length > 6 ? Path.GetFullPath(args[6]) : null);
Console.WriteLine($"{r.Files} files, {r.Bytes / 1048576} MB -> pack {r.PackedBytes / 1048576} MB; manifest {new FileInfo(r.ManifestPath).Length} bytes; compressed {r.Compressed}, from the cache {r.FromCache}");
return 0;

/// Answers the fetcher's range requests from the pack file on disk (206 with the exact bytes), so the real staging code runs without a network.
sealed class FilePackHandler(string packPath) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var range = request.Headers.Range?.Ranges.First(); long total = new FileInfo(packPath).Length, from = range?.From ?? 0, to = Math.Min(total - 1, range?.To ?? total - 1);
        var bytes = new byte[to - from + 1]; using (var f = File.OpenRead(packPath)) { f.Seek(from, SeekOrigin.Begin); f.ReadExactly(bytes); }
        var reply = new HttpResponseMessage(range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes) };
        return Task.FromResult(reply);
    }
}
