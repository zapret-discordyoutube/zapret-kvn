using System.Diagnostics;
using Kvn.Services.Sharing;
using Kvn.Swap;
namespace Kvn.Services.Updates;

/// The file-level update of one installed copy, from the signed list to the swap request. The decisions live elsewhere and are tested alone (`UpdatePlan`, `PackFetcher`, `AppSwap`); this class only strings them together and knows where things lie:
/// the package root (`ZapretKVN.exe` + `app\` + `update\`), the staging folder, the list of the next version. A copy that is not laid out like a package (a development run) has no root and updates by installer only.
public sealed class FileUpdater(string appDirectory, string dataDirectory)
{
    public string? Root { get; } = AppSwap.RootOf(appDirectory);
    public bool Available => Root is not null;
    const string NextList = "next-manifest.json";
    string NextPath => Path.Combine(Root!, AppSwap.UpdateDir, NextList);

    /// What an update to this signed release would take, or null when the copy has no package root. Hashes the installed folder, so it runs off the UI thread.
    public UpdatePlan? Plan(Manifest manifest) => Root is null ? null : UpdatePlan.Make(manifest, PackageInventory.Scan(appDirectory, HashCache));

    /// Checksums of the installed files by size and time, kept between runs (`data\\runtime\\update-hashes.json`).
    public Kvn.Services.Sharing.HashCache HashCache { get; } = new(Path.Combine(dataDirectory, "runtime", "update-hashes.json"));

    /// Download the missing files (neighbours first when there are any), build and verify the new folder and tell the launcher about it. Throws `UpdateException` for a file that does not match the signed list; then nothing is staged.
    public async Task StageAsync(SignedRelease signed, UpdatePlan plan, HttpClient http, IReadOnlyList<Neighbour>? neighbours = null, IProgress<double>? progress = null, CancellationToken ct = default, string applyAt = "")
    {
        if (Root is null) throw new UpdateException("копия программы лежит не в папке пакета", "layout"); var manifest = signed.Manifest;
        var packUrl = signed.UrlOf(manifest.Pack?.Name ?? ""); if (packUrl.Length == 0) throw new UpdateException("в выпуске нет архива файлов, названного в списке", "feed");
        var filesDir = AppSwap.FilesPath(Root); Directory.CreateDirectory(Path.Combine(Root, AppSwap.UpdateDir));
        await StageGate.WaitAsync(ct).ConfigureAwait(false);   // one staging at a time for the whole program (see `StageGate`)
        try
        {
        if (AppSwap.Read(Root) is { Phase: "staged" } done && ReleaseManifest.CompareVersions(done.Version, manifest.Version) == 0 && File.Exists(AppSwap.CompletePath(Root))) return;   // the staging that was running when this call arrived has just finished exactly this version
        AppSwap.InvalidateStaged(Root);   // from here on nothing is «staged» until the whole folder has been built and verified
        UpdateReports.Begin(dataDirectory, manifest.Version, UpdateSettings.InstalledVersion(), plan.FetchBytes);   // the clock of «took» for the statistics server starts here
        var fetcher = new PackFetcher(http, UpdateSettings.IsTrustedUrl) { Neighbours = neighbours ?? Array.Empty<Neighbour>(), WorkDirectory = Path.Combine(Root, AppSwap.UpdateDir, "peer-work") };
        var previous = Kvn.Swap.OwnFiles.ReadLedger(Root).Where(p => p.StartsWith(AppSwap.App + "\\", StringComparison.OrdinalIgnoreCase)).Select(p => p[(AppSwap.App.Length + 1)..]).ToList();   // what the installed version owns in app\
        var staged = await fetcher.StageAsync(plan, manifest, packUrl, appDirectory, filesDir, previous, progress, ct);
        File.WriteAllBytes(NextPath, signed.Raw); File.WriteAllText(NextPath + ".sig", signed.Signature);   // becomes the list the sharing serves once the new version has started
        AppSwap.MarkStaged(Root, staged, applyAt);
        }
        finally { StageGate.Release(); }
    }

