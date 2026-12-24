using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Kvn.Services.Sharing;
using Kvn.Services.Updates;
using Kvn.Swap;
using Xunit;
namespace Kvn.Tests;

/// The package folders are REAL: the app folder of the published Dev 1 build and the app folder of a fresh build (`tools/win10_pack.ps1`). Nothing here is an invented file tree; where the two folders are not on this machine the tests are skipped, an honest "unproven".
public sealed class RealPackagesFactAttribute : FactAttribute
{
    public static string Old => Environment.GetEnvironmentVariable("KVN_UPD_OLD") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-updater-data\1.0.4\app"   /* a release people really update from; Dev 1 of 2026-12-01 shares almost nothing with the smaller 1.0.5, so «the whole pack travelled» was true for it */;
    public static string New => Environment.GetEnvironmentVariable("KVN_UPD_NEW") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-next\dist\stage\app";
    public RealPackagesFactAttribute() { if (!File.Exists(Path.Combine(Old, "ZapretKVN.exe")) || !File.Exists(Path.Combine(New, "ZapretKVN.exe"))) Skip = "no real package folders here (KVN_UPD_OLD, KVN_UPD_NEW)"; }
}

/// A real server on a real socket that serves one file with HTTP ranges; optionally it cuts the first body in the middle or flips a byte inside a region (a hacked mirror).
sealed class RangeServer : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0); readonly string _file; readonly CancellationTokenSource _cts = new(); readonly Task _loop;
    public long CutFirstAfter = -1, FlipAt = -1; public int SilentRequests; public int Requests; public long BytesSent; int _served; readonly List<string> _ranges = new();
    public IReadOnlyList<string> Ranges { get { lock (_ranges) return _ranges.ToList(); } }
    public RangeServer(string file) { _file = file; _listener.Start(); _loop = Task.Run(Loop); }
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/pack";
    async Task Loop() { while (!_cts.IsCancellationRequested) { TcpClient c; try { c = await _listener.AcceptTcpClientAsync(_cts.Token); } catch (Exception) { return; } _ = Task.Run(() => Handle(c)); } }
    async Task Handle(TcpClient client)
    {
        using var _ = client; await using var stream = client.GetStream(); var head = new StringBuilder(); var one = new byte[1];
        try
        {
            while (!head.ToString().EndsWith("\r\n\r\n")) { if (await stream.ReadAsync(one) == 0) return; head.Append((char)one[0]); }
            Interlocked.Increment(ref Requests); long total = new FileInfo(_file).Length, from = 0, to = total - 1; bool ranged = false;
            foreach (var line in head.ToString().Split("\r\n")) if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) { var r = line[13..].Split('-'); from = long.Parse(r[0]); to = Math.Min(total - 1, long.Parse(r[1])); ranged = true; lock (_ranges) _ranges.Add($"{from}-{to}"); }
            int number = Interlocked.Increment(ref _served); bool cut = (number == 1 || number <= SilentRequests) && CutFirstAfter >= 0;
            var header = $"HTTP/1.1 {(ranged ? "206 Partial Content" : "200 OK")}\r\nContent-Length: {to - from + 1}\r\n{(ranged ? $"Content-Range: bytes {from}-{to}/{total}\r\n" : "")}Connection: close\r\n\r\n"; await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
            await using var f = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read); f.Seek(from, SeekOrigin.Begin); var buf = new byte[64 * 1024]; long left = to - from + 1, sent = 0;
            while (left > 0)
            {
                int n = await f.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left))); if (n == 0) break;
                if (FlipAt >= from + sent && FlipAt < from + sent + n) buf[FlipAt - from - sent] ^= 0x5A;   // only inside the chunk that holds the byte
                if (cut && sent + n > CutFirstAfter) { await stream.WriteAsync(buf.AsMemory(0, (int)Math.Max(0, CutFirstAfter - sent))); if (number <= SilentRequests) await stream.ReadAsync(one, _cts.Token); return; }   // silent: the connection stays open and brings nothing more
                await stream.WriteAsync(buf.AsMemory(0, n)); left -= n; sent += n; Interlocked.Add(ref BytesSent, n);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
    }
    public void Dispose() { _cts.Cancel(); _listener.Stop(); }
}

public class UpdaterTests : IDisposable
{
    readonly string _work = Path.Combine(Path.GetTempPath(), "kvn-upd-" + Guid.NewGuid().ToString("N")[..8]);
    public UpdaterTests() => Directory.CreateDirectory(_work);
    public void Dispose() { try { Directory.Delete(_work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    // One pack of the new build, made once per run: the real build, the real compressor, the real list shape.
    static readonly Lazy<(string Dir, Manifest Manifest)> Release = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-upd-release-" + Guid.NewGuid().ToString("N")[..8]); var r = PackBuilder.Build(RealPackagesFactAttribute.New, dir, "0.9.0.99", "zapret-kvn-next", "dev", "kvn-2026a", null, CompressionLevel.Fastest);
        return (dir, ReleaseManifest.Parse(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(r.ManifestPath))));
    });

    static IReadOnlyDictionary<string, InstalledFile> Files(string dir) => PackageInventory.Scan(dir);
    /// The files a staging writes: only what the new version adds or changes (reused under another name, or fetched). Unchanged files are never copied or linked.
    static List<FileEntry> Wanted(UpdatePlan p) => p.Reuse.Select(r => r.Entry).Concat(p.Fetch).ToList();
    static void StagedExactly(string filesDir, UpdatePlan plan)
    {
        var built = Files(filesDir); var wanted = Wanted(plan); Assert.Equal(wanted.Count, built.Count);
        foreach (var e in wanted) { Assert.Equal(e.Sha256, built[e.Path].Sha256); Assert.Equal(e.Size, built[e.Path].Size); }
    }

    [RealPackagesFact]
    public void The_plan_names_exactly_the_files_that_really_differ_between_two_real_builds()
    {
        var (_, manifest) = Release.Value; var old = Files(RealPackagesFactAttribute.Old); var plan = UpdatePlan.Make(manifest, old);
        Assert.Equal(manifest.Files.Count, plan.Keep.Count + plan.Reuse.Count + plan.Fetch.Count);
        foreach (var e in plan.Keep) Assert.Equal(e.Sha256, old[e.Path].Sha256);                                   // kept: really the same bytes at the same path
        foreach (var e in plan.Fetch) Assert.True(!old.TryGetValue(e.Path, out var o) || o.Sha256 != e.Sha256);       // fetched: really different or absent
        foreach (var (e, from) in plan.Reuse) Assert.Equal(e.Sha256, old[from].Sha256);
        Assert.Equal(plan.Fetch.GroupBy(f => f.Sha256).Sum(g => g.First().ZSize), plan.FetchBytes);   // identical contents count once
        Assert.NotEmpty(plan.Fetch);                        // two different builds: something changed
        Assert.NotEmpty(plan.Keep);                         // and a lot did not: that is the point of the file-level update
        Assert.True(plan.FetchBytes < plan.PackBytes, $"nothing saved: {plan.FetchBytes} of {plan.PackBytes}");
    }

