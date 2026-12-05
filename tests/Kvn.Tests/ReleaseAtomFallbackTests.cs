using Kvn.Services.Updates; using Xunit;
namespace Kvn.Tests;

/// GitHub's API allows 60 requests an hour per address; many programs behind one address get «403 rate limit exceeded». The check then reads the Atom feed of the same releases and the signed list from the tag's download address.
/// Every byte served here is a real capture of the public feed (2026-11-28: the Atom feed with dev2..dev11, the real signed list and signature of v0.9.0-dev11); only the API answer is the real kind of refusal (403).
public class ReleaseAtomFallbackTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);

    sealed class RealCaptures : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString(); Asked.Add(url);
            HttpResponseMessage Ok(byte[] bytes) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            if (url.StartsWith("https://api.github.com/")) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
            if (url.EndsWith("/releases.atom")) return Task.FromResult(Ok(File.ReadAllBytes(Corpus("release-feed.atom.real.xml"))));
            if (url.EndsWith("/v0.9.0-dev11/update-manifest.json")) return Task.FromResult(Ok(File.ReadAllBytes(Corpus("release-dev11.manifest.real.json"))));
            if (url.EndsWith("/v0.9.0-dev11/update-manifest.json.sig")) return Task.FromResult(Ok(File.ReadAllBytes(Corpus("release-dev11.manifest.real.sig"))));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public void The_real_atom_feed_names_the_tags_and_the_api_address_maps_to_it()
    {
        var tags = UpdateClient.AtomTags(File.ReadAllText(Corpus("release-feed.atom.real.xml")));
        Assert.Equal(10, tags.Count); Assert.Equal("v0.9.0-dev11", tags[0]); Assert.Contains("v0.9.0-dev2", tags);
        Assert.Equal("v0.9.0-dev11", tags.OrderByDescending(t => UpdateClient.TagVersion(t)).First());
        Assert.Equal("https://github.com/zapret-discordyoutube/zapret-kvn-next/releases.atom", UpdateClient.AtomFeedOf(UpdateSettings.FeedUrlOf("dev")));
        Assert.Null(UpdateClient.AtomFeedOf("https://git.zapret.moe/api/v1/repos/zapretkvn/zapret-kvn/releases/latest"));
    }

    [Fact]
    public async Task A_refused_api_falls_back_to_the_atom_feed_and_the_signed_list_still_decides()
    {
        var replay = new RealCaptures(); using var http = new HttpClient(replay); var client = new UpdateClient(http, "zapret-kvn-next", "dev", UpdateSettings.TrustedKeys, UpdateSettings.IsTrustedUrl);
        var offer = await client.CheckAsync(UpdateSettings.FeedUrlOf("dev"), "0.9.0.10");
        Assert.NotNull(offer); Assert.Equal("0.9.0.11", offer!.Version);
        Assert.Equal("https://github.com/zapret-discordyoutube/zapret-kvn-next/releases/download/v0.9.0-dev11/" + offer.Manifest.Installer!.Name, offer.InstallerUrl);
        Assert.Equal(offer.Signed!.UrlOf(offer.Manifest.Pack!.Name), "https://github.com/zapret-discordyoutube/zapret-kvn-next/releases/download/v0.9.0-dev11/" + offer.Manifest.Pack!.Name);
        Assert.StartsWith("https://api.github.com/", replay.Asked[0]); Assert.EndsWith("/releases.atom", replay.Asked[1]);   // the API first, then the feed
        Assert.Null(await client.CheckAsync(UpdateSettings.FeedUrlOf("dev"), "0.9.0.11"));   // nothing newer: not an error
        // a list whose signature does not match is refused on this route too
        var tampered = File.ReadAllBytes(Corpus("release-dev11.manifest.real.json")); tampered[200] ^= 1;
        using var bad = new HttpClient(new Tamper(tampered)); var e = await Assert.ThrowsAsync<ManifestException>(() => new UpdateClient(bad, "zapret-kvn-next", "dev", UpdateSettings.TrustedKeys).CheckAsync(UpdateSettings.FeedUrlOf("dev"), "0.9.0.10")); Assert.Equal("sign", e.Code);
    }

    sealed class Tamper(byte[] manifest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString(); HttpResponseMessage Ok(byte[] b) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
            if (url.StartsWith("https://api.github.com/")) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
            if (url.EndsWith("/releases.atom")) return Task.FromResult(Ok(File.ReadAllBytes(Corpus("release-feed.atom.real.xml"))));
            if (url.EndsWith("update-manifest.json")) return Task.FromResult(Ok(manifest));
            return Task.FromResult(Ok(File.ReadAllBytes(Corpus("release-dev11.manifest.real.sig"))));
        }
    }
}
