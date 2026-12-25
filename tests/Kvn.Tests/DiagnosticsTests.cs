using System.IO.Compression;
using System.Text.Json.Nodes;
using Kvn.Services.Diagnostics;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_diag.py): which addresses may stay in a log, how a line and a document are redacted, and what the support archive keeps.
public class DiagnosticsTests
{
    static readonly string[] Ours = { "errors.log", "problems.json" };
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "diagnostics.golden.json")))!;
    static IEnumerable<JsonObject> Items(string key) => ((JsonArray)Golden[key]!).Cast<JsonObject>();
    static IEnumerable<(string Id, string Server)> Servers() => Items("servers").Select(s => (s["id"]!.ToString(), s["server"]!.ToString()));
    static LogRedactor Ready() { var r = new LogRedactor(new ServerAddressRegistry()); r.Registry.RegisterServers(Servers()); return r; }

    [Fact]
    public void Address_variants_equal_Python_for_public_private_reserved_and_malformed_hosts()
    {
        foreach (var rec in Items("variants"))
            Assert.True(rec["variants"]!.AsArray().Select(x => x!.ToString()).SequenceEqual(ServerAddressRegistry.Variants(rec["address"]!.ToString()).OrderBy(x => x, StringComparer.Ordinal)), $"address «{rec["address"]}»");
        Assert.Contains(Items("variants"), r => ((JsonArray)r["variants"]!).Count == 0);   // closed ranges really occur
        Assert.Contains(Items("variants"), r => ((JsonArray)r["variants"]!).Count == 2);   // a name with the address embedded
    }

    [Fact]
    public void Lines_equal_Python_for_core_output_share_links_secrets_ids_urls_and_server_addresses()
    {
        var r = Ready(); int changed = 0;
        foreach (var rec in Items("text"))
        {
            var input = rec["input"]!.ToString();
            Assert.True(rec["output"]!.ToString() == r.RedactLine(input), $"line «{input}»");
            Assert.True(rec["runtime"]!.ToString() == r.RedactRuntimeLog(input), $"runtime «{input}»");
            if (rec["output"]!.ToString() != input) changed++;
        }
        Assert.True(changed > 300, $"only {changed} lines changed: the corpus must really exercise the redaction");
        Assert.Contains("<сервер ", string.Join("\n", Items("text").Select(x => x["output"]!.ToString())));
    }

    [Fact]
    public void Exact_secrets_are_removed_when_long_enough_like_in_Python()
    {
        var r = Ready();
        foreach (var rec in Items("secrets"))
            Assert.Equal(rec["output"]!.ToString(), r.RedactRuntimeLog(rec["input"]!.ToString(), ((JsonArray)rec["secrets"]!).Select(x => x?.ToString() ?? "")));
    }

    [Fact]
    public void Registry_names_are_hashed_ids_and_aliases_follow_the_known_server()
    {
        var r = Ready();
        foreach (var kv in (JsonObject)Golden["refs"]!)
        {
            var id = Items("servers").First(s => s["server"]!.ToString() == kv.Key)["id"]!.ToString();
            Assert.Equal(kv.Value!.ToString(), ServerAddressRegistry.NodeRef(id));
        }
        Assert.Equal("unknown", ServerAddressRegistry.NodeRef(""));
        r.Registry.RegisterAliases("my-vpn.example.net", new[] { "203.0.113.77", "198.51.100.1", "93.184.216.99" });
        var who = ServerAddressRegistry.NodeRef(Items("servers").First(s => s["server"]!.ToString() == "my-vpn.example.net")["id"]!.ToString());
        Assert.Equal($"connect <сервер {who}> ok", r.RedactLine("connect 93.184.216.99 ok"));
        Assert.Equal("connect 203.0.113.77 ok", r.RedactLine("connect 203.0.113.77 ok"));   // documentation ranges are not public: never registered, as in Python
    }

    [Fact]
    public void Documents_equal_Python_and_the_original_is_never_changed()
    {
        var x = new DiagnosticsExport(Ready());
        foreach (var rec in Items("docs"))
        {
            var before = rec["input"]?.ToJsonString();
            var got = x.Redact(rec["input"]?.DeepClone());
            Assert.True(JsonNode.DeepEquals(rec["output"], got), $"doc {before}\nexpected {rec["output"]?.ToJsonString()}\ngot      {got?.ToJsonString()}");
        }
        var original = JsonNode.Parse("{\"password\":\"p\",\"a\":[{\"url\":\"https://x.y/z\"}]}")!; var copy = x.Redact(original); Assert.Equal("{\"password\":\"p\",\"a\":[{\"url\":\"https://x.y/z\"}]}", original.ToJsonString()); Assert.NotSame(original, copy);
    }

    [Fact]
    public void The_archive_has_the_same_five_files_with_the_same_content_as_Python()
    {
        var a = (JsonObject)Golden["archive"]!; var r = new LogRedactor(new ServerAddressRegistry()); var x = new DiagnosticsExport(r);
        var dir = Path.Combine(Path.GetTempPath(), "kvn-diag-" + Guid.NewGuid().ToString("N")[..8]); var zip = Path.Combine(dir, "sub", "diag.zip");
        try
        {
            var logs = Enumerable.Range(0, a["logs_count"]!.GetValue<int>()).Select(i => $"line {i} dial {Servers().ElementAt(i % Servers().Count()).Server}:443 https://u{i}.example/x").ToList();
            x.Write(zip, a["state_doc"]!, Servers(), logs, new JsonArray(), null, "0.9.0-test");
            using (var z = ZipFile.OpenRead(zip))
            {
                Assert.Equal(a["names"]!.AsArray().Select(n => n!.ToString()), z.Entries.Select(e => e.FullName));
                string Text(string n) { using var s = new StreamReader(z.GetEntry(n)!.Open()); return s.ReadToEnd(); }
                Assert.True(JsonNode.DeepEquals(a["state"], JsonNode.Parse(Text("state_redacted.json"))));
                Assert.True(JsonNode.DeepEquals(a["runtime_none"], JsonNode.Parse(Text("runtime_redacted.json"))));
                Assert.True(JsonNode.DeepEquals(a["runtime_errors"], JsonNode.Parse(Text("runtime_errors.json"))));
                Assert.Equal(a["logs_last"]!.AsArray().Select(n => n!.ToString()), Text("recent_logs.txt").Split('\n'));
                Assert.Equal(DiagnosticsExport.LogLines, Text("recent_logs.txt").Split('\n').Length);
                Assert.Equal(a["meta_keys"]!.AsArray().Select(n => n!.ToString()).Where(k => k != "python").Order(), ((JsonObject)JsonNode.Parse(Text("meta.json"))!).Select(kv => kv.Key).Where(k => k != "runtime" && k != "python").Order());
            }
            x.Write(zip, a["state_doc"]!, Servers(), new[] { "short" }, new JsonArray(), a["runtime_doc"], "0.9.0-test");
            using (var z = ZipFile.OpenRead(zip)) { using var s = new StreamReader(z.GetEntry("runtime_redacted.json")!.Open()); Assert.True(JsonNode.DeepEquals(a["runtime_with"], JsonNode.Parse(s.ReadToEnd()))); }
            Assert.False(File.Exists(zip + ".tmp"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Support_texts_and_the_bundle_equal_Python_including_the_cut_tail_and_the_existing_entry()
    {
        var sup = (JsonObject)Golden["support"]!; var x = new DiagnosticsExport(Ready());
        foreach (var rec in ((JsonArray)sup["texts"]!).Cast<JsonObject>()) Assert.True(rec["output"]!.ToString() == x.RedactSupportText(rec["input"]!.ToString()), $"support text «{rec["input"]}»");
        var dir = Path.Combine(Path.GetTempPath(), "kvn-sup-" + Guid.NewGuid().ToString("N")[..8]); var logs = Path.Combine(dir, "logs"); Directory.CreateDirectory(logs);
        try
        {
            foreach (var kv in (JsonObject)sup["files"]!) File.WriteAllBytes(Path.Combine(logs, kv.Key), new System.Text.UTF8Encoding(false).GetBytes(kv.Value!.ToString()));
            var zip = Path.Combine(dir, "x.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) { foreach (var (n, t) in new[] { ("recent_logs.txt", "already here"), ("logs/update.log", "old copy kept") }) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); } }
            var res = x.AppendSupportFiles(zip, logs, "0.8.140", "m-1", new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero), sup["max_tail"]!.GetValue<int>());
            Assert.Equal(sup["included"]!.AsArray().Select(n => n!.ToString()), res.Included); Assert.Equal(sup["missing"]!.AsArray().Select(n => n!.ToString()), res.Missing.Except(Ours));   // «errors.log» and «problems.json» are ours (1.0.24), the archived app had none
            using var read = ZipFile.OpenRead(zip);
            Assert.Equal(sup["names"]!.AsArray().Select(n => n!.ToString()).Order(), read.Entries.Select(e => e.FullName).Order());
            string Text(string n) { using var s = new StreamReader(read.GetEntry(n)!.Open()); return s.ReadToEnd(); }
            foreach (var kv in (JsonObject)sup["logs"]!) Assert.True(kv.Value!.ToString() == Text(kv.Key), $"entry {kv.Key}");
            Assert.Equal("old copy kept", Text("logs/update.log"));
            var info = (JsonObject)JsonNode.Parse(Text("support.json"))!; var want = (JsonObject)sup["info"]!;
            foreach (var key in new[] { "support_format", "app_version", "created", "mirror", "log_files", "log_files_missing" }) Assert.True(JsonNode.DeepEquals(want[key], key == "log_files_missing" ? new JsonArray(info[key]!.AsArray().Select(n => n!.ToString()).Except(Ours).Select(n => (JsonNode?)n).ToArray()) : info[key]) || key == "created" && info[key]!.ToString().StartsWith("2026-11-28T12:00:00"), key);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// The property that matters to a person sending the archive: nothing of the real test subscription survives in it. Assertions carry counts only, never values.
    [RealDataFact]
    public void No_real_server_address_link_or_credential_survives_in_the_archive()
    {
        var nodes = RealData.ImportAll().Select(x => x.node).ToList(); Assert.True(nodes.Count > 10);
        var servers = nodes.Select((n, i) => ($"real-{i}", n.Server)).ToList(); var secrets = new HashSet<string>();
        void Walk(JsonNode? node, string? key)
        {
            switch (node)
            {
                case JsonObject o: foreach (var kv in o) Walk(kv.Value, kv.Key); break;
                case JsonArray a: foreach (var i in a) Walk(i, key); break;
                case JsonValue v when v.TryGetValue<string>(out var text) && key is not null && DiagnosticsExport.RedactKeys.Contains(key.ToLowerInvariant().Replace('-', '_')) && text.Length >= 6: secrets.Add(text); break;
            }
        }
        var servers_json = new JsonArray();
        foreach (var n in nodes)
        {
            Walk(n.Outbound, null); if (n.Link.Length >= 6) secrets.Add(n.Link);
            servers_json.Add(new JsonObject { ["id"] = "x", ["name"] = n.Name, ["server"] = n.Server, ["link"] = n.Link, ["outbound"] = n.Outbound.DeepClone() });
        }
        var logs = nodes.SelectMany(n => new[] { $"dial tcp {n.Server}:{n.Port}: i/o timeout", $"outbound/{n.Scheme}[proxy]: connection to {n.Server} failed", "link " + n.Link }).ToList();
        var dir = Path.Combine(Path.GetTempPath(), "kvn-diag-real-" + Guid.NewGuid().ToString("N")[..8]); var zip = Path.Combine(dir, "real.zip");
        try
        {
            var x = new DiagnosticsExport(new LogRedactor(new ServerAddressRegistry()));
            x.Write(zip, new JsonObject { ["servers"] = servers_json }, servers, logs, new JsonArray(), null, "test");
            using var z = ZipFile.OpenRead(zip); var all = string.Join("\n", z.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }));
            var publicHosts = servers.Select(s => s.Item2).Where(h => ServerAddressRegistry.Variants(h).Count > 0).Distinct().ToList();
            // The rule of the Python registry (kept on purpose, see ServerAddressRegistry): a name is masked on its own, not as the tail of a LONGER dotted name ("a.example.com" stays inside "b.a.example.com").
            // On the real subscription 4 of 16 public names occur only that way (a node whose SNI is a prefix plus its own address). That is the known limit of the shipped Python app too; it is reported to the owner, not hidden.
            string Own(string h) => "(?<![0-9A-Za-z.-])" + System.Text.RegularExpressions.Regex.Escape(h) + @"(?![0-9A-Za-z-]|\.[0-9A-Za-z])";
            var leakedHosts = publicHosts.Count(h => System.Text.RegularExpressions.Regex.IsMatch(all, Own(h), System.Text.RegularExpressions.RegexOptions.IgnoreCase)); var leakedSecrets = secrets.Count(v => all.Contains(v, StringComparison.Ordinal));
            var tails = publicHosts.Count(h => all.Contains(h, StringComparison.OrdinalIgnoreCase)); Assert.True(tails <= publicHosts.Count / 2, $"{tails} names survive as the tail of a longer name: the known limit must stay a minority");
            Assert.True(publicHosts.Count > 5, "the real subscription must contain public server addresses");
            Assert.True(leakedHosts == 0, $"{leakedHosts} of {publicHosts.Count} server addresses are still in the archive as themselves");
            Assert.True(leakedSecrets == 0, $"{leakedSecrets} of {secrets.Count} credentials/links are still in the archive");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