    [RealPackagesFact]
    public async Task Stage_writes_only_the_changed_files_from_ranges_each_equal_to_the_signed_list_and_unchanged_files_are_not_touched()
    {
        var (dir, manifest) = Release.Value; var old = Files(RealPackagesFactAttribute.Old); var plan = UpdatePlan.Make(manifest, old);
        using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name)); var stage = Path.Combine(_work, "stage");
        var staged = await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, RealPackagesFactAttribute.Old, stage);
        StagedExactly(stage, plan); Assert.True(Files(stage).Count < manifest.Files.Count, "unchanged files must not be copied into the staging folder");
        Assert.Equal(Wanted(plan).Count, staged.Ops.Count(o => o.Op != "remove")); Assert.Equal(manifest.Files.Count, staged.Files.Count);
        foreach (var op in staged.Ops.Where(o => o.Op == "remove")) Assert.DoesNotContain(manifest.Files, f => f.Path.Equals(op.Path, StringComparison.OrdinalIgnoreCase));   // removed: really gone from the new list
        Assert.True(server.BytesSent <= plan.FetchBytes + server.Ranges.Count * (long)PackFetcher.MaxGap, $"sent {server.BytesSent}, the plan said {plan.FetchBytes}");   // only the changed files travel (plus small gaps inside a range)
        // What the old build has already does not travel. A share of the pack is no measure: a release with new cores (1.0.12, 2026-12-23) changes more than half of the bytes and is still right.
        long kept = plan.Keep.Where(k => !plan.Fetch.Any(f => f.Sha256 == k.Sha256)).GroupBy(k => k.Sha256).Sum(g => g.First().ZSize); Assert.True(kept > 0, "two releases share no file at all");
        Assert.True(server.BytesSent <= manifest.Pack.Size - kept + server.Ranges.Count * (long)PackFetcher.MaxGap, $"sent {server.BytesSent} of {manifest.Pack.Size}, though {kept} were on the disk already");
    }

    /// A message loop like the window's: its context posts to one thread, the way `DispatcherQueueSynchronizationContext` does.
    sealed class LoopContext : SynchronizationContext, IDisposable
    {
        readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Cb, object? State)> _queue = new(); readonly Thread _thread;
        public LoopContext() { _thread = new Thread(() => { SetSynchronizationContext(this); foreach (var (cb, st) in _queue.GetConsumingEnumerable()) cb(st); }) { IsBackground = true }; _thread.Start(); }
        public override void Post(SendOrPostCallback d, object? state) { try { _queue.Add((d, state)); } catch (InvalidOperationException) { } }
        public void Dispose() { _queue.CompleteAdding(); }
    }

    /// Owner's PC, Dev 22 -> 27 (2026-11-30): the window did not answer for 3141 ms of a staging, ending exactly when «staged by files» was written. The staging was started from the window's thread and, with no `ConfigureAwait(false)`,
    /// came back to it after every download: the clearing of the old folder, 900 hard links and the second pass over the whole folder (every file hashed again) all ran on the thread that draws the window.
    [RealPackagesFact]
    public async Task Staging_started_from_the_window_thread_never_keeps_that_thread_busy()
    {
        var (dir, manifest) = Release.Value; var plan = UpdatePlan.Make(manifest, Files(RealPackagesFactAttribute.Old));
        using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name)); var stage = Path.Combine(_work, "stage-ui");
        using var ui = new LoopContext(); var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); double worst = 0;
        ui.Post(async _ => { try { await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, RealPackagesFactAttribute.Old, stage); done.SetResult(); } catch (Exception e) { done.SetException(e); } }, null);
        while (!done.Task.IsCompleted)
        {
            var answered = new ManualResetEventSlim(false); var sent = System.Diagnostics.Stopwatch.GetTimestamp(); ui.Post(_ => answered.Set(), null); answered.Wait(TimeSpan.FromSeconds(60));
            worst = Math.Max(worst, System.Diagnostics.Stopwatch.GetElapsedTime(sent).TotalMilliseconds); await Task.Delay(20);
        }
        await done.Task; StagedExactly(stage, plan);
        Assert.True(worst < 250, $"the window thread did not answer for {worst:0} ms while the update was staged");
    }

    /// The owner's PC, 2026-12-21: the VPN route stopped in the middle of the pack and the staging waited for it for ever. A route that keeps the connection open and says nothing must cost its limit once, not an evening.
    [RealPackagesFact]
    public async Task A_download_that_goes_silent_is_asked_again_and_a_route_that_stays_silent_is_given_up()
    {
        var (dir, manifest) = Release.Value; var plan = UpdatePlan.Make(manifest, Files(RealPackagesFactAttribute.Old)); var packFile = Path.Combine(dir, manifest.Pack!.Name); long part = Math.Max(1, plan.Fetch.Min(f => f.ZSize) / 2);
        using (var once = new RangeServer(packFile) { CutFirstAfter = part, SilentRequests = 1 })
        {
            var stage = Path.Combine(_work, "stage-silent"); var clock = System.Diagnostics.Stopwatch.StartNew();
            await new PackFetcher(new HttpClient { Timeout = TimeSpan.FromMinutes(30) }) { StallLimit = TimeSpan.FromSeconds(2) }.StageAsync(plan, manifest, once.Url, RealPackagesFactAttribute.Old, stage);
            StagedExactly(stage, plan); Assert.True(once.Requests > 1, "the silence should have cost a second request"); Assert.True(clock.Elapsed > TimeSpan.FromSeconds(1.9));
        }
        using (var dead = new RangeServer(packFile) { CutFirstAfter = 1, SilentRequests = int.MaxValue })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAsync<IOException>(() => new PackFetcher(new HttpClient { Timeout = TimeSpan.FromMinutes(30) }) { StallLimit = TimeSpan.FromSeconds(1) }.StageAsync(plan, manifest, dead.Url, RealPackagesFactAttribute.Old, Path.Combine(_work, "stage-dead")));   // an IOException: the ladder of routes takes the next one
            Assert.Equal(PackFetcher.Retries, dead.Requests); Assert.True(clock.Elapsed < TimeSpan.FromMinutes(1), $"gave up only after {clock.Elapsed}");
        }
    }

    [RealPackagesFact]
    public async Task A_cut_connection_is_resumed_and_a_hacked_mirror_is_refused_with_nothing_left_to_swap()
    {
        var (dir, manifest) = Release.Value; var plan = UpdatePlan.Make(manifest, Files(RealPackagesFactAttribute.Old)); var packFile = Path.Combine(dir, manifest.Pack!.Name);
        using (var cutting = new RangeServer(packFile) { CutFirstAfter = Math.Max(1, plan.FetchBytes / 3) })
        {
            var stage = Path.Combine(_work, "stage-cut"); await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, cutting.Url, RealPackagesFactAttribute.Old, stage);
            StagedExactly(stage, plan); Assert.True(cutting.Requests > 1, "the cut should have cost a second request");
        }
        var victim = plan.Fetch.OrderByDescending(f => f.ZSize).First();
        using (var hacked = new RangeServer(packFile) { FlipAt = victim.Offset + victim.ZSize / 2 })
        {
            var stage = Path.Combine(_work, "stage-hacked"); var ex = await Assert.ThrowsAsync<UpdateException>(() => new PackFetcher(new HttpClient()).StageAsync(plan, manifest, hacked.Url, RealPackagesFactAttribute.Old, stage));
            Assert.Equal("hash", ex.Code);
            Assert.False(File.Exists(Path.Combine(stage, victim.Path.Replace('/', '\\'))), "a file that failed its check must not stay in the staging folder");
        }
    }

    [RealPackagesFact]
    public async Task Files_come_from_a_neighbour_by_hash_and_the_release_host_is_not_asked_for_them()
    {
        var (dir, manifest) = Release.Value; var plan = UpdatePlan.Make(manifest, Files(RealPackagesFactAttribute.Old));
        // the new build has hundreds of changed files: two streams would answer 503 to some and they would (correctly) fall back to the host
        using var peer = new ShareServer(new InstalledFiles(RealPackagesFactAttribute.New, manifest.Files), "127.0.0.1", 0, null, true, maxStreams: 8); peer.Start();
        using var dead = new RangeServer(Path.Combine(dir, manifest.Pack!.Name)); dead.Dispose();    // closed: any request to the release host would fail
        var fetcher = new PackFetcher(new HttpClient()) { Neighbours = new[] { new Neighbour("127.0.0.1", peer.Port) }, WorkDirectory = Path.Combine(_work, "peer") }; var stage = Path.Combine(_work, "stage-peer");
        try { await fetcher.StageAsync(plan, manifest, dead.Url, RealPackagesFactAttribute.Old, stage); }
        catch (HttpRequestException)
        {
            var absent = plan.Fetch.Where(f => !File.Exists(Path.Combine(stage, f.Path.Replace('/', '\\')))).ToList();
            Assert.Fail($"not all from the neighbour: fetch {plan.Fetch.Count} (distinct {plan.Fetch.Select(f => f.Sha256).Distinct().Count()}), from neighbours {fetcher.FromNeighbours.Files}, absent {absent.Count}; neighbour notes: " + string.Join(" | ", fetcher.NeighbourNotes.Take(6)));
        }
        StagedExactly(stage, plan);
        Assert.Equal(plan.Fetch.Select(f => f.Sha256).Distinct().Count(), fetcher.FromNeighbours.Files);   // one transfer per distinct content
    }

    // ----- the apply: a real package root with the real Dev 1 folder, the changed files staged by the fetcher, the launcher puts them in place file by file -----
    async Task<(string Root, Manifest Manifest, StagedPlan Plan)> RootWithStage()
    {
        var (dir, manifest) = Release.Value; var root = Path.Combine(_work, "root-" + Guid.NewGuid().ToString("N")[..6]); var app = AppSwap.AppPath(root); Directory.CreateDirectory(app);
        foreach (var f in Directory.EnumerateFiles(RealPackagesFactAttribute.Old, "*", SearchOption.AllDirectories)) { var d = Path.Combine(app, Path.GetRelativePath(RealPackagesFactAttribute.Old, f)); Directory.CreateDirectory(Path.GetDirectoryName(d)!); File.Copy(f, d); }
        File.Copy(Path.Combine(RealPackagesFactAttribute.Old, "ZapretKVN.exe"), Path.Combine(root, AppSwap.LauncherName));   // a real exe stands in for the launcher at the root
        AppSwap.EnsureLedger(root);
        var previous = OwnFiles.ReadLedger(root).Where(p => p.StartsWith("app\\", StringComparison.OrdinalIgnoreCase)).Select(p => p[4..]).ToList();
        var plan = UpdatePlan.Make(manifest, Files(app)); using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name));
        var staged = await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, AppSwap.FilesPath(root), previous); AppSwap.MarkStaged(root, staged);
        return (root, manifest, staged);
    }
    static bool Matches(string app, Manifest m) { var f = Files(app); return f.Count == m.Files.Count && m.Files.All(e => f.TryGetValue(e.Path, out var x) && x.Sha256 == e.Sha256); }
    static bool Same(IReadOnlyDictionary<string, InstalledFile> before, string app) { var now = Files(app); return now.Count == before.Count && before.All(kv => now.TryGetValue(kv.Key, out var x) && x.Sha256 == kv.Value.Sha256); }
    static List<string> LedgerApp(string root) => OwnFiles.ReadLedger(root).Where(p => p.StartsWith("app\\", StringComparison.OrdinalIgnoreCase)).Select(p => p[4..].Replace('\\', '/')).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    [RealPackagesFact]
    public async Task The_launcher_puts_the_changed_files_in_place_keeps_the_old_ones_aside_and_a_confirmed_start_deletes_them_by_name()
    {
        var (root, manifest, staged) = await RootWithStage(); var app = AppSwap.AppPath(root); var oldFiles = Files(app);
        var untouched = manifest.Files.First(e => oldFiles.TryGetValue(e.Path, out var o) && o.Sha256 == e.Sha256); var untouchedPath = Path.Combine(app, untouched.Path.Replace('/', '\\')); var stamp = File.GetLastWriteTimeUtc(untouchedPath);
        Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(root)); Assert.True(Matches(app, manifest));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(untouchedPath));   // an unchanged file is never rewritten
        foreach (var op in staged.Ops.Where(o => o.Op != "add")) Assert.Equal(oldFiles[op.Path].Sha256, Files(AppSwap.BackupPath(root))[op.Path].Sha256);   // every replaced or removed file waits in the backup, intact
        Assert.Equal(manifest.Files.Select(f => f.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase), LedgerApp(root), StringComparer.OrdinalIgnoreCase);   // the ledger names exactly the new version
        Assert.False(Directory.Exists(AppSwap.FilesPath(root)) && Directory.EnumerateFiles(AppSwap.FilesPath(root), "*", SearchOption.AllDirectories).Any(), "every staged file went into app");
        Assert.Equal(SwapOutcome.Launch, AppSwap.Resolve(root)); Assert.Equal(1, AppSwap.Read(root)!.Attempts);   // started, not confirmed yet
        AppSwap.WriteOk(root, manifest.Version); Assert.Equal(SwapOutcome.Confirmed, AppSwap.Resolve(root)); Assert.False(Directory.Exists(AppSwap.BackupPath(root)), "the backup goes, file by file");
        Assert.Equal(SwapOutcome.Nothing, AppSwap.Resolve(root)); Assert.Equal("confirmed", AppSwap.Read(root)!.Phase); Assert.True(Matches(app, manifest));
    }

    /// A STABLE release is three-part («0.9.1») in the signed list and the journal, the running app reports the assembly's four parts («0.9.1.0»): the confirmation must still reach the launcher, or the first stable-to-stable update would be rolled back.
    /// The journal here is a swap made by a 0.9.x launcher (whole folders, `app.prev`): a 1.0 launcher confirms it and removes `app.prev` file by file.
    [Fact]
    public void A_three_part_stable_version_is_confirmed_by_the_four_part_assembly_version()
    {
        foreach (var (listed, running) in new[] { ("0.9.1", "0.9.1.0"), ("0.9.2", "0.9.2.0"), ("0.9.0.41", "0.9.0.41") })
        {
            var root = Path.Combine(_work, "confirm-" + Guid.NewGuid().ToString("N")[..6]); var app = AppSwap.AppPath(root); Directory.CreateDirectory(app); File.WriteAllText(Path.Combine(root, AppSwap.LauncherName), "launcher");
            Directory.CreateDirectory(Path.Combine(root, AppSwap.Prev)); File.WriteAllText(Path.Combine(root, AppSwap.Prev, "old.dll"), "old"); AppSwap.Write(root, new SwapJournal("swapped", listed));
            var files = new Kvn.Services.Updates.FileUpdater(app, _work); Assert.NotNull(files.Root);
            files.Confirm("0.0.1.0"); Assert.False(File.Exists(Path.Combine(root, AppSwap.UpdateDir, AppSwap.OkName)), "another version must not confirm");
            files.Confirm(running); Assert.Equal(listed, File.ReadAllText(Path.Combine(root, AppSwap.UpdateDir, AppSwap.OkName)).Trim());
            Assert.Equal(SwapOutcome.Confirmed, AppSwap.Resolve(root)); Assert.Equal("confirmed", AppSwap.Read(root)!.Phase); Assert.False(Directory.Exists(Path.Combine(root, AppSwap.Prev)));
        }
    }

    /// The owner's PC 2026-12-02 (`Downloads\Zapret KVN`): after an aborted staging the old stage folder could be neither deleted nor renamed, so no update could be prepared. Now a retry keeps every staged file that is already right, even one held open.
    [RealPackagesFact]
    public async Task A_retry_of_the_staging_keeps_a_held_file_that_is_already_right()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var filesDir = AppSwap.FilesPath(root); var (dir, _) = Release.Value;
        var plan = UpdatePlan.Make(manifest, Files(app)); var held = Path.Combine(filesDir, Wanted(plan).First().Path.Replace('/', '\\'));
        using var hold = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name));
        await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, filesDir);
        StagedExactly(filesDir, plan);
    }

    /// A held file in the staging folder that the new plan does not want cannot be deleted: the staging says so and nothing half-built is announced.
    [RealPackagesFact]
    public async Task A_held_stray_file_in_the_staging_folder_stops_the_staging_with_a_clear_reason()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var filesDir = AppSwap.FilesPath(root); var (dir, _) = Release.Value;
        var plan = UpdatePlan.Make(manifest, Files(app)); var keep = plan.Keep.OrderBy(e => e.Size).First();
        var stray = Path.Combine(filesDir, keep.Path.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(stray)!); File.Copy(Path.Combine(app, keep.Path.Replace('/', '\\')), stray, true);   // a real file the plan does not stage
        using var hold = new FileStream(stray, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name)); AppSwap.InvalidateStaged(root);
        var failure = await Assert.ThrowsAsync<UpdateException>(() => new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, filesDir));
        Assert.Equal("stage", failure.Code); Assert.Equal(SwapOutcome.Nothing, AppSwap.Resolve(root));
    }

    /// The owner's PC 2026-12-02: three stagings within six seconds in the same folder. They must run one after another and end with exactly the changed files.
    [RealPackagesFact]
    public async Task A_burst_of_simultaneous_stagings_runs_one_at_a_time_and_ends_with_exactly_the_changed_files()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var filesDir = AppSwap.FilesPath(root); var (dir, _) = Release.Value;
        var plan = UpdatePlan.Make(manifest, Files(app)); using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, filesDir)));
        StagedExactly(filesDir, plan);
    }

    /// The launcher removes the leftovers of the 0.9.x scheme (the full staging copy, a rejected folder) file by file at the start, and never touches a plan that waits to be applied.
    [RealPackagesFact]
    public async Task The_launcher_removes_old_leftovers_but_never_a_plan_that_waits_to_be_applied()
    {
        var (root, _, staged) = await RootWithStage(); var legacy = AppSwap.StagePath(root); Directory.CreateDirectory(legacy); File.Copy(Path.Combine(AppSwap.AppPath(root), "ZapretKVN.exe"), Path.Combine(legacy, "ZapretKVN.exe"));
        AppSwap.CleanLeftovers(root); Assert.False(Directory.Exists(legacy)); Assert.True(File.Exists(AppSwap.PlanPath(root))); Assert.Equal("staged", AppSwap.Read(root)!.Phase);
        Assert.All(staged.Ops.Where(o => o.Op != "remove"), o => Assert.True(File.Exists(Path.Combine(AppSwap.FilesPath(root), o.Path.Replace('/', '\\'))), "a staged file must stay"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string file, IntPtr hFile, uint flags);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);

    /// Found on the owner's PC (2026-11-29): staging again over an earlier stage failed with «Access to the path 'clrjit.dll' is denied», because the 0.9.x stage held hard links to the running app's files. The staging now never links or copies an
    /// unchanged file, so a DLL the running app has mapped is never in the staging folder: staging again (twice) works while it is loaded.
    [RealPackagesFact]
    public async Task Staging_again_works_while_the_app_has_its_files_loaded()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var filesDir = AppSwap.FilesPath(root); var (dir, _) = Release.Value;
        var plan = UpdatePlan.Make(manifest, Files(app)); var kept = plan.Keep.First(e => e.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        var module = LoadLibraryExW(Path.Combine(app, kept.Path.Replace('/', '\\')), IntPtr.Zero, 0x1 /* DONT_RESOLVE_DLL_REFERENCES: mapped as an image, no code runs */);
        Assert.NotEqual(IntPtr.Zero, module);
        try
        {
            Assert.False(File.Exists(Path.Combine(filesDir, kept.Path.Replace('/', '\\'))), "an unchanged file is never in the staging folder");
            using var server = new RangeServer(Path.Combine(dir, manifest.Pack!.Name));
            await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, filesDir); StagedExactly(filesDir, plan);
            await new PackFetcher(new HttpClient()).StageAsync(plan, manifest, server.Url, app, filesDir); StagedExactly(filesDir, plan);
        }
        finally { FreeLibrary(module); }
    }

    /// The owner's PC, 2026-11-29: a second staging failed halfway, the journal still said «staged», the old launcher swapped in an incomplete folder and there was no program. Now nothing incomplete is ever applied.
    [RealPackagesFact]
    public async Task A_staging_that_fails_halfway_leaves_nothing_staged_and_an_incomplete_plan_is_never_applied()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var oldFiles = Files(app); var (dir, _) = Release.Value; var plan = UpdatePlan.Make(manifest, oldFiles);
        AppSwap.InvalidateStaged(root); Assert.Equal("idle", AppSwap.Read(root)!.Phase); Assert.False(File.Exists(AppSwap.CompletePath(root)));
        var victim = plan.Fetch.OrderByDescending(f => f.ZSize).First(); var victimFile = Path.Combine(AppSwap.FilesPath(root), victim.Path.Replace('/', '\\'));
        File.Delete(victimFile);   // the files already staged and right are kept by a retry: this one must come again, from a mirror that flips a byte in it
        using (var hacked = new RangeServer(Path.Combine(dir, manifest.Pack!.Name)) { FlipAt = victim.Offset + victim.ZSize / 2 })
            await Assert.ThrowsAsync<UpdateException>(() => new PackFetcher(new HttpClient()).StageAsync(plan, manifest, hacked.Url, app, AppSwap.FilesPath(root)));
        Assert.False(File.Exists(victimFile), "a file that failed its check must not stay");
        Assert.Equal(SwapOutcome.Nothing, AppSwap.Resolve(root)); Assert.True(Same(oldFiles, app));
        // a journal that says «staged» over a plan whose files are not all there: refused, the working program stays exactly as it was
        var (root2, _, staged2) = await RootWithStage(); var before2 = Files(AppSwap.AppPath(root2)); var gone = staged2.Ops.First(o => o.Op != "remove");
        File.Delete(Path.Combine(AppSwap.FilesPath(root2), gone.Path.Replace('/', '\\')));
        Assert.Equal(SwapOutcome.Failed, AppSwap.Resolve(root2)); Assert.True(Same(before2, AppSwap.AppPath(root2)));
        var (root3, _, _) = await RootWithStage(); var before3 = Files(AppSwap.AppPath(root3)); File.Delete(AppSwap.CompletePath(root3));   // no «verified whole» marker: not applied either
        Assert.Equal(SwapOutcome.Failed, AppSwap.Resolve(root3)); Assert.True(Same(before3, AppSwap.AppPath(root3)));
    }

    [RealPackagesFact]
    public async Task An_app_folder_without_the_program_brings_the_previous_files_back_at_once()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var oldFiles = Files(app); Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(root)); Assert.True(AppSwap.Repair(root));   // a good app: nothing to repair
        File.Delete(Path.Combine(app, "ZapretKVN.exe"));   // the broken apply of the field report
        Assert.True(AppSwap.Repair(root)); Assert.True(Same(oldFiles, app)); Assert.True(AppSwap.IsBad(root, manifest.Version));
    }

    [RealPackagesFact]
    public async Task A_build_that_never_confirms_itself_gets_the_previous_files_back_and_is_not_offered_again()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var oldFiles = Files(app); var oldLedger = LedgerApp(root);
        Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(root)); Assert.Equal(SwapOutcome.Launch, AppSwap.Resolve(root)); Assert.Equal(SwapOutcome.Launch, AppSwap.Resolve(root));
        Assert.Equal(SwapOutcome.RolledBack, AppSwap.Resolve(root));
        Assert.True(Same(oldFiles, app)); Assert.Equal(oldLedger, LedgerApp(root)); Assert.True(AppSwap.IsBad(root, manifest.Version)); Assert.Equal("rolledback", AppSwap.Read(root)!.Phase);
        Assert.False(Directory.Exists(AppSwap.BackupPath(root)) && Directory.EnumerateFiles(AppSwap.BackupPath(root), "*", SearchOption.AllDirectories).Any(), "nothing stays in the backup");
    }

    [RealPackagesFact]
    public async Task A_running_program_is_not_touched_until_it_has_closed()
    {
        var (root, manifest, _) = await RootWithStage(); var app = AppSwap.AppPath(root); var before = Files(app); var busy = Path.Combine(app, "ZapretKVN.exe");
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read))   // what a running program holds
        {
            Assert.Equal(SwapOutcome.StillRunning, AppSwap.Resolve(root)); Assert.True(Same(before, app), "nothing may move while it runs"); Assert.Equal("staged", AppSwap.Read(root)!.Phase);
            Assert.Equal(busy, AppSwap.Held); Assert.Contains("(" + Environment.ProcessId + ")", FileHolders.Of(AppSwap.Held));   // the launcher can say who it waits for
        }
        Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(root)); Assert.True(Matches(app, manifest));
    }

    /// A file held by another process in the MIDDLE of the apply (an antivirus, a core that outlived the app): what was already moved is put back, the program stays the old one, and the next start tries again.
    [RealPackagesFact]
    public async Task A_file_held_in_the_middle_of_the_apply_puts_everything_back_and_the_next_start_succeeds()
    {
        var (root, manifest, staged) = await RootWithStage(); var app = AppSwap.AppPath(root); var before = Files(app);
        var last = staged.Ops.Last(o => o.Op == "replace"); var heldPath = Path.Combine(app, last.Path.Replace('/', '\\'));
        using (new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(SwapOutcome.StillRunning, AppSwap.Resolve(root)); Assert.True(Same(before, app), "a half-done apply must be undone"); Assert.Equal("staged", AppSwap.Read(root)!.Phase);
            Assert.Equal(heldPath, AppSwap.Held); AppSwap.NoteWait(root, 34_500, AppSwap.Held, FileHolders.Of(AppSwap.Held));
        }
        Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(root)); Assert.True(Matches(app, manifest));
        var wait = AppSwap.TakeWait(root); Assert.StartsWith("34500 мс, файл " + Path.GetFileName(heldPath), wait); Assert.Contains("(" + Environment.ProcessId + ")", wait); Assert.Equal("", AppSwap.TakeWait(root));   // said once, by the new version
    }
}

