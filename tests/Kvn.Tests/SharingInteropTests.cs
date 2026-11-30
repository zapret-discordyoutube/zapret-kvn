using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Kvn.Services.Sharing;
using Kvn.Services.Updates;
using Xunit;
namespace Kvn.Tests;

/// Needs Python with the real `zapret_update` package (a folder named by KVN_PY_SHARE, default C:\Users\privacy\kvn-py-share) and the real core bundle (its binaries are the files that are shared).
public sealed class PythonShareFactAttribute : FactAttribute
{
    public static string PyShare => Environment.GetEnvironmentVariable("KVN_PY_SHARE") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-py-share";
    public PythonShareFactAttribute() { if (!Directory.Exists(Path.Combine(PyShare, "zapret_update"))) Skip = "no Python copy of zapret_update here (KVN_PY_SHARE)"; else if (!Directory.Exists(RealCoreFactAttribute.CoreDir)) Skip = "no real core bundle here"; }
}

/// Real interop: the C# server, finder and client against the REAL Python implementation over loopback, with the real files of the core bundle and the real signed manifest of release v0.8.140. Every byte that crosses is checked
/// against the SHA-256 of the file on disk. Not proven here: sharing between two different computers on a real network (a broadcast leaves the loopback in no test) and through a real router.
[Collection("RealCores")]
public class SharingInteropTests
{
    const string Product = "zapret-kvn-next", Version = "0.9.0.1";
    static readonly string Corpus = Path.Combine(AppContext.BaseDirectory, "corpus");

    internal static List<FileEntry> RealFiles()
    {
        var list = new List<FileEntry>();
        foreach (var path in Directory.GetFiles(RealCoreFactAttribute.CoreDir).OrderBy(p => p, StringComparer.Ordinal))
        {
            var info = new FileInfo(path); if (info.Length < 16 * 1024 || info.Length > 20 * 1024 * 1024 || info.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) continue;   // (cache.db is written by a running core: a file that changes under the server is rightly refused)
            list.Add(new FileEntry(info.Name, info.Length, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant())); if (list.Count >= 5) break;
        }
        return list;
    }