    /// The button of the update page, a second press and the automatic staging of a new version can all arrive at once: they must not work in the same folder at the same time (the owner's PC, 2026-12-02: three attempts within six seconds).
    static readonly SemaphoreSlim StageGate = new(1, 1);

    /// The new version is staged: start the launcher, which waits for this process to end, puts the new files in place and starts the new app. The caller exits right after.
    /// `silent`: the new app starts hidden in the tray (a silent update while nobody looks); `reconnect`: it connects again to the last server (the VPN was on before the restart).
    public void RequestRestart(bool silent = false, bool reconnect = false)
    {
        if (Root is null) return; var launcher = Path.Combine(Root, AppSwap.LauncherName);
        Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true, WorkingDirectory = Root, Arguments = "--apply-update" + (silent ? " --tray" : "") + (reconnect ? " --reconnect" : "") });
    }

    /// Called once the app is up. The new version adopts its own signed list for the sharing; after it has run for a while it confirms itself, which tells the launcher the swap worked (otherwise the next starts roll back).
    public void AfterStart(string version, string installedListPath)
    {
        if (Root is null) return;
        var root = Root; _ = Task.Run(() => { try { Kvn.Swap.AppSwap.RefreshLauncher(root); } catch (Exception) { } });   // the launcher at the root follows the build
        _ = Task.Run(() => { try { AppSwap.EnsureLedger(root); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });   // a copy without a ledger (portable zip, or reached 1.0 through the 0.9.x updater) gets one
        try
        {
            if (File.Exists(NextPath) && File.Exists(NextPath + ".sig"))
            {
                var m = ReleaseManifest.LoadSigned(File.ReadAllBytes(NextPath), File.ReadAllText(NextPath + ".sig").Trim(), UpdateSettings.TrustedKeys, UpdateSettings.Product, UpdateSettings.Channel, "", true);
                if (m.Version == version) { Directory.CreateDirectory(Path.GetDirectoryName(installedListPath)!); File.Copy(NextPath, installedListPath, true); File.Copy(NextPath + ".sig", installedListPath + ".sig", true); File.Delete(NextPath); File.Delete(NextPath + ".sig"); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifestException or ArgumentException or FormatException) { }
    }

    /// Written after the app has stayed up long enough to be called healthy.
    /// The running build confirms itself. The version it knows is the four-part assembly version («0.9.1.0») while the signed list of a STABLE release carries three parts («0.9.1»): they are the same version, so they are compared as numbers (`CompareVersions` pads to four) and the marker holds the JOURNAL's own spelling, which is what the launcher compares it with. With a plain string compare the first stable-to-stable update would never confirm and the launcher would roll it back (found 2026-12-01 before the first stable release; Dev versions are four-part and never showed it).
    public void Confirm(string version) { if (Root is not null && AppSwap.Read(Root) is { Phase: "swapped" } j && ReleaseManifest.CompareVersions(j.Version, version) == 0) AppSwap.WriteOk(Root, j.Version); }

    /// How long the launcher waited for the files at the last swap and who held them; empty when it did not wait. Once.
    public string TakeSwapWait() => Root is null ? "" : AppSwap.TakeWait(Root);

    public bool IsBad(string version) => Root is not null && AppSwap.IsBad(Root, version);

    /// What the installer's «Запускать вместе с Windows» said (`update\autostart.txt`, «on» or «off»), once: the file is deleted when read. Null when there is none.
    public bool? TakeAutostartRequest()
    {
        if (Root is null) return null; var path = Path.Combine(Root, AppSwap.UpdateDir, "autostart.txt");
        try { if (!File.Exists(path)) return null; var word = File.ReadAllText(path).Trim(); File.Delete(path); return word == "on" ? true : word == "off" ? false : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