/// Install, over-install and uninstall never delete what is not the program's (owner 2026-12-21: «без удаления всей папки загрузки, а то там баги были»; the 0.9.x uninstaller deleted the install folder recursively).
/// Real files: the real Dev 1 and new app folders, laid out as a package root that also holds the person's own files.
public class OwnFilesTests : IDisposable
{
    readonly string _work = Path.Combine(Path.GetTempPath(), "kvn-own-" + Guid.NewGuid().ToString("N")[..8]);
    public OwnFilesTests() => Directory.CreateDirectory(_work);
    public void Dispose() { OwnFiles.DeleteTree(_work, Path.GetTempPath()); }

    static string RepoFile(string name) { for (var d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d)) { var p = Path.Combine(d, name); if (File.Exists(p)) return p; } throw new FileNotFoundException(name); }

    /// A ZIP of a package root built from a real app folder: the launcher (a real exe) and `app\...`. What `win10_pack.ps1` embeds as the installer's payload.
    static ZipArchive Payload(string appFolder, string zipPath)
    {
        using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            z.CreateEntryFromFile(Path.Combine(appFolder, "ZapretKVN.exe"), AppSwap.LauncherName);
            foreach (var f in Directory.EnumerateFiles(appFolder, "*", SearchOption.AllDirectories)) z.CreateEntryFromFile(f, "app/" + Path.GetRelativePath(appFolder, f).Replace('\\', '/'), CompressionLevel.Fastest);
        }
        return ZipFile.OpenRead(zipPath);
    }

    /// The person installed into a folder that holds their own files (Downloads): an install, an install of the next version over it and the uninstall leave every one of their files, and the folder stays because it is not empty.
    [RealPackagesFact]
    public void Install_over_and_uninstall_touch_only_the_programs_own_files_and_keep_the_persons_files_in_the_same_folder()
    {
        var downloads = Path.Combine(_work, "Downloads"); Directory.CreateDirectory(Path.Combine(downloads, "photos"));
        var mine = new[] { Path.Combine(downloads, "ARCHITECTURE.md"), Path.Combine(downloads, "photos", "README.md") };
        File.Copy(RepoFile("docs/ARCHITECTURE.md".Replace('/', Path.DirectorySeparatorChar)), mine[0]); File.Copy(RepoFile("README.md"), mine[1]);
        var hashes = mine.ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        using (var old = Payload(RealPackagesFactAttribute.Old, Path.Combine(_work, "old.zip"))) PayloadInstall.Install(downloads, old);
        Assert.True(File.Exists(Path.Combine(downloads, "app", "ZapretKVN.exe")));
        var oldOnly = Files(Path.Combine(downloads, "app")).Keys.Except(Files(RealPackagesFactAttribute.New).Keys, StringComparer.OrdinalIgnoreCase).ToList();
        PayloadInstall.Result over; using (var next = Payload(RealPackagesFactAttribute.New, Path.Combine(_work, "new.zip"))) over = PayloadInstall.Install(downloads, next);
        Assert.True(over.Same > 0, "unchanged files must not be written again"); Assert.True(over.Written > 0); Assert.Equal(oldOnly.Count, over.Removed);
        var app = Files(Path.Combine(downloads, "app")); var want = Files(RealPackagesFactAttribute.New);
        Assert.Equal(want.Count, app.Count); Assert.All(want, kv => Assert.Equal(kv.Value.Sha256, app[kv.Key].Sha256));
        // the uninstall: the ledger's files, by name
        var left = OwnFiles.DeleteFiles(downloads, OwnFiles.ReadLedger(downloads)); Assert.Empty(left);
        Assert.False(Directory.Exists(Path.Combine(downloads, "app")), "the program's folder goes once it is empty");
        Assert.True(Directory.Exists(downloads), "the person's folder stays");
        foreach (var f in mine) { Assert.True(File.Exists(f), "the person's file must stay: " + f); Assert.Equal(hashes[f], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))); }
    }

    /// The installer's own payload since 2026-12-21 (owner «размер пакета жирный»): PayloadPack of a real package root (the file list, then all the files as one .xz stream). A fresh install gives every file byte for byte; an install of the next
    /// real version over it writes only what changed and removes what the new one lacks; the packed stream is far smaller than the zip of the same files.
    [RealPackagesFact]
    public void The_packed_payload_installs_byte_for_byte_and_over_an_older_version_writes_only_what_changed()
    {
        string Root(string app, string name) { var r = Path.Combine(_work, name); Directory.CreateDirectory(r); File.Copy(Path.Combine(app, "ZapretKVN.exe"), Path.Combine(r, AppSwap.LauncherName)); CopyTree(app, Path.Combine(r, "app")); return r; }
        string Pack(string root, string name) { var p = Path.Combine(_work, name); using (var o = File.Create(p)) PayloadPack.Write(root, o, new[] { "data" }); return p; }
        var oldRoot = Root(RealPackagesFactAttribute.Old, "old-root"); var newRoot = Root(RealPackagesFactAttribute.New, "new-root");
        var oldPack = Pack(oldRoot, "old.kvnp"); var newPack = Pack(newRoot, "new.kvnp");
        var zip = Path.Combine(_work, "new.zip"); ZipFile.CreateFromDirectory(newRoot, zip, CompressionLevel.Optimal, false);
        Assert.True(new FileInfo(newPack).Length < new FileInfo(zip).Length * 0.85, $"packed {new FileInfo(newPack).Length / 1048576} MB, zip {new FileInfo(zip).Length / 1048576} MB");
        using (var s = File.OpenRead(newPack)) { var (count, bytes) = PayloadPack.Peek(s); Assert.Equal(Directory.GetFiles(newRoot, "*", SearchOption.AllDirectories).Length, count); Assert.True(bytes > 0); }
        var dir = Path.Combine(_work, "Program Files", "Zapret KVN");
        PayloadInstall.Result first; using (var s = File.OpenRead(oldPack)) first = PayloadInstall.InstallPacked(dir, s);
        Assert.Equal(0, first.Same); Assert.All(Files(RealPackagesFactAttribute.Old), kv => Assert.Equal(kv.Value.Sha256, Files(Path.Combine(dir, "app"))[kv.Key].Sha256));
        var oldOnly = Files(Path.Combine(dir, "app")).Keys.Except(Files(RealPackagesFactAttribute.New).Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var untouched = Path.Combine(dir, "app", Files(RealPackagesFactAttribute.New).Keys.Intersect(Files(RealPackagesFactAttribute.Old).Keys).First(k => Files(RealPackagesFactAttribute.Old)[k].Sha256 == Files(RealPackagesFactAttribute.New)[k].Sha256));
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5); File.SetLastWriteTime(untouched, stamp);
        PayloadInstall.Result over; using (var s = File.OpenRead(newPack)) over = PayloadInstall.InstallPacked(dir, s);
        Assert.True(over.Same > 0 && over.Written > 0); Assert.Equal(oldOnly.Count, over.Removed); Assert.Equal(stamp, File.GetLastWriteTime(untouched));   // an unchanged file is not written again
        var app = Files(Path.Combine(dir, "app")); var want = Files(RealPackagesFactAttribute.New); Assert.True(want.Count == app.Count, "extra: " + string.Join(", ", app.Keys.Except(want.Keys, StringComparer.OrdinalIgnoreCase)) + " missing: " + string.Join(", ", want.Keys.Except(app.Keys, StringComparer.OrdinalIgnoreCase))); Assert.All(want, kv => Assert.Equal(kv.Value.Sha256, app[kv.Key].Sha256));
        Assert.Equal(Directory.GetFiles(newRoot, "*", SearchOption.AllDirectories).Length, OwnFiles.ReadLedger(dir).Count(p => !p.Equals(OwnFiles.LedgerName, StringComparison.OrdinalIgnoreCase)));   // every file of the payload, dot-files too (the inventory skips those); the ledger names itself as well Assert.Empty(Directory.GetFiles(dir, "*.kvn-new", SearchOption.AllDirectories));
    }

    static void CopyTree(string from, string to) { foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var t = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t); } }

    /// A ledger line that points outside the folder (a damaged or planted list) is ignored, never followed; a folder outside its parent is never emptied.
    [Fact]
    public void A_ledger_line_or_a_folder_outside_the_root_is_never_followed()
    {
        var root = Path.Combine(_work, "root"); var outside = Path.Combine(_work, "outside"); Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "README.md"); File.Copy(RepoFile("README.md"), victim);
        File.WriteAllLines(OwnFiles.LedgerPath(root), new[] { @"..\outside\README.md", victim, "install-files.txt" });
        OwnFiles.DeleteFiles(root, OwnFiles.ReadLedger(root)); Assert.True(File.Exists(victim));
        Assert.Equal(0, OwnFiles.DeleteTree(outside, root)); Assert.True(File.Exists(victim));
    }

    static IReadOnlyDictionary<string, InstalledFile> Files(string dir) => PackageInventory.Scan(dir);
}

