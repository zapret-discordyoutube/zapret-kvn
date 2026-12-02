using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Services;
using Kvn.Services.Migration;
using Xunit;
namespace Kvn.Tests;

/// The first start of the new app next to an old (Python) one imports by itself (owner 2026-12-02: "force-update ... while preserving all subscriptions and keys"). On the REAL recorded state files of the Python app (settings written by the real Python code; the protected form made by the real cipher)
/// completed with the real server links of the test person, laid out like a real install. The old files are hashed before and after: they are only read.
public class PythonAutoImportTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// `Programs\Zapret KVN\data\state.enc` holding the real plain state with real servers (a favourite, one in a subscription, one by hand) in it.
    static (string Root, string State, int Servers) RealInstall(string? naiveKey = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "kvn-auto-" + Guid.NewGuid().ToString("N")[..8]); var data = Path.Combine(root, "Programs", "Zapret KVN", "data"); Directory.CreateDirectory(data);
        var state = PythonStateReader.Read(Corpus("python-state.plain.real.json"));
        var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).Take(6).Select(x => x.node.Link).ToList(); if (naiveKey is not null) links.Add(naiveKey); Assert.True(links.Count >= 4);
        var nodes = new JsonArray(); for (int i = 0; i < links.Count; i++) nodes.Add(new JsonObject { ["id"] = "n" + i, ["name"] = "сервер " + i, ["link"] = links[i], ["subscription_id"] = i < 3 ? "s1" : "", ["is_favorite"] = i % 2 == 0 });
        state["nodes"] = nodes; state["subscriptions"] = new JsonArray(new JsonObject { ["id"] = "s1", ["name"] = "Старая подписка", ["url"] = "https://example.invalid/sub", ["update_interval_hours"] = 6 }); state["selected_node_id"] = "n1";
        var path = Path.Combine(data, "state.enc"); File.WriteAllText(path, state.ToJsonString()); return (root, path, links.Count);
    }
    static Library EmptyLibrary(out string dir) { dir = Path.Combine(Path.GetTempPath(), "kvn-autolib-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); return new Library(new StateStore(Path.Combine(dir, "state.dat")), new SubscriptionService()); }

    [RealDataFact]
    public void An_empty_library_next_to_a_readable_old_install_imports_servers_favourites_selection_and_settings_and_leaves_the_old_file_alone()
    {
        var (root, state, count) = RealInstall(); var before = Sha(state); var lib = EmptyLibrary(out var dir);
        try
        {
            var found = PythonDataFinder.Find(null, new[] { Path.Combine(root, "Programs") }); Assert.Contains(state, found);
            var decision = PythonAutoImport.Decide(true, found, p => PythonImportSession.Read(p, "")); Assert.Equal(AutoImportAction.Import, decision.Action); Assert.Equal(state, decision.Path);
            var (subs, servers) = PythonImport.Apply(lib, decision.Read!.Plan!); var cfg = new Settings(); int taken = PythonSettingsImport.Apply(decision.Read.State!, cfg);
            Assert.Equal(1, subs); Assert.Equal(count, servers); Assert.True(taken >= 25); Assert.Equal(count, lib.State.Servers.Count); Assert.Equal("n1", lib.State.SelectedServerId);
            Assert.Equal((count + 1) / 2, lib.State.Servers.Count(s => s.Favorite)); Assert.Equal(3, lib.State.Servers.Count(s => s.SubscriptionId == "s1")); Assert.All(lib.State.Servers, s => Assert.True(s.Link.Length > 0 && s.OutboundJson.Length > 2));
            Assert.Equal(2, cfg.ThemeIndex); Assert.True(cfg.TourDone);   // the settings of the real Python app arrived too
            Assert.Equal(before, Sha(state));   // the old file is only read
        }
        finally { try { Directory.Delete(root, true); Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// NaiveProxy and every other key live in the LINK of a node; the real key of the test person (a private file, never printed) comes over like the rest and is still a Naive server.
    [RealDataFact]
    public void A_naive_key_of_the_old_app_comes_over_as_a_naive_server_with_its_key_intact()
    {
        var keyFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvn-test-naive-rufristal-key"); if (!File.Exists(keyFile)) return;   // not on this machine: unproven here, the test does not pretend
        var key = File.ReadAllText(keyFile).Trim(); var (root, state, count) = RealInstall(key); var lib = EmptyLibrary(out var dir);
        try
        {
            var decision = PythonAutoImport.Decide(true, new[] { state }, p => PythonImportSession.Read(p, "")); Assert.Equal(AutoImportAction.Import, decision.Action); PythonImport.Apply(lib, decision.Read!.Plan!);
            var naive = Assert.Single(lib.State.Servers, s => s.Scheme.StartsWith("naive")); Assert.Equal(key, naive.Link); Assert.Equal(count, lib.State.Servers.Count);
        }
        finally { try { Directory.Delete(root, true); Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_state_protected_by_a_data_password_is_offered_not_imported_and_nothing_is_read_into_the_library()
    {
        var read = PythonAutoImport.Decide(true, new[] { Corpus("python-state.xfenc1.real.txt") }, p => PythonImportSession.Read(p, ""));
        Assert.Equal(AutoImportAction.Offer, read.Action); Assert.True(read.Read!.NeedsPassword); Assert.Null(read.Read.Plan); Assert.Contains("паролем", read.Why);
    }

    [Fact]
    public void A_library_that_already_has_servers_is_left_alone_and_a_missing_old_app_does_nothing()
    {
        int reads = 0; PythonReadResult Read(string p) { reads++; return PythonImportSession.Read(p, ""); }
        Assert.Equal(AutoImportAction.Nothing, PythonAutoImport.Decide(false, new[] { Corpus("python-state.plain.real.json") }, Read).Action); Assert.Equal(0, reads);   // not even read
        Assert.Equal(AutoImportAction.Nothing, PythonAutoImport.Decide(true, Array.Empty<string>(), Read).Action);
    }

    [Fact]
    public void The_newest_copy_decides_a_protected_or_unreadable_one_is_offered_never_replaced_by_an_older_copy_and_an_empty_one_is_passed_over()
    {
        var junk = Path.Combine(Path.GetTempPath(), "kvn-junk-" + Guid.NewGuid().ToString("N")[..6]); File.WriteAllText(junk, "not a state file");
        try
        {
            // the newest copy cannot be read, the older one holds only settings: the person is asked (the unreadable one may hold their servers)
            var d = PythonAutoImport.Decide(true, new[] { junk, Corpus("python-state.plain.real.json") }, p => PythonImportSession.Read(p, "")); Assert.Equal(AutoImportAction.Offer, d.Action); Assert.Equal(junk, d.Path);
            // only a settings-only copy exists: its settings come over
            var s = PythonAutoImport.Decide(true, new[] { Corpus("python-state.plain.real.json") }, p => PythonImportSession.Read(p, "")); Assert.Equal(AutoImportAction.Import, s.Action); Assert.Empty(s.Read!.Plan!.Servers); Assert.Contains("только настройки", s.Why);
            var (root, state, _) = RealInstall();
            try
            {
                // an unreadable or protected NEWEST copy is not passed over for an older one that holds servers (the real run on win10 on 2026-12-02 did exactly that, and imported an old copy instead of asking)
                Assert.Equal(AutoImportAction.Offer, PythonAutoImport.Decide(true, new[] { junk, state }, p => PythonImportSession.Read(p, "")).Action);
                var protectedNewest = PythonAutoImport.Decide(true, new[] { Corpus("python-state.xfenc1.real.txt"), state }, p => PythonImportSession.Read(p, "")); Assert.Equal(AutoImportAction.Offer, protectedNewest.Action); Assert.True(protectedNewest.Read!.NeedsPassword);
                // an EMPTY newest copy (settings only) is passed over for an older one that holds servers; and a protected copy older than the one imported does not matter
                Assert.Equal(state, PythonAutoImport.Decide(true, new[] { Corpus("python-state.plain.real.json"), state }, p => PythonImportSession.Read(p, "")).Path);
                Assert.Equal(AutoImportAction.Import, PythonAutoImport.Decide(true, new[] { state, Corpus("python-state.xfenc1.real.txt") }, p => PythonImportSession.Read(p, "")).Action);
            }
            finally { Directory.Delete(root, true); }
        }
        finally { File.Delete(junk); }
    }
}
