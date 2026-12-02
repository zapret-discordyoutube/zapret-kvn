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

/// A tiny real HTTP server over a TCP listener: path -> bytes (the release feed and its files).
/// Progress reported on the calling thread, so a test reads the value the download really reported without waiting for the thread pool.
sealed class InlineProgress : IProgress<double> { public double Last; public void Report(double value) => Last = value; }

sealed class FileServer : IDisposable
{
    readonly System.Net.Sockets.TcpListener _l = new(System.Net.IPAddress.Loopback, 0); readonly Task _loop; public Dictionary<string, byte[]> Files { get; } = new();
    public string Base => $"http://127.0.0.1:{((System.Net.IPEndPoint)_l.LocalEndpoint).Port}";
    public FileServer() { _l.Start(); _loop = Task.Run(async () => { while (true) { System.Net.Sockets.TcpClient c; try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; } _ = Task.Run(() => Serve(c)); } }); }
    async Task Serve(System.Net.Sockets.TcpClient c)
    {
        using (c) { var s = c.GetStream(); var buf = new byte[4096]; int n = await s.ReadAsync(buf); var line = System.Text.Encoding.ASCII.GetString(buf, 0, n).Split(' ')[1];
            if (Files.TryGetValue(line, out var body)) { await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n")); await s.WriteAsync(body); }
            else await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")); }
    }
    public void Dispose() => _l.Stop();
}

public class UpdateClientTests
{
    static readonly byte[] Seed = Enumerable.Range(0, 32).Select(i => (byte)(i * 3 + 1)).ToArray();
    static IReadOnlyDictionary<string, byte[]> Keys => new Dictionary<string, byte[]> { ["testkey"] = Ed25519.PublicKeyFromSeed(Seed) };

    static (FileServer Server, byte[] Installer) Release(string version, Action<JsonObject>? tamper = null, byte[]? served = null)
    {
        var server = new FileServer(); var installer = RandomNumberGenerator.GetBytes(300_000); var name = $"ZapretKVN-Setup-{version}.exe";
        var manifest = new JsonObject { ["schema"] = 1, ["product"] = "zapret-kvn-next", ["channel"] = "dev", ["version"] = version, ["created"] = 1795000000, ["key"] = "testkey", ["files"] = new JsonArray(new JsonObject { ["path"] = "ZapretKVN.exe", ["size"] = 5, ["sha256"] = new string('a', 64) }),
            ["installer"] = new JsonObject { ["name"] = name, ["size"] = installer.Length, ["sha256"] = Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant() } };
        tamper?.Invoke(manifest); var raw = System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString()); var sig = Convert.ToBase64String(Ed25519.Sign(Seed, raw));
        server.Files["/feed"] = System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["tag_name"] = "v" + version, ["body"] = "Release notes", ["assets"] = new JsonArray(
            new JsonObject { ["name"] = "update-manifest.json", ["browser_download_url"] = server.Base + "/m" }, new JsonObject { ["name"] = "update-manifest.json.sig", ["browser_download_url"] = server.Base + "/s" }, new JsonObject { ["name"] = name, ["browser_download_url"] = server.Base + "/i" }) }.ToJsonString());
        server.Files["/m"] = raw; server.Files["/s"] = System.Text.Encoding.ASCII.GetBytes(sig); server.Files["/i"] = served ?? installer; return (server, installer);
    }

    [Fact]
    public async Task A_newer_signed_release_is_offered_downloaded_and_checked_against_the_signed_list()
    {
        var (server, installer) = Release("0.9.5"); using var _ = server; using var http = new HttpClient(); var client = new UpdateClient(http, "zapret-kvn-next", "dev", Keys); var dir = Path.Combine(Path.GetTempPath(), "kvn-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Assert.Null(await client.CheckAsync(server.Base + "/feed", "0.9.5")); Assert.Null(await client.CheckAsync(server.Base + "/feed", "0.9.6"));   // nothing newer: no offer, no error
            var offer = await client.CheckAsync(server.Base + "/feed", "0.9.0"); Assert.NotNull(offer); Assert.Equal("0.9.5", offer!.Version); Assert.Equal("Release notes", offer.Notes);
            var progress = new InlineProgress(); var path = await client.DownloadAsync(offer, dir, progress); Assert.Equal(installer, File.ReadAllBytes(path)); Assert.False(File.Exists(path + ".part"));
            Assert.True(progress.Last > 0.9);   // an inline reporter: Progress<T> posts to the thread pool and on a loaded machine its last report lagged the finished download (failed the release gate once, 2026-12-02)
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task A_tampered_list_a_wrong_product_a_swapped_installer_and_an_untrusted_address_are_refused()
    {
        using var http = new HttpClient(); var dir = Path.Combine(Path.GetTempPath(), "kvn-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var (s1, _) = Release("0.9.5"); using (s1) { s1.Files["/m"][50] ^= 1; var e = await Assert.ThrowsAsync<ManifestException>(() => new UpdateClient(http, "zapret-kvn-next", "dev", Keys).CheckAsync(s1.Base + "/feed", "0.9.0")); Assert.Equal("sign", e.Code); }
            var (s2, _) = Release("0.9.5"); using (s2) { var e = await Assert.ThrowsAsync<ManifestException>(() => new UpdateClient(http, "zapret-kvn", "stable", Keys).CheckAsync(s2.Base + "/feed", "0.9.0")); Assert.Equal("product", e.Code); }
            var (s3, installer3) = Release("0.9.5", served: RandomNumberGenerator.GetBytes(300_000)); using (s3)
            { var offer = (await new UpdateClient(http, "zapret-kvn-next", "dev", Keys).CheckAsync(s3.Base + "/feed", "0.9.0"))!; var e = await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(http, "zapret-kvn-next", "dev", Keys).DownloadAsync(offer, dir)); Assert.Equal("hash", e.Code); Assert.Empty(Directory.Exists(dir) ? Directory.GetFiles(dir) : Array.Empty<string>()); }
            var (s4, _) = Release("0.9.5", served: new byte[400_000]); using (s4)
            { var offer = (await new UpdateClient(http, "zapret-kvn-next", "dev", Keys).CheckAsync(s4.Base + "/feed", "0.9.0"))!; var e = await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(http, "zapret-kvn-next", "dev", Keys).DownloadAsync(offer, dir)); Assert.Equal("size", e.Code); }
            var (s5, _) = Release("0.9.5"); using (s5) { var e = await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(http, "zapret-kvn-next", "dev", Keys, url => false).CheckAsync(s5.Base + "/feed", "0.9.0")); Assert.Equal("url", e.Code); }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// The REAL public feed of the stable Python app with its real signed list: the whole chain of the check runs on real data (the installer itself, 100+ MB, is not downloaded here).
    [Fact]
    public async Task The_real_public_release_feed_gives_a_verified_offer_with_the_Python_apps_trusted_keys()
    {
        var golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "manifest.golden.json")))!; var trusted = golden["trusted"]!.AsObject().ToDictionary(kv => kv.Key, kv => Convert.FromBase64String(kv.Value!.ToString()));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) }; UpdateOffer? offer;
        try { offer = await new UpdateClient(http, "zapret-kvn", "stable", trusted).CheckAsync("https://git.zapret.moe/api/v1/repos/zapretkvn/zapret-kvn/releases/latest", "0.8.100"); }
        catch (HttpRequestException e) { File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "update feed: UNPROVEN, the feed is not reachable from here: " + e.Message + Environment.NewLine); return; }
        Assert.NotNull(offer); Assert.True(ReleaseManifest.CompareVersions(offer!.Version, "0.8.140") >= 0); Assert.StartsWith("ZapretKVN-v", offer.Manifest.Installer!.Name);   // the real list names the zip of the release as its installer Assert.True(offer.Manifest.Installer.Size > 50_000_000);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"update feed: verified offer {offer.Version}, installer {offer.Manifest.Installer.Name}{Environment.NewLine}");
    }
}
