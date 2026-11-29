using Kvn.Services.Updates; using Xunit;
namespace Kvn.Tests;

/// The pointers here were made by the real tool (`tools/channel_pointer.py`) with the real owner-held key kvn-2026a for the real Dev 12 release (they are not published): the signature is real, so the reader is tested against what the publisher will really write.
public class ChannelPointerTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static (byte[] Raw, string Sig) Real(string stem) => (File.ReadAllBytes(Corpus(stem + ".pointer.real.json")), File.ReadAllText(Corpus(stem + ".pointer.real.sig")));
    static ChannelPointer Load(string stem, string product = "zapret-kvn-next", string channel = "dev") { var (raw, sig) = Real(stem); return ChannelPointer.LoadSigned(raw, sig, UpdateSettings.TrustedKeys, product, channel); }

    [Fact]
    public void A_real_signed_pointer_is_read_with_every_field()
    {
        var p = Load("channel-dev12"); Assert.Equal("0.9.0.12", p.Version); Assert.Equal("kvn-2026a", p.Key); Assert.Equal(2, p.Mirrors.Count); Assert.Empty(p.Withdrawn); Assert.Equal(100, p.Rollout); Assert.Equal("release-notes.md", p.NotesName); Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Corpus("release-dev12.notes.real.md")))).ToLowerInvariant(), p.NotesSha256);
        Assert.All(p.Mirrors, m => Assert.True(m.StartsWith("https://") && m.EndsWith("/")));
        var w = Load("channel-dev12-withdrawn11-rollout40"); Assert.Equal(new[] { "0.9.0.11" }, w.Withdrawn); Assert.Equal(40, w.Rollout); Assert.True(w.Issued > p.Issued);
    }

    [Fact]
    public void Every_changed_byte_a_wrong_channel_and_a_wrong_key_are_refused()
    {
        var (raw, sig) = Real("channel-dev12");
        for (int i = 0; i < raw.Length; i += 7) { var bad = (byte[])raw.Clone(); bad[i] ^= 1; Assert.Throws<ManifestException>(() => ChannelPointer.LoadSigned(bad, sig, UpdateSettings.TrustedKeys, "zapret-kvn-next", "dev")); }
        Assert.Equal("product", Assert.Throws<ManifestException>(() => ChannelPointer.LoadSigned(raw, sig, UpdateSettings.TrustedKeys, "zapret-kvn", "stable")).Code);   // a stable client never follows a Dev pointer
        Assert.Equal("sign", Assert.Throws<ManifestException>(() => ChannelPointer.LoadSigned(raw, sig, new Dictionary<string, byte[]>(), "zapret-kvn-next", "dev")).Code);
        var (_, other) = Real("channel-dev12-withdrawn11-rollout40"); Assert.Equal("sign", Assert.Throws<ManifestException>(() => ChannelPointer.LoadSigned(raw, other, UpdateSettings.TrustedKeys, "zapret-kvn-next", "dev")).Code);   // another pointer's signature
    }

    [Fact]
    public void The_decision_follows_version_age_withdrawal_and_the_rollout_share()
    {
        var p = Load("channel-dev12"); var w = Load("channel-dev12-withdrawn11-rollout40");
        Assert.Equal(PointerVerdict.Offer, p.Decide("0.9.0.11", 0, "any-install"));
        Assert.Equal(PointerVerdict.UpToDate, p.Decide("0.9.0.12", 0, "any-install")); Assert.Equal(PointerVerdict.UpToDate, p.Decide("0.9.0.13", 0, "any-install"));
        Assert.Equal(PointerVerdict.OlderPointer, p.Decide("0.9.0.11", p.Issued + 1, "any-install"));   // a stale mirror cannot roll a client back
        Assert.Equal(PointerVerdict.Offer, p.Decide("0.9.0.11", p.Issued, "any-install"));              // the same pointer again is not older
        var ids = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        int inShare = ids.Count(id => w.Decide("0.9.0.10", 0, id) == PointerVerdict.Offer); Assert.InRange(inShare, 2000 * 40 / 100 - 120, 2000 * 40 / 100 + 120);   // 40 % ± 6 points
        Assert.All(ids, id => Assert.Equal(w.Decide("0.9.0.10", 0, id), w.Decide("0.9.0.10", 0, id)));                                                              // an install keeps its share
        Assert.All(ids, id => Assert.Equal(PointerVerdict.MoveOffWithdrawn, w.Decide("0.9.0.11", 0, id)));                                                           // a withdrawn build moves off whatever the share says
        Assert.All(ids.Where(id => w.Decide("0.9.0.10", 0, id) == PointerVerdict.NotInRollout), id => Assert.True(ChannelPointer.Bucket(id, w.Version) >= 40));
    }
}