/// The published Dev release on the real host: the app's own client reads the real feed, the signature is checked with the app's trusted keys, and the update from the real Dev 1 folder is staged out of the real pack by ranges over the internet.
/// Opt-in (KVN_UPD_LIVE=1): it touches GitHub and downloads a few megabytes.
public sealed class LiveUpdateFactAttribute : FactAttribute
{
    public LiveUpdateFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_UPD_LIVE") != "1") Skip = "set KVN_UPD_LIVE=1 to read the real public Dev feed"; else if (!File.Exists(Path.Combine(RealPackagesFactAttribute.Old, "ZapretKVN.exe"))) Skip = "no real Dev 1 folder (KVN_UPD_OLD)"; }
}

public class LiveUpdateTests : IDisposable
{
    readonly string _work = Path.Combine(Path.GetTempPath(), "kvn-live-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_work, true); } catch (IOException) { } }

    /// The owner's PC 2026-12-05: no pointer source answered (TLS refused), the release list was read instead and it was the Dev repository's, so a stable app refused a Dev list on every check. The stable channel's list is the stable repository's,
    /// and its newest signed list is a stable one newer than the version the owner had.
    [LiveUpdateFact]
    public async Task The_stable_release_list_is_the_stable_repository_and_gives_a_stable_signed_list()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next-test");
        var client = new UpdateClient(http, "zapret-kvn", "stable", UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl);
        var signed = await client.FetchSignedAsync(UpdateSettings.FeedUrlOf("stable"), "0.9.20.0"); Assert.NotNull(signed);
        Assert.Equal("zapret-kvn", signed!.Manifest.Product); Assert.Equal("stable", signed.Manifest.Channel); Assert.True(ReleaseManifest.CompareVersions(signed.Manifest.Version, "0.9.21.0") >= 0, signed.Manifest.Version);
    }

