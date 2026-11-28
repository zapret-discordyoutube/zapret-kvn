using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Kvn.Services.Updates;
using Xunit;
namespace Kvn.Tests;

/// Parity of the signed release reader with Python (tools/golden_manifest.py): the REAL manifest and signature of the public release v0.8.140 are verified with the trusted keys of the Python app, tampered copies are refused with the
/// same codes, shape errors after a good signature are refused with the same words, and Ed25519 signs and verifies like Python (signatures are deterministic, so they are compared byte for byte).
public class UpdateTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "manifest.golden.json")))!;
    static byte[] Hex(string h) => Convert.FromHexString(h);

    [Fact]
    public void Ed25519_signs_and_verifies_exactly_like_Python()
    {
        foreach (var v in ((JsonArray)Golden["vectors"]!).Cast<JsonObject>())
        {
            var seed = Hex(v["seed"]!.ToString()); var message = Hex(v["message"]!.ToString()); var expected = Hex(v["signature"]!.ToString());
            Assert.Equal(Hex(v["public"]!.ToString()), Ed25519.PublicKeyFromSeed(seed)); Assert.Equal(expected, Ed25519.Sign(seed, message)); Assert.True(Ed25519.Verify(Hex(v["public"]!.ToString()), expected, message));
            Assert.Equal(v["bad_message"]!.GetValue<bool>(), Ed25519.Verify(Hex(v["public"]!.ToString()), expected, message.Concat(new byte[] { (byte)'x' }).ToArray()));
            var broken = (byte[])expected.Clone(); broken[10] ^= 1; Assert.False(Ed25519.Verify(Hex(v["public"]!.ToString()), broken, message)); Assert.False(Ed25519.Verify(new byte[32], expected, message));
        }
    }

    static string Summary(Manifest m) => new JsonObject
    {
        ["product"] = m.Product, ["channel"] = m.Channel, ["version"] = m.Version, ["created"] = m.Created, ["key"] = m.Key, ["files"] = m.Files.Count, ["patches"] = m.Patches.Count,
        ["installer"] = m.Installer is null ? null : new JsonArray(m.Installer.Name, m.Installer.Size, m.Installer.Sha256),
        ["files_hash"] = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", m.Files.Select(f => $"{f.Path}|{f.Size}|{f.Sha256}|{f.ZSize}"))))).ToLowerInvariant(),
        ["patches_hash"] = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", m.Patches.Select(p => $"{p.FromSha256}|{p.ToSha256}|{p.Size}|{p.Kind}"))))).ToLowerInvariant(),
    }.ToJsonString();

    [Fact]
    public void The_real_release_manifest_is_accepted_and_every_tampered_copy_or_wrong_shape_is_refused_like_in_Python()
    {
        var trusted = Golden["trusted"]!.AsObject().ToDictionary(kv => kv.Key, kv => Convert.FromBase64String(kv.Value!.ToString())); var raw = File.ReadAllBytes(Path.Combine(Dir, "update-manifest.v0.8.140.json")); var sig = File.ReadAllText(Path.Combine(Dir, "update-manifest.v0.8.140.json.sig"));
        var own = new Dictionary<string, byte[]> { ["testkey"] = Ed25519.PublicKeyFromSeed(Hex(Golden["own_seed"]!.ToString())) }; var bodies = Golden["signed_bodies"]!.AsObject(); var sigs = Golden["signatures"]!.AsObject();
        string P(string name) => name; int accepted = 0, refused = 0;
        foreach (var c in ((JsonArray)Golden["cases"]!).Cast<JsonObject>())
        {
            var name = c["name"]!.ToString(); Manifest? m = null; ManifestException? error = null;
            byte[] r = raw; string s = sig; var keys = (IReadOnlyDictionary<string, byte[]>)trusted; string product = "zapret-kvn", channel = "stable", newer = ""; bool same = false;
            if (bodies.ContainsKey(name)) { r = System.Text.Encoding.UTF8.GetBytes(bodies[name]!.ToString()); s = Convert.ToBase64String(Ed25519.Sign(Hex(Golden["own_seed"]!.ToString()), r)); Assert.Equal(sigs[name]!.ToString(), s); keys = own; var d = JsonNode.Parse(bodies[name]!.ToString())?.AsObject(); product = d?["product"]?.ToString() ?? product; channel = d?["channel"]?.ToString() ?? channel; }
            else switch (name)
            {
                case "real-older-installed": newer = "0.8.139"; break; case "real-same-installed": newer = "0.8.140"; break; case "real-same-installed-allowed": newer = "0.8.140"; same = true; break; case "real-newer-installed": newer = "0.9.0"; break;
                case "wrong-product": product = "other"; break; case "wrong-channel": channel = "dev"; break; case "one-byte-changed": r = (byte[])raw.Clone(); r[100] ^= 1; break;
                case "signature-changed": { var b = Convert.FromBase64String(sig); b[0] ^= 1; s = Convert.ToBase64String(b); break; }
                case "signature-short": s = Convert.ToBase64String(new byte[10].Select(_ => (byte)'x').ToArray()); break; case "signature-junk": s = "!!!"; break; case "signature-padding": s = sig.Trim().TrimEnd('='); break;
                case "too-large": r = Enumerable.Repeat((byte)' ', ReleaseManifest.MaxManifestBytes + 1).ToArray(); break; case "empty": r = Array.Empty<byte>(); break; case "bad-version-installed": newer = "abc"; break;
            }
            try { m = ReleaseManifest.LoadSigned(r, s, keys, product, channel, newer, same); } catch (ManifestException e) { error = e; }
            if (c["ok"]!.GetValue<bool>()) { Assert.True(m is not null, $"{name}: refused with {error?.Code}: {error?.Message}"); Assert.Equal(c["manifest"]!.ToJsonString(), Summary(m!)); accepted++; }
            else { Assert.True(error is not null, $"{name}: accepted"); Assert.True(error!.Code == c["code"]!.ToString() && error.Message == c["message"]!.ToString(), $"{name}: {error.Code} '{error.Message}' vs {c["code"]} '{c["message"]}'"); refused++; }
        }
        Assert.True(accepted >= 6 && refused >= 25, $"accepted {accepted}, refused {refused}");
        Assert.Equal(("zapret-kvn", "stable", "0.8.140"), (ReleaseManifest.Parse(JsonNode.Parse(raw)).Product, ReleaseManifest.Parse(JsonNode.Parse(raw)).Channel, ReleaseManifest.Parse(JsonNode.Parse(raw)).Version));
    }

    [Fact]
    public void Versions_compare_by_four_numbers_like_the_Python_reader()
    {
        Assert.Equal(1, ReleaseManifest.CompareVersions("0.8.140", "0.8.139")); Assert.Equal(0, ReleaseManifest.CompareVersions("1.2", "1.2.0.0")); Assert.Equal(-1, ReleaseManifest.CompareVersions("0.9", "0.10")); Assert.Throws<ManifestException>(() => ReleaseManifest.CompareVersions("1.2.3.4.5", "1"));
    }
}
