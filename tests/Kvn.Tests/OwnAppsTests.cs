using System.Diagnostics;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Services;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// The person's own programs on the page «Сервисы»: written into the shipped config as the built-in services are, and carried by a server of their own in the real core.
[Collection("RealCores")]
public class OwnAppsTests
{
    static JsonObject Shipped() => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "default.json")))!;
    static readonly OwnApp Firefox = new(OwnApps.IdOf("firefox.exe"), "Firefox", "firefox.exe");

    [Fact]
    public void A_program_is_written_and_read_back_after_the_services_and_before_the_main_server_and_removing_it_leaves_no_trace()
    {
        var catalog = OwnApps.Catalog(new[] { Firefox }); var config = Shipped(); var before = SlotConfig.Apply(config, new Dictionary<string, ServiceMode> { ["youtube"] = ServiceMode.Own }, catalog);
        var written = SlotConfig.Apply(before, new Dictionary<string, ServiceMode> { ["youtube"] = ServiceMode.Own, [Firefox.Id] = ServiceMode.Own }, catalog); Assert.Equal(ServiceMode.Own, SlotConfig.Modes(written, catalog)[Firefox.Id]);
        var rules = ((JsonArray)written["route"]!["rules"]!).OfType<JsonObject>().ToList(); int At(string outbound) => rules.FindIndex(r => r["outbound"]?.ToString() == outbound);
        Assert.Equal("firefox.exe", rules[At("zapret-slot-" + Firefox.Id)]["process_name"]![0]!.ToString()); Assert.True(At("zapret-slot-youtube") < At("zapret-slot-" + Firefox.Id), "a site with a service of its own keeps it"); Assert.True(At("zapret-slot-" + Firefox.Id) < At("proxy"));
        foreach (var mode in new[] { ServiceMode.Main, ServiceMode.Direct }) Assert.Equal(mode, SlotConfig.Modes(SlotConfig.Apply(written, new Dictionary<string, ServiceMode> { [Firefox.Id] = mode }, catalog), catalog)[Firefox.Id]);
        Assert.True(JsonNode.DeepEquals(before, SlotConfig.Apply(written, new Dictionary<string, ServiceMode> { ["youtube"] = ServiceMode.Own }, catalog)), "removed without a trace");
    }

    [Fact]
    public void The_id_of_a_program_is_steady_and_service_programs_twins_and_ready_ones_are_refused()
    {
        Assert.Equal(OwnApps.IdOf("Firefox.exe"), OwnApps.IdOf("firefox.exe")); Assert.NotEqual(OwnApps.IdOf("Игра.exe"), OwnApps.IdOf("Клиент.exe")); Assert.StartsWith("own-firefox-", Firefox.Id);
        Assert.Equal("", OwnApps.Obstacle("firefox.exe", Array.Empty<OwnApp>())); foreach (var exe in new[] { "firefox.exe", "sing-box.exe", "ZapretKVN.exe", "Telegram.exe", "notes.txt" }) Assert.NotEqual("", OwnApps.Obstacle(exe, new[] { Firefox }));
    }

    /// The list of torrent programs is the one of the shipped template: a program added there is refused here too.
    [Fact]
    public void A_torrent_program_gets_no_server_of_its_own()
    {
        var torrents = ((JsonArray)Shipped()["route"]!["rules"]!).OfType<JsonObject>().Single(r => r["process_name"] is JsonArray names && names.Any(n => n!.ToString() == "qbittorrent.exe")); Assert.Equal("direct", torrents["outbound"]!.ToString());
        foreach (var exe in ((JsonArray)torrents["process_name"]!).Select(n => n!.ToString())) Assert.Contains("мимо VPN", OwnApps.Obstacle(exe, Array.Empty<OwnApp>()));
    }

    /// Two copies of curl under two names, one of them added on the page: the logs of the two real servers say which way each went.
    [RealCoreFact]
    public async Task A_program_of_the_person_goes_through_its_own_server_and_the_others_through_the_main_one()
    {
        var curl = Path.Combine(Environment.SystemDirectory, "curl.exe"); if (!File.Exists(curl)) return;
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var dir = Path.Combine(Path.GetTempPath(), "kvn-own-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var paths = new AppPaths(dir, Path.Combine(dir, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); Directory.CreateDirectory(paths.DataDirectory);
        var app = new OwnApp(OwnApps.IdOf("KvnOwnProgram.exe"), "Своя программа", "KvnOwnProgram.exe"); var own = Path.Combine(dir, app.Exe); File.Copy(curl, own); var catalog = OwnApps.Catalog(new[] { app });
        File.WriteAllText(paths.TemplateFile, SlotConfig.Apply((JsonObject)JsonNode.Parse(RealData.Text("template.json"))!, new Dictionary<string, ServiceMode> { [app.Id] = ServiceMode.Own }, catalog).ToJsonString());
        int[] ports = { 18421, 18422 }; var uuid = ports.Select(_ => Guid.NewGuid().ToString()).ToArray(); var logs = ports.Select((p, i) => Path.Combine(paths.DataDirectory, $"access{i}.log")).ToArray(); var servers = ports.Select((p, i) => XrayPoolTests.StartServer(bundle, paths.DataDirectory, p, uuid[i], logs[i])).ToArray();
        static string Read(string path) { try { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(s); return r.ReadToEnd(); } catch (IOException) { return ""; } }
        try
        {
            await Task.Delay(1500); var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var s = ports.Select((p, i) => lib.AddLink($"vless://{uuid[i]}@127.0.0.1:{p}?type=tcp&security=none&encryption=none#own-{i}")).ToArray();
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers, SlotCandidates = () => lib.State.Servers.Select(x => new SlotCandidate(x)).ToList(), SlotPins = () => new Dictionary<string, string> { [app.Id] = s[1].Id } };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180)); await svc.ConnectAsync(s[0], TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            async Task Open(string program, string url) { using var p = Process.Start(new ProcessStartInfo(program, $"-s -o NUL -m 25 -x http://127.0.0.1:{svc.UserHttpPort} {url}") { UseShellExecute = false, CreateNoWindow = true })!; await p.WaitForExitAsync(cts.Token); Assert.Equal(0, p.ExitCode); }
            await Open(own, "http://example.com/"); await Open(curl, "http://example.org/"); await Task.Delay(1000);
            Assert.Contains("example.com", Read(logs[1])); Assert.DoesNotContain("example.com", Read(logs[0])); Assert.Contains("example.org", Read(logs[0])); Assert.DoesNotContain("example.org", Read(logs[1]));
        }
        finally { foreach (var p in servers) { try { p.Kill(true); } catch (InvalidOperationException) { } p.Dispose(); } }
    }
}