    [LiveUpdateFact]
    public async Task The_real_public_feed_gives_a_signed_release_and_the_update_stages_from_the_real_pack_by_ranges()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next-test");
        var client = new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl);
        var signed = await client.FetchSignedAsync(UpdateSettings.FeedUrlOf("dev"), "0.9.0.0"); Assert.NotNull(signed);
        var m = signed!.Manifest; Assert.Equal("zapret-kvn-next", m.Product); Assert.Equal("dev", m.Channel); Assert.NotNull(m.Pack); Assert.NotNull(m.Installer); Assert.True(ReleaseManifest.CompareVersions(m.Version, "0.9.0.0") > 0);
        var old = PackageInventory.Scan(RealPackagesFactAttribute.Old); var plan = UpdatePlan.Make(m, old);
        Assert.False(plan.UseInstaller, plan.Reason); Assert.True(plan.FetchBytes < plan.PackBytes);
        var packUrl = signed.UrlOf(m.Pack!.Name); Assert.True(UpdateSettings.IsTrustedUrl(packUrl));
        var stage = Path.Combine(_work, "stage"); await new PackFetcher(http, UpdateSettings.IsTrustedUrl).StageAsync(plan, m, packUrl, RealPackagesFactAttribute.Old, stage);
        var built = PackageInventory.Scan(stage); Assert.Equal(m.Files.Count, built.Count); Assert.All(m.Files, e => Assert.Equal(e.Sha256, built[e.Path].Sha256));
    }
}

