using Kvn.Services.Updates; using Xunit;
namespace Kvn.Tests;

/// The client of the channel pointer against REAL bytes: the pointers made by the real tool with the real key, the real signed list and signature of Dev 12 (public captures), the real notes file. Only the network is replayed: each "host" answers with the real file
/// or refuses the way a real host does (a closed connection, 404). A source that lies (a stale pointer, a changed byte, another release's list) must change nothing.
public class ChannelClientTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    const string Forgejo = "https://git.zapret.moe/zapretkvn/zapret-kvn/raw/branch/update-channels/", GitHubRaw = "https://raw.githubusercontent.com/zapret-discordyoutube/zapret-kvn/update-channels/";
    const string Dev12Github = "https://github.com/zapret-discordyoutube/zapret-kvn-next/releases/download/v0.9.0-dev12/", Dev12Forgejo = "https://git.zapret.moe/zapretkvn/zapret-kvn/releases/download/v0.9.0-dev12/";

    /// url prefix → how that host answers; an entry null = the host is down.
    sealed class Hosts : HttpMessageHandler
    {
        public Dictionary<string, byte[]?> Files { get; } = new(); public List<string> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString(); lock (Asked) Asked.Add(url);
            if (!Files.TryGetValue(url, out var bytes)) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            if (bytes is null) throw new HttpRequestException("connection closed");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
    static byte[] B(string name) => File.ReadAllBytes(Corpus(name));
    static void Pointer(Hosts h, string baseUrl, string stem, Func<byte[], byte[]>? alter = null) { h.Files[baseUrl + "dev.json"] = alter?.Invoke(B(stem + ".pointer.real.json")) ?? B(stem + ".pointer.real.json"); h.Files[baseUrl + "dev.json.sig"] = B(stem + ".pointer.real.sig"); }
    static void Release(Hosts h, string mirror, string manifest = "release-dev12.manifest.real") { h.Files[mirror + "update-manifest.json"] = B(manifest + ".json"); h.Files[mirror + "update-manifest.json.sig"] = B(manifest + ".sig"); h.Files[mirror + "release-notes.md"] = B("release-dev12.notes.real.md"); }
    static ChannelClient Client(Hosts h) => new(new HttpClient(h), "zapret-kvn-next", "dev", UpdateSettings.TrustedKeys);
    static readonly string[] Sources = { Forgejo, GitHubRaw };

    [Fact]
    public async Task The_newest_pointer_wins_over_a_stale_source_and_the_signed_list_and_notes_are_verified()
    {
        var h = new Hosts(); Pointer(h, Forgejo, "channel-dev12"); Pointer(h, GitHubRaw, "channel-dev12-withdrawn11-rollout40"); Release(h, Dev12Github);   // Forgejo still serves the older pointer
        var check = await Client(h).CheckAsync(Sources, "0.9.0.11", 0, "install-a");
        Assert.Equal(PointerVerdict.MoveOffWithdrawn, check.Verdict); Assert.True(check.HasUpdate); Assert.Equal("0.9.0.12", check.Signed!.Manifest.Version);   // the newer pointer withdrew 0.9.0.11: no rollout share is needed to leave it
        Assert.Equal("", check.Notes); Assert.Empty(check.Problems);   // the newer pointer carries no notes
        var offer = ChannelClient.OfferOf(check, UpdateSettings.IsTrustedUrl)!; Assert.Equal("0.9.0.12", offer.Version); Assert.StartsWith(Dev12Github + "ZapretKVN-Setup-0.9.0-dev12.exe", offer.InstallerUrl);
    }

    [Fact]
    public async Task One_source_down_changes_nothing_and_all_sources_down_asks_the_next_route()
    {
        var h = new Hosts(); h.Files[Forgejo + "dev.json"] = null; h.Files[Forgejo + "dev.json.sig"] = null; Pointer(h, GitHubRaw, "channel-dev12"); Release(h, Dev12Github);
        var check = await Client(h).CheckAsync(Sources, "0.9.0.11", 0, "install-a"); Assert.Equal(PointerVerdict.Offer, check.Verdict); Assert.Equal("0.9.0.12", check.Signed!.Manifest.Version); Assert.Contains(check.Problems, p => p.Contains("git.zapret.moe"));
        var dead = new Hosts(); dead.Files[Forgejo + "dev.json"] = null; dead.Files[GitHubRaw + "dev.json"] = null;
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(dead).CheckAsync(Sources, "0.9.0.11", 0, "install-a"));   // the route ladder (VPN, bypass of a block) takes it from here
    }

    [Fact]
    public async Task A_changed_byte_in_a_source_is_ignored_and_a_stale_pointer_downloads_nothing()
    {
        var h = new Hosts(); Pointer(h, Forgejo, "channel-dev12", raw => { raw[40] ^= 1; return raw; }); Pointer(h, GitHubRaw, "channel-dev12"); Release(h, Dev12Github);
        var check = await Client(h).CheckAsync(Sources, "0.9.0.11", 0, "install-a"); Assert.Equal(PointerVerdict.Offer, check.Verdict); Assert.Contains(check.Problems, p => p.Contains("git.zapret.moe"));
        var tampered = new Hosts(); Pointer(tampered, Forgejo, "channel-dev12", raw => { raw[40] ^= 1; return raw; }); Pointer(tampered, GitHubRaw, "channel-dev12", raw => { raw[41] ^= 1; return raw; });
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(tampered).CheckAsync(Sources, "0.9.0.11", 0, "install-a"));   // nothing valid: no offer, and no file is fetched
        Assert.DoesNotContain(tampered.Asked, u => u.Contains("update-manifest"));
        var stale = new Hosts(); Pointer(stale, Forgejo, "channel-dev12"); var seen = await Client(stale).CheckAsync(Sources, "0.9.0.11", long.MaxValue / 2, "install-a");
        Assert.Equal(PointerVerdict.OlderPointer, seen.Verdict); Assert.Null(seen.Signed); Assert.DoesNotContain(stale.Asked, u => u.Contains("update-manifest"));
    }

    [Fact]
    public async Task A_mirror_with_another_release_is_skipped_for_the_next_mirror_and_wrong_notes_are_not_shown()
    {
        var h = new Hosts(); Pointer(h, Forgejo, "channel-dev12"); Release(h, Dev12Github, "release-dev11.manifest.real"); Release(h, Dev12Forgejo);   // the first mirror hands out the real Dev 11 list under the Dev 12 address
        var check = await Client(h).CheckAsync(new[] { Forgejo }, "0.9.0.11", 0, "install-a"); Assert.Equal("0.9.0.12", check.Signed!.Manifest.Version); Assert.StartsWith(Dev12Forgejo, check.Signed.UrlOf("x")); Assert.Contains("Двенадцатая пробная сборка", check.Notes); Assert.Contains(check.Problems, p => p.Contains("0.9.0.11"));
        var wrongNotes = new Hosts(); Pointer(wrongNotes, Forgejo, "channel-dev12"); Release(wrongNotes, Dev12Github); wrongNotes.Files[Dev12Github + "release-notes.md"] = System.Text.Encoding.UTF8.GetBytes("поддельные заметки");
        var c2 = await Client(wrongNotes).CheckAsync(new[] { Forgejo }, "0.9.0.11", 0, "install-a"); Assert.True(c2.HasUpdate); Assert.Equal("", c2.Notes); Assert.Contains(c2.Problems, p => p.Contains("контрольной суммой"));
    }

    [Fact]
    public async Task A_channel_without_a_published_pointer_is_not_a_network_failure()
    {
        var h = new Hosts();   // every source answers 404, the way a repository without the branch does
        var e = await Assert.ThrowsAsync<UpdateException>(() => Client(h).CheckAsync(Sources, "0.9.0.11", 0, "install-a")); Assert.Equal("nopointer", e.Code);
    }

    [Fact]
    public async Task An_up_to_date_install_asks_only_for_the_pointer()
    {
        var h = new Hosts(); Pointer(h, Forgejo, "channel-dev12"); var check = await Client(h).CheckAsync(new[] { Forgejo }, "0.9.0.12", 0, "install-a");
        Assert.Equal(PointerVerdict.UpToDate, check.Verdict); Assert.False(check.HasUpdate); Assert.Equal(2, h.Asked.Count);   // dev.json and its signature, nothing else
    }

    [Fact]
    public async Task A_light_release_without_an_installer_is_offered_and_updates_by_files_only()
    {
        // the signed list of Dev 12 with its installer entry removed and signed again with the real key (a light release is made exactly so): the pack is there, the installer is not
        var h = new Hosts(); Pointer(h, Forgejo, "channel-dev12light"); Release(h, Dev12Github, "release-dev12light.manifest.real");
        var check = await Client(h).CheckAsync(Sources, "0.9.0.11", 0, "install-a"); Assert.True(check.HasUpdate); Assert.Null(check.Signed!.Manifest.Installer); Assert.NotNull(check.Signed.Manifest.Pack);
        var offer = ChannelClient.OfferOf(check, UpdateSettings.IsTrustedUrl)!; Assert.Equal("0.9.0.12", offer.Version); Assert.Equal("", offer.InstallerUrl);
        // even a total change of every file never falls back to an installer that does not exist
        var plan = UpdatePlan.Make(offer.Manifest, new Dictionary<string, InstalledFile>()); Assert.False(plan.UseInstaller); Assert.True(plan.Fetch.Count > 0);
    }
}
