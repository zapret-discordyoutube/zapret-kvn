using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// `happ://crypt*` links: the vectors are REAL links of Happ users (published in the research the Python port was built from, kept in `windows/tests/data/happ_vectors.json`): crypt 4 and 5 open to a subscription URL,
/// crypt 1-3 carry private subscriptions and are checked by the length and SHA-256 of the plain text. ChaCha20-Poly1305 is checked against the standard vectors of RFC 8439.
public class HappTests
{
    static readonly JsonArray Vectors = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "happ_vectors.json")))!;

    [Fact]
    public void Every_real_Happ_link_of_every_generation_opens_to_the_same_text_as_in_Python()
    {
        int checkedCount = 0;
        foreach (var v in Vectors.Cast<JsonObject>())
        {
            var link = v["link"]!.GetValue<string>(); var name = v["name"]!.GetValue<string>(); Assert.True(HappCrypt.IsHappCryptLink(link), name);
            var (scheme, text) = HappCrypt.Decrypt(link); Assert.StartsWith("crypt", scheme);
            if (v["expected"] is { } expected) Assert.True(expected.GetValue<string>() == text, $"{name}: {text}");
            else
            {
                Assert.Equal(v["expected_len"]!.GetValue<int>(), text.Length);
                Assert.Equal(v["expected_sha256"]!.GetValue<string>(), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant());
            }
            checkedCount++;
        }
        Assert.Equal(6, checkedCount);
        Assert.Equal(new[] { "crypt", "crypt2", "crypt3", "crypt4", "crypt5", "crypt5" }, Vectors.Cast<JsonObject>().Select(v => HappCrypt.Decrypt(v["link"]!.GetValue<string>()).Scheme).ToArray());
    }

    [Fact]
    public void A_damaged_link_is_refused_with_a_reason_and_never_with_a_crash()
    {
        var good = Vectors.Cast<JsonObject>().First(v => v["name"]!.GetValue<string>().StartsWith("crypt5-salted"))["link"]!.GetValue<string>();
        foreach (var bad in new[] { "happ://crypt/", "happ://crypt5/", "happ://crypt5/abc", "happ://crypt4/!!!!", "happ://crypt2/QUJD", good[..^6] + "AAAAAA", good.Replace("happ://crypt5/", "happ://crypt4/"), "https://example.com" })
        {
            var e = Assert.Throws<HappCryptException>(() => HappCrypt.Decrypt(bad)); Assert.True(e.Message.Length > 10, bad);
        }
        Assert.False(HappCrypt.IsHappCryptLink("happ://add/https://x")); Assert.True(HappCrypt.IsHappCryptLink("  HAPP://CRYPT3/abc "));
    }

    [Fact]
    public void ChaCha20_Poly1305_and_Poly1305_equal_OpenSSL_for_every_length_and_refuse_a_changed_message()
    {
        var records = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "chacha.golden.json")))!; Assert.Equal(13, records.Count);
        foreach (var r in records.Cast<JsonObject>())
        {
            byte[] H(string k) => Convert.FromHexString(r[k]!.GetValue<string>()); var key = H("key"); var nonce = H("nonce"); var plain = H("plain"); var sealedBytes = H("sealed");
            Assert.Equal(plain, HappCrypt.ChaCha20Poly1305Open(key, nonce, sealedBytes));
            var polyKey = H("poly_key"); Assert.Equal(H("poly_tag"), HappCrypt.Poly1305(polyKey, plain));
            var broken = (byte[])sealedBytes.Clone(); broken[^1] ^= 1; Assert.Throws<CryptographicException>(() => HappCrypt.ChaCha20Poly1305Open(key, nonce, broken));
            if (plain.Length > 0) { var changed = (byte[])sealedBytes.Clone(); changed[0] ^= 1; Assert.Throws<CryptographicException>(() => HappCrypt.ChaCha20Poly1305Open(key, nonce, changed)); }
        }
    }

    [Fact]
    public void A_subscription_given_as_a_Happ_crypt_link_is_resolved_to_its_URL_with_the_Happ_client_profile()
    {
        var link = Vectors.Cast<JsonObject>().First(v => v["name"]!.GetValue<string>().StartsWith("crypt4"))["link"]!.GetValue<string>();
        var (url, hint) = SubscriptionHttp.ResolveSource(link); Assert.Equal("https://premiumt.shop/sub/5ESXeShpoSc_mbKK", url); Assert.Equal("happ", hint);
        Assert.Throws<SubscriptionFetchException>(() => SubscriptionHttp.ResolveSource("happ://crypt5/abc"));
    }
}