/// The release notes the app shows are the real notes of the real releases (`docs/release/dev*-notes.md` are the exact bodies published on GitHub). The renderer must leave no raw marker on the screen and lose no word.
public class MarkdownLiteTests
{
    static string ReleaseDir() { var d = AppContext.BaseDirectory; while (d is not null && !Directory.Exists(Path.Combine(d, "docs", "release"))) d = Path.GetDirectoryName(d); return Path.Combine(d ?? throw new DirectoryNotFoundException("docs/release"), "docs", "release"); }

    [Fact]
    public void Every_real_release_note_renders_without_raw_markers_and_without_losing_a_word()
    {
        var files = Directory.GetFiles(ReleaseDir(), "dev*-notes.md"); Assert.True(files.Length >= 4, "the real notes are missing"); bool anyBold = false;
        foreach (var file in files)
        {
            var text = File.ReadAllText(file); var blocks = Kvn.Services.MarkdownLite.Parse(text); var lines = text.Replace("\r\n", "\n").Split('\n');
            Assert.Equal(lines.Count(l => l.StartsWith('#')), blocks.Count(b => b.Kind == Kvn.Services.MdKind.Heading));
            Assert.Equal(lines.Count(l => l.TrimStart().StartsWith("- ")), blocks.Count(b => b.Kind == Kvn.Services.MdKind.Bullet));   // an indented sub-bullet is a bullet too (Dev 21 notes have three)
            foreach (var b in blocks) { Assert.DoesNotContain("**", b.PlainText); Assert.DoesNotContain("`", b.PlainText); Assert.False(b.PlainText.StartsWith('#'), Path.GetFileName(file) + ": " + b.PlainText); }
            string Norm(string t) => System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
            var original = Norm(System.Text.RegularExpressions.Regex.Replace(text.Replace("**", "").Replace("`", ""), @"(?m)^\s*(#+ |- )", ""));
            Assert.Equal(original, Norm(string.Join(" ", blocks.Select(b => b.PlainText))));
            anyBold |= blocks.Any(b => b.Spans.Any(sp => sp.Style == Kvn.Services.MdStyle.Bold));
        }
        Assert.True(anyBold, "no real note has a bold span, so the styled path was not exercised");
    }

