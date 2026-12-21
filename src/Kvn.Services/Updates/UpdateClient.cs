using System.Security.Cryptography;
using System.Text.Json.Nodes;
namespace Kvn.Services.Updates;

public sealed class UpdateException(string message, string code) : Exception(message) { public string Code { get; } = code; }
/// A verified offer: the signed list says what the version is, and where its installer lies.
/// A release of the feed with its signed list verified: the raw bytes and the signature, the list itself and the way to find an asset's address.
public sealed record SignedRelease(JsonObject Release, JsonArray Assets, byte[] Raw, string Signature, Manifest Manifest, Func<string, string> UrlOf);
public sealed record UpdateOffer(string Version, string Notes, Manifest Manifest, string InstallerUrl, SignedRelease? Signed = null);

/// Checking for a new version and fetching it (the client half of `updates/app_updater.py`, without its mirrors and delta zips): the release feed names the files of the newest release; the program takes only `update-manifest.json` and its
/// signature from it, verifies the signature over the BYTES with the trusted keys, and believes the installer only as the signed list describes it (name, size, SHA-256). A feed that lies about a file changes nothing: the file must match the list.
public sealed class UpdateClient(HttpClient http, string product, string channel, IReadOnlyDictionary<string, byte[]> trustedKeys, Func<string, bool>? isTrustedUrl = null)
{
    public const int MaxFeedBytes = 2 * 1024 * 1024, MaxSignatureBytes = 1024;
    readonly Func<string, bool> _trusted = isTrustedUrl ?? (_ => true);

