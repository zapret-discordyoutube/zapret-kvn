using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// What the shared `SharingService` is given by this one program (port of `updates/share_wiring.py`): where it stands, what the product is called, where to take the switches, the signed list of the version and where to write the journal.
/// The signed list of the installed version lies in `data/runtime`: the update does not touch `data`. If there is none or it is of another version, the program takes it itself as soon as the newest release of the channel is exactly the running version.
public static class SharingSetup
{
    public static readonly string[] InstalledList = { "runtime", "installed-manifest.json" }, PeerBookPath = { "runtime", "update-peers.json" };

    public static string ListPath(AppPaths paths) => Path.Combine(new[] { paths.DataDirectory }.Concat(InstalledList).ToArray());

    /// The signed list of the installed version or null.
    public static Manifest? InstalledManifest(AppPaths paths)
    {
        var path = ListPath(paths);
        try { return ReleaseManifest.LoadSigned(File.ReadAllBytes(path), File.ReadAllText(path + ".sig").Trim(), UpdateSettings.TrustedKeys, UpdateSettings.Product, UpdateSettings.Channel, "", true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifestException or ArgumentException or FormatException) { return null; }
    }

    /// The signed list of this version (text and signature) for neighbours without access to the servers; none means null.
    public static (byte[], byte[])? ManifestBlob(AppPaths paths)
    {
        var path = ListPath(paths);
        try { return (File.ReadAllBytes(path), File.ReadAllBytes(path + ".sig")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static SharingService Create(AppPaths paths, Func<bool> lan, Func<bool> internet, Action<string> report, string? exe = null)
    {
        var root = paths.AppDirectory; exe ??= Environment.ProcessPath; var version = UpdateSettings.InstalledVersion();
        var book = new PeerBook(Path.Combine(new[] { paths.DataDirectory }.Concat(PeerBookPath).ToArray()));
        var side = new InternetSide(UpdateSettings.Product, book, () => Array.Empty<string>(),   // no queue server for the Dev product yet: the neighbours come from the book and the exchange only
            exe is null ? null : port => ShareWindows.OpenFirewall(exe, null, ShareWindows.FirewallRuleNameInternet, "any", port), () => ShareWindows.CloseFirewall(ShareWindows.FirewallRuleNameInternet), null, "0.0.0.0", null, report);
        return new SharingService(root, lan, () => InstalledManifest(paths), UpdateSettings.Product, version,
            async () =>
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretKVN-Next/" + version);
                var client = new UpdateClient(http, UpdateSettings.Product, UpdateSettings.Channel, UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl);
                return await ShareAdopt.AdoptInstalledListAsync(paths.DataDirectory, version, InstalledList,
                    async () => { try { var signed = await client.FetchSignedAsync(UpdateSettings.FeedUrl, version, true); return signed is null ? new ShareAdopt.Lookup(null, "новее нет, но и списка этой версии нет") : new ShareAdopt.Lookup(new ShareAdopt.Release(signed.Manifest.Version, () => Task.FromResult(signed))); } catch (Exception e) when (e is UpdateException or ManifestException or HttpRequestException or TaskCanceledException) { return new ShareAdopt.Lookup(null, e.Message); } }, report);
            },
            exe, () => ShareWindows.PrivateNetwork(), e => ShareWindows.OpenFirewall(e), ShareProtocol.DiscoveryPortNext, "0.0.0.0", false, report, internet, side, () => ManifestBlob(paths), () => Path.Combine(paths.DataDirectory, "runtime", "share-hashes.json"));
    }
}