    [Theory]
    [InlineData("a **b** c", "a |b| c")]
    [InlineData("kept `x y` and *it*", "kept |x y| and |it")]
    [InlineData("2 * 3 = 6 and **open", "2 * 3 = 6 and **open")]
    public void A_marker_with_a_pair_styles_the_span_and_one_without_stays_as_written(string input, string expected)
        => Assert.Equal(expected, string.Join("|", Kvn.Services.MarkdownLite.Spans(input).Select(s => s.Text)).Replace("a |b| c", "a |b| c"));
}

public class InstallerLaunchTests
{
    [Fact]
    public void The_silent_update_goes_into_the_package_root_not_into_the_app_folder_and_starts_the_program_again()
    {
        var root = Path.Combine(Path.GetTempPath(), "kvn-inst-" + Guid.NewGuid().ToString("N")[..8]); var app = Path.Combine(root, "app"); Directory.CreateDirectory(app);
        try
        {
            Assert.Equal(app, UpdateSettings.PackageRoot(app));   // no launcher beside `app`: a loose folder is its own root
            File.WriteAllText(Path.Combine(root, "ZapretKVN.exe"), "launcher");
            Assert.Equal(root, UpdateSettings.PackageRoot(app)); Assert.Equal(root, UpdateSettings.PackageRoot(app + "\\"));
            Assert.Equal(new[] { "/S", "/RUN", "/DIR=" + root }, UpdateSettings.InstallerArguments(app));   // silent, restart, same folder
        }
        finally { Directory.Delete(root, true); }
    }
}

public class AutostartTargetTests
{
    [Fact]
    public void A_package_copy_autostarts_through_the_launcher_and_a_loose_copy_starts_its_own_exe()
    {
        var root = Path.Combine(Path.GetTempPath(), "kvn-auto-" + Guid.NewGuid().ToString("N")[..8]); var app = Path.Combine(root, "app"); Directory.CreateDirectory(app);
        try
        {
            var loose = Kvn.Services.Autostart.DefaultTarget(app); Assert.Equal(Path.Combine(app, "ZapretKVN.exe"), loose.Executable);   // no launcher beside `app`: development run
            File.WriteAllText(Path.Combine(root, "ZapretKVN.exe"), "launcher");
            var pkg = Kvn.Services.Autostart.DefaultTarget(app); Assert.Equal(Path.Combine(root, "ZapretKVN.exe"), pkg.Executable); Assert.Equal(root, pkg.WorkingDirectory); Assert.Equal("--tray", pkg.Arguments);
            Assert.Equal(Path.Combine(root, "ZapretKVN.exe"), Kvn.Services.Autostart.DefaultTarget(app + "\\").Executable);   // a trailing slash does not change the answer
        }
        finally { Directory.Delete(root, true); }
    }
}

/// The package must carry the Zapret bundle: Dev 1 and Dev 2 shipped without it, so the Zapret page said "not installed" and the strategy dialog listed nothing (found on the owner's machine). Checked on the REAL packaged folder.
public class PackagedZapretTests
{
    [RealPackagesFact]
    public void The_packaged_app_folder_has_winws2_and_a_strategy_catalogue_for_every_kind_of_server()
    {
        var zapret = Path.Combine(RealPackagesFactAttribute.New, "zapret");
        Assert.True(File.Exists(Path.Combine(zapret, "exe", "winws2.exe")), "winws2.exe is not in the package");
        Assert.True(File.Exists(Path.Combine(zapret, "windivert.filter")) || Directory.Exists(Path.Combine(zapret, "lists")));
        var tcp = Kvn.Zapret.Strategies.LoadCatalog(zapret, Kvn.Zapret.Transport.Tcp); var udp = Kvn.Zapret.Strategies.LoadCatalog(zapret, Kvn.Zapret.Transport.Udp);
        Assert.NotEmpty(tcp); Assert.NotEmpty(udp);
        Assert.True(tcp.ContainsKey("alt9"), "the default TCP strategy must be in the catalogue"); Assert.True(udp.ContainsKey("general_bf_32"), "the default QUIC strategy must be in the catalogue");
    }
}

/// The launcher at the package root used to stay as it was installed (the owner saw the OLD icon on ZapretKVN.exe after several updates). With the REAL Dev 5 launcher at a root and the REAL launcher that the new pack carries inside `app\launcher`:
/// the app replaces it by renames, leaves nothing behind, and a second call does nothing.
public class LauncherRefreshTests
{
    static string Sha(string f) { using var s = File.OpenRead(f); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)); }

    [RealPackagesFact]
    public void The_launcher_at_the_root_follows_the_launcher_inside_the_pack_by_renames_and_a_second_call_does_nothing()
    {
        var fresh = Path.Combine(RealPackagesFactAttribute.New, "launcher", "ZapretKVN.exe"); Assert.True(File.Exists(fresh), "the pack does not carry the launcher");
        // an old REAL package whose root launcher predates the current one: Dev 5, else Dev 1 (2026-12-20: the release folders below 0.9.40 were pruned on win10 for disk space, Dev 1 was put back from CT 201's archive)
        var zip = Environment.GetEnvironmentVariable("KVN_OLD_ZIP") ?? new[] { "0.9.0-dev5", "0.9.0-dev1" }.Select(v => $@"C:\Users\privacy\kvn-releases\{v}\ZapretKVN-{v}-portable-win-x64.zip").FirstOrDefault(File.Exists) ?? "";
        Assert.True(File.Exists(zip), "the old package is not there: Dev 5 or Dev 1 portable zip in C:\\Users\\privacy\\kvn-releases");
        var root = Path.Combine(Path.GetTempPath(), "kvn-launch-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(Path.Combine(root, "app", "launcher"));
        try
        {
            File.Copy(fresh, Path.Combine(root, "app", "launcher", "ZapretKVN.exe"));
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip)) archive.GetEntry("ZapretKVN.exe")!.ExtractToFile(Path.Combine(root, "ZapretKVN.exe"));
            var exe = Path.Combine(root, "ZapretKVN.exe"); Assert.NotEqual(Sha(fresh), Sha(exe));   // the old launcher really differs
            Assert.True(Kvn.Swap.AppSwap.RefreshLauncher(root)); Assert.Equal(Sha(fresh), Sha(exe));
            Assert.False(File.Exists(exe + ".old")); Assert.False(File.Exists(exe + ".new"));
            Assert.False(Kvn.Swap.AppSwap.RefreshLauncher(root));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}