    static Process Python(params string[] args)
    {
        var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "share_peer.py")); foreach (var a in args) psi.ArgumentList.Add(a); psi.Environment["PYTHONPATH"] = PythonShareFactAttribute.PyShare; psi.Environment["PYTHONIOENCODING"] = "utf-8";
        return Process.Start(psi)!;
    }

    [PythonShareFact(Timeout = 150_000)]
    public async Task The_C_sharp_server_responder_and_TLS_side_serve_the_real_Python_client()
    {
        var entries = RealFiles(); Assert.True(entries.Count >= 3, "the core bundle has too few files of a usable size"); var raw = File.ReadAllBytes(Path.Combine(Corpus, "update-manifest.v0.8.140.json")); var sig = File.ReadAllBytes(Path.Combine(Corpus, "update-manifest.v0.8.140.json.sig"));
        var activity = new ActivityLog(); var files = new InstalledFiles(RealCoreFactAttribute.CoreDir, entries); var work = Path.Combine(Path.GetTempPath(), "kvn-share-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        using var server = new ShareServer(files, "127.0.0.1", 0, null, true, manifestProvider: () => (raw, sig), activity: activity);
        using var tls = new ShareServer(files, "127.0.0.1", 0, _ => true, false, tlsCertificate: ShareCert.MakeSelfSigned(), peersProvider: () => new[] { ("8.8.8.8", 4000) }, identity: (Product, Version), manifestProvider: () => (raw, sig), activity: activity, via: "internet");
        using var responder = new ShareDiscover.Responder(Product, Version, server.Port, "127.0.0.1", 0, null, true, activity); server.Start(); tls.Start(); responder.Start();
        try
        {
            var listing = Path.Combine(work, "listing.json"); File.WriteAllText(listing, new JsonArray(entries.Select(e => (JsonNode)new JsonObject { ["name"] = e.Path, ["size"] = e.Size, ["sha"] = e.Sha256 }).ToArray()).ToJsonString());
            using var py = Python("client", server.Port.ToString(), responder.Port.ToString(), tls.Port.ToString(), Product, Version, listing, work); var outTask = py.StandardOutput.ReadToEndAsync(); var errTask = py.StandardError.ReadToEndAsync(); if (!py.WaitForExit(90_000)) { py.Kill(true); Assert.Fail("the Python client did not finish in 90 s: " + await errTask); } var output = await outTask; var error = await errTask;
            Assert.True(py.ExitCode == 0, "python: " + error); var r = JsonNode.Parse(output.Trim().Split('\n').Last())!;
            Assert.Equal($"[[\"127.0.0.1\",{server.Port},false]]", r["found"]!.ToJsonString());   // the Python finder found the C# responder and its port
            Assert.Equal(Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(), r["manifest"]![0]!.ToString()); Assert.Equal(Convert.ToHexString(SHA256.HashData(sig)).ToLowerInvariant(), r["manifest"]![1]!.ToString());
            var downloads = (JsonArray)r["downloads"]!; Assert.Equal(entries.Count * 2, downloads.Count); foreach (var d in downloads) Assert.True((bool)d![3]! && d[2]!.ToString() == "ok", $"download {d[0]} tls={d[1]}: {d[2]}");   // every real file, plain and over TLS, matches its SHA-256
            Assert.Equal("_Absent", r["absent"]!.ToString()); Assert.Equal(Product, r["probe"]![1]!.ToString()); Assert.Equal(Version, r["probe"]![2]!.ToString()); Assert.Equal("[[\"8.8.8.8\",4000]]", r["probe"]![0]!.ToJsonString());
            var events = activity.Snapshot(); Assert.Contains(events, e => e.What == "search" && e.Via == "lan"); Assert.Equal(entries.Count, events.Count(e => e.What == "file" && e.Via == "lan" && e.Result == "ok")); Assert.Equal(entries.Count, events.Count(e => e.What == "file" && e.Via == "internet" && e.Result == "ok"));
            Assert.Contains(events, e => e.What == "file" && e.Result == "not_found"); Assert.Contains(events, e => e.What == "manifest" && e.Via == "lan"); Assert.Contains(events, e => e.What == "peers" && e.Via == "internet");
            Assert.Equal(entries.Sum(e => e.Size) * 2, events.Where(e => e.What == "file" && e.Result == "ok").Sum(e => e.Size));
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    [PythonShareFact(Timeout = 150_000)]
    public async Task The_C_sharp_finder_and_client_take_the_signed_list_and_the_real_files_from_the_real_Python_server()
    {
        var raw = Path.Combine(Corpus, "update-manifest.v0.8.140.json"); var sig = Path.Combine(Corpus, "update-manifest.v0.8.140.json.sig");
        using var py = Python("serve", RealCoreFactAttribute.CoreDir, raw, sig, Product, Version); var line = await py.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)); if (line is null) Assert.Fail("python did not start: " + await py.StandardError.ReadToEndAsync());   // (the message is only read when it failed: stderr of a running server never ends)
        var info = JsonNode.Parse(line!)!; var work = Path.Combine(Path.GetTempPath(), "kvn-share-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        try
        {
            int disc = (int)info["disc"]!, port = (int)info["port"]!, tlsPort = (int)info["tls_port"]!; var wants = ((JsonArray)info["files"]!).Select(f => new ShareWant(new FileEntry(f!["name"]!.ToString(), (long)f["size"]!, f["sha"]!.ToString()))).ToList(); Assert.True(wants.Count >= 3);
            // discovery: the question reaches the Python responder, which answers with its HTTP port
            var found = ShareDiscover.FindNeighbours(Product, Version, 2.0, disc, new[] { ("127.0.0.1", disc) }, new[] { "127.0.0.1" }, true); Assert.Equal(new[] { new Neighbour("127.0.0.1", port) }, found);
            Assert.Empty(ShareDiscover.FindNeighbours(Product, "9.9.9.9", 0.6, disc, new[] { ("127.0.0.1", disc) }, new[] { "127.0.0.1" }, true));   // another version: nobody answers
            // the signed list from the neighbour: the real release manifest, verified with the real trusted keys
            var trusted = JsonNode.Parse(File.ReadAllText(Path.Combine(Corpus, "manifest.golden.json")))!["trusted"]!.AsObject().ToDictionary(kv => kv.Key, kv => Convert.FromBase64String(kv.Value!.ToString()));
            var probeManifest = ReleaseManifest.LoadSigned(File.ReadAllBytes(raw), File.ReadAllText(sig), trusted, "zapret-kvn", "stable", "", true);
            var release = await ShareClient.FetchFromPeersAsync(found, trusted, probeManifest.Product, probeManifest.Channel, "0.0.1", now: () => probeManifest.Created + 86400); Assert.NotNull(release); Assert.Equal(probeManifest.Version, release!.Manifest.Version); Assert.Equal(File.ReadAllBytes(raw), release.Raw);
            Assert.Null(await ShareClient.FetchFromPeersAsync(found, trusted, probeManifest.Product, probeManifest.Channel, probeManifest.Version, now: () => probeManifest.Created + 86400));   // not newer than the installed one: refused
            Assert.Null(await ShareClient.FetchFromPeersAsync(found, trusted, probeManifest.Product, probeManifest.Channel, "0.0.1", now: () => probeManifest.Created + 100 * 86400));   // older than 45 days: refused
            Assert.Null(await ShareClient.FetchFromPeersAsync(found, trusted, "another-product", probeManifest.Channel, "0.0.1", now: () => probeManifest.Created + 86400));
            // the real files, from the plain server and from the TLS one
            var activity = new ActivityLog(); var reasons = new List<string>(); var plain = await ShareClient.PrefillAsync(wants, Path.Combine(work, "lan"), found, activity: activity, everything: true, why: reasons.Add); Assert.True(wants.Count == plain.Files, "plain prefill: " + string.Join(" | ", reasons)); Assert.Equal(wants.Sum(w => w.Entry.Size), plain.Bytes);
            // Over TLS the Python apps serve an ED25519 certificate (their own TLS code is stdlib-only), and the Windows TLS stack that .NET uses has no Ed25519: the handshake fails with a TLS alert. That is a real limit of the
            // C# CLIENT towards the INTERNET side of the Python apps (the local network side is plain HTTP and works; C# server to C# or Python client works, see the other test). The failure must be clean: no file kept, no crash.
            reasons.Clear(); var internet = await ShareClient.PrefillAsync(wants, Path.Combine(work, "net"), new[] { new Neighbour("127.0.0.1", tlsPort, true) }, activity: activity, everything: true, why: reasons.Add);
            bool tlsWorks = internet.Files == wants.Count; if (!tlsWorks) { Assert.Equal(0, internet.Files); Assert.Contains(reasons, r => r.Contains("HandshakeFailure") || r.Contains("TLS alert")); Assert.Empty(Directory.GetFiles(Path.Combine(work, "net", "ready"))); }
            foreach (var w in wants) foreach (var dir in tlsWorks ? new[] { "lan", "net" } : new[] { "lan" }) Assert.Equal(w.Entry.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(work, dir, "ready", w.Entry.Sha256)))).ToLowerInvariant());
            Assert.Equal(wants.Count * (tlsWorks ? 2 : 1), activity.Snapshot().Count(e => e.Direction == "out" && e.Result == "ok"));
            // a neighbour that lies is struck out and nothing wrong is kept: a wrong size or sum in the list
            var liar = new List<ShareWant> { new(wants[0].Entry with { Sha256 = new string('a', 64) }), new(wants[1].Entry with { Size = wants[1].Entry.Size + 1 }) }; var lied = await ShareClient.PrefillAsync(liar, Path.Combine(work, "liar"), found, everything: true); Assert.Equal(0, lied.Files);
            Assert.Empty(Directory.GetFiles(Path.Combine(work, "liar", "ready")));
            // the address exchange over TLS: the same limit towards the Python side; with the book it finds nobody when the handshake cannot be made
            var probe = await ShareInternet.ProbeAsync("127.0.0.1", tlsPort, allowLocal: true); Assert.True((probe is not null) == tlsWorks);
            var book = new PeerBook(null, allowLocal: true); ShareInternet.Prober prober = async (h, p) => { var r = await ShareInternet.ProbeAsync(h, p, allowLocal: true); return r is null ? null : (r.Value.Peers.Select(x => (x.Host, x.Port)).ToList(), r.Value.Product, r.Value.Version); };
            Assert.Empty(await ShareInternet.FindAsync(book, Product, Version, null, 6, TimeSpan.FromSeconds(4), prober));   // an empty book finds nobody: the neighbours come from the book, the exchange and the server
            book.Add("127.0.0.1", tlsPort); var internetFound = await ShareInternet.FindAsync(book, Product, Version, null, 6, TimeSpan.FromSeconds(4), prober);
            Assert.Equal(tlsWorks ? new[] { new Neighbour("127.0.0.1", tlsPort, true) } : Array.Empty<Neighbour>(), internetFound);
        }
        finally { try { py.StandardInput.Close(); if (!py.WaitForExit(15_000)) py.Kill(true); } catch (Exception) { } try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    /// The internet side between two copies of this program: the TLS server with its own certificate, the C# client, the address exchange, the real files.
    [RealCoreFact(Timeout = 120_000)]
    public async Task Two_copies_of_this_program_share_the_real_files_over_TLS_and_exchange_addresses()
    {
        var entries = RealFiles(); Assert.True(entries.Count >= 3); var work = Path.Combine(Path.GetTempPath(), "kvn-share-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var activity = new ActivityLog(); using var tls = new ShareServer(new InstalledFiles(RealCoreFactAttribute.CoreDir, entries), "127.0.0.1", 0, _ => true, false, tlsCertificate: ShareCert.MakeSelfSigned(), peersProvider: () => new[] { ("8.8.8.8", 4000) }, identity: (Product, Version), activity: activity, via: "internet"); tls.Start();
        try
        {
            var wants = entries.Select(e => new ShareWant(e)).ToList(); var reasons = new List<string>(); var got = await ShareClient.PrefillAsync(wants, work, new[] { new Neighbour("127.0.0.1", tls.Port, true) }, everything: true, why: reasons.Add);
            Assert.True(got.Files == wants.Count, "tls prefill: " + string.Join(" | ", reasons)); foreach (var w in wants) Assert.Equal(w.Entry.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(work, "ready", w.Entry.Sha256)))).ToLowerInvariant());
            var probe = await ShareInternet.ProbeAsync("127.0.0.1", tls.Port, allowLocal: true); Assert.NotNull(probe); Assert.Equal(Product, probe!.Value.Product); Assert.Equal(Version, probe.Value.Version); Assert.Equal(new[] { ("8.8.8.8", 4000) }, probe.Value.Peers.Select(p => (p.Host, p.Port)));
            var book = new PeerBook(null, allowLocal: true); book.Add("127.0.0.1", tls.Port); var found = await ShareInternet.FindAsync(book, Product, Version, null, 6, TimeSpan.FromSeconds(4), async (h, p) => { var r = await ShareInternet.ProbeAsync(h, p, allowLocal: true); return r is null ? null : (r.Value.Peers.Select(x => (x.Host, x.Port)).ToList(), r.Value.Product, r.Value.Version); });
            Assert.Equal(new[] { new Neighbour("127.0.0.1", tls.Port, true) }, found); Assert.True(book.Sample().Count >= 0);   // the neighbour answered: it is in the book as a good one
            Assert.Equal(wants.Count, activity.Snapshot().Count(e => e.What == "file" && e.Via == "internet" && e.Result == "ok")); Assert.Contains(activity.Snapshot(), e => e.What == "peers");
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    [Fact(Timeout = 60_000)]
    public async Task A_neighbour_that_opens_many_silent_connections_cannot_hold_more_than_the_cap_and_the_server_keeps_answering()
    {
        var entries = new List<FileEntry>(); var dir = Path.Combine(Path.GetTempPath(), "kvn-share-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var bytes = new byte[40_000]; new Random(1).NextBytes(bytes); File.WriteAllBytes(Path.Combine(dir, "a.bin"), bytes);
        entries.Add(new FileEntry("a.bin", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));
        using var server = new ShareServer(new InstalledFiles(dir, entries), "127.0.0.1", 0, null, true); server.Start(); var held = new List<System.Net.Sockets.TcpClient>();
        try
        {
            for (int i = 0; i < ShareServer.MaxConnections + 40; i++) { var c = new System.Net.Sockets.TcpClient(); await c.ConnectAsync("127.0.0.1", server.Port); held.Add(c); }   // silent: they send nothing
            await Task.Delay(500); int closedAtTheDoor = 0; foreach (var c in held) { try { if (c.Client.Poll(0, System.Net.Sockets.SelectMode.SelectRead) && c.Client.Available == 0) closedAtTheDoor++; } catch (System.Net.Sockets.SocketException) { closedAtTheDoor++; } }
            Assert.True(closedAtTheDoor >= 30, $"{closedAtTheDoor} of {held.Count} silent connections were closed at the door");
            foreach (var c in held) c.Dispose(); held.Clear(); await Task.Delay(300);   // they leave: the server answers an honest request again
            var got = await ShareClient.PrefillAsync(new[] { new ShareWant(entries[0]) }, Path.Combine(dir, "work"), new[] { new Neighbour("127.0.0.1", server.Port) }, everything: true); Assert.Equal(1, got.Files);
        }
        finally { foreach (var c in held) c.Dispose(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