    async Task<byte[]> GetAsync(string url, int limit, CancellationToken ct)
    {
        if (!_trusted(url)) throw new UpdateException("адрес файла выпуска не из списка доверенных", "url");
        using var reply = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); reply.EnsureSuccessStatusCode();
        if (reply.Content.Headers.ContentLength is { } n && n > limit) throw new UpdateException("файл больше допустимого", "size");
        await using var stream = await StallGuard.BodyAsync(reply, StallGuard.Limit, ct); using var buffer = new MemoryStream(); var chunk = new byte[16 * 1024]; int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0) { buffer.Write(chunk, 0, read); if (buffer.Length > limit) throw new UpdateException("файл больше допустимого", "size"); }
        return buffer.ToArray();
    }

    /// The version a release tag names: `v0.9.0-dev10` is 0.9.0.10, `v0.9.0` is 0.9.0 with the highest fourth number (a stable release is newer than the Dev line of its number). Anything else is unknown.
    public static Version? TagVersion(string? tag)
    {
        var t = (tag ?? "").Trim().TrimStart('v', 'V');
        var dev = System.Text.RegularExpressions.Regex.Match(t, @"^(\d+)\.(\d+)\.(\d+)-dev(\d+)$"); if (dev.Success) return new Version(int.Parse(dev.Groups[1].Value), int.Parse(dev.Groups[2].Value), int.Parse(dev.Groups[3].Value), int.Parse(dev.Groups[4].Value));
        var plain = System.Text.RegularExpressions.Regex.Match(t, @"^(\d+)\.(\d+)\.(\d+)$"); return plain.Success ? new Version(int.Parse(plain.Groups[1].Value), int.Parse(plain.Groups[2].Value), int.Parse(plain.Groups[3].Value), int.MaxValue) : null;
    }

    /// The release a client should look at: the highest VERSION among the published ones, not the first of the list. GitHub orders the list by the date of the commit a tag points at and breaks ties by the tag name as a string,
    /// so «v0.9.0-dev10» once sat below «v0.9.0-dev9» and no installed build was offered it (2026-11-28). The tag only chooses which release to read; the signed list inside it still decides what is believed.
    public static JsonObject? NewestRelease(JsonArray list) => list.OfType<JsonObject>().Where(r => r["draft"]?.GetValue<bool>() != true)
        .Select((r, i) => (Release: r, Version: TagVersion(r["tag_name"]?.ToString()), Index: i)).OrderByDescending(x => x.Version is not null).ThenByDescending(x => x.Version).ThenBy(x => x.Index).Select(x => x.Release).FirstOrDefault();

    /// `https://api.github.com/repos/o/r/releases…` → `https://github.com/o/r/releases.atom`; null for any other feed.
    public static string? AtomFeedOf(string feedUrl)
    {
        var m = System.Text.RegularExpressions.Regex.Match(feedUrl, @"^https://api\.github\.com/repos/([\w.-]+)/([\w.-]+)/releases(?:[/?#]|$)"); return m.Success ? $"https://github.com/{m.Groups[1].Value}/{m.Groups[2].Value}/releases.atom" : null;
    }

    /// The tags an Atom feed of GitHub releases names (the order of the feed is not trusted: the caller takes the highest version).
    public static IReadOnlyList<string> AtomTags(string atom) => System.Text.RegularExpressions.Regex.Matches(atom, @"<id>tag:github\.com,2008:Repository/\d+/([^<\s]+)</id>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();

    async Task<(JsonObject Release, string DownloadBase)> AtomReleaseAsync(string atomUrl, CancellationToken ct)
    {
        var tags = AtomTags(System.Text.Encoding.UTF8.GetString(await GetAsync(atomUrl, MaxFeedBytes, ct)));
        var tag = tags.Select((t, i) => (Tag: t, Version: TagVersion(t), Index: i)).Where(x => x.Version is not null).OrderByDescending(x => x.Version).ThenBy(x => x.Index).Select(x => x.Tag).FirstOrDefault()
            ?? throw new UpdateException("в ленте выпусков нет ни одной версии", "feed");
        var baseUrl = atomUrl[..^"releases.atom".Length] + "releases/download/" + Uri.EscapeDataString(tag) + "/";
        JsonObject Asset(string name) => new() { ["name"] = name, ["browser_download_url"] = baseUrl + Uri.EscapeDataString(name) };
        return (new JsonObject { ["tag_name"] = tag, ["draft"] = false, ["body"] = "", ["assets"] = new JsonArray(Asset(ReleaseManifest.ManifestName), Asset(ReleaseManifest.SignatureName)) }, baseUrl);
    }

    /// The newest release of the feed with its signed list read and verified (the signature over the BYTES): the raw list and the signature are kept so that they can be saved or handed to neighbours. Null when
    /// the list is not newer than `installed` (and `allowSame` is off): nothing newer is not an error.
    public async Task<SignedRelease?> FetchSignedAsync(string feedUrl, string installed, bool allowSame = false, CancellationToken ct = default)
    {
        // GitHub lists releases (pre-releases too) as an array, Forgejo "latest" is one object
        JsonObject? release; string? downloadBase = null;
        try
        {
            try { var feed = JsonNode.Parse(await GetAsync(feedUrl, MaxFeedBytes, ct)); release = feed is JsonArray list ? NewestRelease(list) : feed as JsonObject; }
            catch (HttpRequestException) when (AtomFeedOf(feedUrl) is { } atom)
            {
                // The GitHub API answers 60 requests an hour per address («403 rate limit exceeded» for many programs behind one address). The Atom feed of the same releases is not counted that way and the files are plain downloads:
                // the tag is read from the feed, the signed list is fetched from the tag's download address, and the signature over its bytes decides what is believed, exactly as for the API.
                (release, downloadBase) = await AtomReleaseAsync(atom, ct);
            }
        }
        catch (System.Text.Json.JsonException) { throw new UpdateException("ответ сервера не разобрался", "feed"); }
        if (release?["assets"] is not JsonArray assets) throw new UpdateException("в ответе сервера нет файлов выпуска", "feed");
        string UrlOf(string name) => downloadBase is not null ? downloadBase + Uri.EscapeDataString(name) : assets.OfType<JsonObject>().Where(a => a["name"]?.ToString() == name).Select(a => a["browser_download_url"]?.ToString() ?? "").FirstOrDefault() ?? "";
        var manifestUrl = UrlOf(ReleaseManifest.ManifestName); var signatureUrl = UrlOf(ReleaseManifest.SignatureName);
        if (manifestUrl.Length == 0 || signatureUrl.Length == 0) throw new ManifestException("в выпуске нет подписанного списка", "nosig");
        var raw = await GetAsync(manifestUrl, ReleaseManifest.MaxManifestBytes, ct); var signature = System.Text.Encoding.ASCII.GetString(await GetAsync(signatureUrl, MaxSignatureBytes, ct));
        Manifest manifest;
        try { manifest = ReleaseManifest.LoadSigned(raw, signature, trustedKeys, product, channel, installed, allowSame); }
        catch (ManifestException e) when (e.Code == "stale") { return null; }
        return new SignedRelease(release, assets, raw, signature, manifest, UrlOf);
    }

    /// The offer for a version newer than `installed`, or null when there is none. Throws `UpdateException` / `ManifestException` when the release cannot be believed.
    public async Task<UpdateOffer?> CheckAsync(string feedUrl, string installed, CancellationToken ct = default)
    {
        var signed = await FetchSignedAsync(feedUrl, installed, false, ct); if (signed is null) return null; var manifest = signed.Manifest;
        if (manifest.Installer is null && manifest.Pack is null) throw new ManifestException("в подписанном списке выпуска нет ни архива файлов, ни установщика", "format");
        var installerUrl = ""; if (manifest.Installer is { } installer)   // a light release has no installer: the update goes by files
        {
            installerUrl = signed.UrlOf(installer.Name); if (installerUrl.Length == 0) throw new UpdateException("в выпуске нет установщика, названного в списке", "feed");
            if (!_trusted(installerUrl)) throw new UpdateException("адрес установщика не из списка доверенных", "url");
        }
        return new UpdateOffer(manifest.Version, signed.Release["body"]?.ToString() ?? "", manifest, installerUrl, signed);
    }

    /// Download the installer of the offer into `directory`: the size and the SHA-256 come from the signed list only; a file that does not match is deleted and refused.
    public async Task<string> DownloadAsync(UpdateOffer offer, string directory, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var entry = offer.Manifest.Installer!; Directory.CreateDirectory(directory); var target = Path.Combine(directory, entry.Name); var temp = target + ".part";
        try
        {
            using var reply = await http.GetAsync(offer.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct); reply.EnsureSuccessStatusCode();
            using (var sha = SHA256.Create())
            {
                await using var input = await StallGuard.BodyAsync(reply, StallGuard.Limit, ct); await using var output = File.Create(temp); var chunk = new byte[64 * 1024]; long total = 0; int read;
                while ((read = await input.ReadAsync(chunk, ct)) > 0)
                {
                    total += read; if (total > entry.Size) throw new UpdateException("установщик больше, чем сказано в подписанном списке", "size");
                    sha.TransformBlock(chunk, 0, read, null, 0); await output.WriteAsync(chunk.AsMemory(0, read), ct); progress?.Report((double)total / Math.Max(1, entry.Size));
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (total != entry.Size) throw new UpdateException("размер установщика не сошёлся со списком", "size");
                if (!Convert.ToHexString(sha.Hash!).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new UpdateException("контрольная сумма установщика не сошлась со списком", "hash");
            }
            File.Move(temp, target, true); return target;
        }
        catch { try { File.Delete(temp); } catch (IOException) { } throw; }
    }
}