/// The cores of the real packaged folder: Dev 1-5 shipped without naive.exe, so the app said «Не найден naive.exe» on the first Naive server. Every core the app can ask for must be there and equal the hash its own manifest pins.
public class PackagedCoresTests
{
    [RealPackagesFact]
    public void The_packaged_core_folder_has_every_core_the_app_can_require_and_each_equals_its_pinned_hash()
    {
        var core = Path.Combine(RealPackagesFactAttribute.New, "core");
        var bundle = new Kvn.Cores.CoreBundle(core);
        Assert.True(File.Exists(bundle.SingBox) && File.Exists(bundle.Xray) && File.Exists(bundle.Hysteria) && File.Exists(bundle.Amnezia) && File.Exists(bundle.Naive));   // these throw CoreMissingException when absent
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(core, "core-manifest.windows-x64.json")))!;
        int checkedFiles = 0;
        foreach (var f in manifest["files"]!.AsArray())
        {
            var name = f!["name"]!.GetValue<string>(); var path = Path.Combine(core, name);
            if (!File.Exists(path)) continue;   // data files and licenses the package does not carry
            using var stream = File.OpenRead(path); Assert.Equal(f["sha256"]!.GetValue<string>(), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant());
            checkedFiles++;
        }
        Assert.True(checkedFiles >= 7, $"only {checkedFiles} core files were checked against the manifest");
        Assert.False(File.Exists(Path.Combine(core, "libcronet.dll")), "libcronet.dll served only sing-box's own naive outbound, which is not built since 1.0.5 (Naive runs on naive.exe): 9 MB of dead weight");
    }
}

/// The pack builder's cache: compressing is the slow part of a release (minutes for the whole app); a file whose content was compressed before is taken from the cache, so a new build only compresses what changed. REAL folder (the Dev 1 app).
public class PackCacheTests : IDisposable
{
    readonly string _work = Path.Combine(Path.GetTempPath(), "kvn-packcache-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_work, true); } catch (IOException) { } }

    [RealPackagesFact]
    public void A_second_build_takes_every_file_from_the_cache_and_writes_the_same_pack_and_the_pack_still_decodes()
    {
        var cache = Path.Combine(_work, "cache"); var clock = System.Diagnostics.Stopwatch.StartNew();
        var first = Kvn.Services.Updates.PackBuilder.Build(RealPackagesFactAttribute.Old, Path.Combine(_work, "a"), "0.9.0.1", "zapret-kvn-next", "dev", "kvn-2026a", null, CompressionLevel.Fastest, cache); var firstMs = clock.ElapsedMilliseconds; clock.Restart();
        var second = Kvn.Services.Updates.PackBuilder.Build(RealPackagesFactAttribute.Old, Path.Combine(_work, "b"), "0.9.0.1", "zapret-kvn-next", "dev", "kvn-2026a", null, CompressionLevel.Fastest, cache); var secondMs = clock.ElapsedMilliseconds;
        Assert.True(first.Compressed > 0); Assert.Equal(0, second.Compressed); Assert.Equal(first.Files, second.FromCache);   // every file of the second build comes from the cache
        Assert.Equal(File.ReadAllBytes(first.PackPath), File.ReadAllBytes(second.PackPath));     // the same bytes, whether compressed now or taken from the cache
        Assert.True(secondMs < firstMs, $"the cached build should be faster: {secondMs} ms against {firstMs} ms");
        // the cached pack is a real pack: the first file of the list decodes to its recorded hash
        var manifest = Kvn.Services.Updates.ReleaseManifest.Parse(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(second.ManifestPath))); var entry = manifest.Files[0];
        using var packFile = File.OpenRead(second.PackPath); packFile.Seek(entry.Offset, SeekOrigin.Begin); var slice = new byte[entry.ZSize]; packFile.ReadExactly(slice);
        using var decoded = new BrotliStream(new MemoryStream(slice), CompressionMode.Decompress); using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256); var buffer = new byte[65536]; int n; long total = 0;
        while ((n = decoded.Read(buffer)) > 0) { sha.AppendData(buffer, 0, n); total += n; }
        Assert.Equal(entry.Size, total); Assert.Equal(entry.Sha256, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
    }
}

/// «При входе в Windows» (owner 2026-11-29): a staged update marked for the sign-in is applied only by the start the Windows sign-in makes, or by the app's own restart request. Any other start leaves it staged and starts the old build.
public class ApplyAtLoginTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "kvn-login-" + Guid.NewGuid().ToString("N")[..8]);
    string Exe => Path.Combine(AppSwap.AppPath(_root), "ZapretKVN.exe");
    /// A real package root: the Dev 1 program in `app\`, the new build's program staged as its replacement.
    void Stage(string applyAt = "")
    {
        Directory.CreateDirectory(AppSwap.AppPath(_root)); File.Copy(Path.Combine(RealPackagesFactAttribute.Old, "ZapretKVN.exe"), Exe, true); File.Copy(Exe, Path.Combine(_root, AppSwap.LauncherName), true);
        Directory.CreateDirectory(AppSwap.FilesPath(_root)); File.Copy(Path.Combine(RealPackagesFactAttribute.New, "ZapretKVN.exe"), Path.Combine(AppSwap.FilesPath(_root), "ZapretKVN.exe"), true);
        AppSwap.MarkStaged(_root, new StagedPlan("0.9.0.13", new[] { new StagedOp("replace", "ZapretKVN.exe") }, new[] { "ZapretKVN.exe" }, new[] { "ZapretKVN.exe" }), applyAt);
    }
    string Sha(string f) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
    public void Dispose() { OwnFiles.DeleteTree(_root, Path.GetTempPath()); }

    [RealPackagesFact]
    public void A_staged_update_for_the_sign_in_waits_for_the_autostart_start()
    {
        Stage(AppSwap.ApplyAtLogin); var old = Sha(Exe); var fresh = Sha(Path.Combine(RealPackagesFactAttribute.New, "ZapretKVN.exe"));
        Assert.Equal(SwapOutcome.Nothing, AppSwap.Resolve(_root, loginStart: false)); Assert.Equal(old, Sha(Exe)); Assert.Equal("staged", AppSwap.Read(_root)!.Phase); Assert.Equal(AppSwap.ApplyAtLogin, AppSwap.Read(_root)!.ApplyAt);
        Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(_root, loginStart: true)); Assert.Equal(fresh, Sha(Exe));
    }

    [RealPackagesFact]
    public void An_update_without_the_mark_is_applied_by_any_start()
    {
        Stage(); Assert.Equal(SwapOutcome.Swapped, AppSwap.Resolve(_root, loginStart: false)); Assert.Equal(Sha(Path.Combine(RealPackagesFactAttribute.New, "ZapretKVN.exe")), Sha(Exe));
    }
}

/// The channel of a build comes from `app\channel.txt` (written by the pack): stable names the product of the old line, anything else, a missing or a damaged file is Dev, so a Dev copy can never be handed a stable list by mistake.
public class UpdateChannelFileTests
{
    [Fact]
    public void The_channel_file_decides_and_every_doubt_is_dev()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-channel-" + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(dir);
        Assert.Equal("dev", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));                                   // no file
        File.WriteAllText(Path.Combine(dir, "channel.txt"), "stable"); Assert.Equal("stable", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));
        File.WriteAllText(Path.Combine(dir, "channel.txt"), " Stable\r\n"); Assert.Equal("stable", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));   // a newline or a capital does not matter
        File.WriteAllText(Path.Combine(dir, "channel.txt"), "dev"); Assert.Equal("dev", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));
        File.WriteAllText(Path.Combine(dir, "channel.txt"), "production"); Assert.Equal("dev", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));       // not a known word
        File.WriteAllText(Path.Combine(dir, "channel.txt"), ""); Assert.Equal("dev", Kvn.Services.Updates.UpdateSettings.ReadChannel(dir));
        Assert.Equal("dev", Kvn.Services.Updates.UpdateSettings.Channel); Assert.Equal("zapret-kvn-next", Kvn.Services.Updates.UpdateSettings.Product);     // the test folder has no file: Dev
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
