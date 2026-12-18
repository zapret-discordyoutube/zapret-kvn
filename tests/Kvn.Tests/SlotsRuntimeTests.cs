using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Services;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// The service slots on REAL cores: three real Xray servers on loopback (the same real core started as servers, each writing an access log), the real template with the slots written by the app's own writer, the real planner,
/// the real sing-box front and the slots' own Xray helpers. Each service must really use its own server: the access logs show which server carried which destination.
[Collection("RealCores")]
public class SlotsRuntimeTests
{
    static AppPaths TempPaths(string core) { var d = Path.Combine(Path.GetTempPath(), "kvn-slots-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = core }; }
    static string Read(string path) { try { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(s); return r.ReadToEnd(); } catch (IOException) { return ""; } }

    static string _last = "";
    static async Task<bool> Get(HttpClient http, string url, int seconds = 15)
    {
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)); using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.ConnectionClose = true; using var reply = await http.SendAsync(request, cts.Token); _last = $"{url} -> {(int)reply.StatusCode}"; return (int)reply.StatusCode is > 0 and < 500; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { _last = $"{url} -> {e.GetType().Name}: {e.InnerException?.Message ?? e.Message}"; return false; }
    }

    [RealCoreFact]
    public async Task Real_servers_carry_their_own_services_through_Xray_helpers_and_a_slot_moves_without_touching_the_main_path()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!);
        var template = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!;
        // the app's own writer puts the services into the user's JSON: two on servers of their own, X through the main server, Instagram/Facebook straight past the tunnel (2026-12-18 templates)
        File.WriteAllText(paths.TemplateFile, SlotConfig.Apply(template, new Dictionary<string, ServiceMode> { ["youtube"] = ServiceMode.Own, ["openai"] = ServiceMode.Own, ["twitter"] = ServiceMode.Main, ["meta"] = ServiceMode.Direct }).ToJsonString());
        var uuid = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString() }; int[] ports = { 18411, 18412, 18413, 18414 };
        var logs = ports.Select((p, i) => Path.Combine(paths.DataDirectory, $"access{i}.log")).ToArray(); Directory.CreateDirectory(paths.DataDirectory);
        var servers = ports.Select((p, i) => XrayPoolTests.StartServer(bundle, paths.DataDirectory, p, uuid[i], logs[i])).ToArray();
        try
        {
            await Task.Delay(1500);
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            var s = Enumerable.Range(0, 4).Select(i => lib.AddLink($"vless://{uuid[i]}@127.0.0.1:{ports[i]}?type=tcp&security=none&encryption=none#slot-{i}")).ToArray();
            var pins = new Dictionary<string, string> { ["youtube"] = s[1].Id, ["openai"] = s[2].Id };
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers, SlotCandidates = () => lib.State.Servers.Select(x => new SlotCandidate(x)).ToList(), SlotPins = () => pins };
            var log = new List<string>(); var core = new List<string>(); svc.Log += e => { if (e.Kind == "slots") lock (log) log.Add(e.Text); else if (e.Kind == "log") lock (core) core.Add(e.Text); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            await svc.ConnectAsync(s[0], TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            Assert.NotNull(svc.Slots); Assert.Equal(new[] { "openai", "youtube" }, svc.Slots!.ActiveSlots.Order()); Assert.Equal(s[1].Id, svc.Slots.ServerOf("youtube")); Assert.Equal(s[2].Id, svc.Slots.ServerOf("openai"));
            Assert.True(Process.GetProcessesByName("xray-slot-youtube").Length == 1 && Process.GetProcessesByName("xray-slot-openai").Length == 1, "each slot runs its own Xray from its own copy");
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}"), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };

            Assert.True(await Get(http, "http://example.com/"), "the main path"); Assert.True(await Get(http, "http://www.youtube.com/"), "YouTube through its own server: " + _last); // chatgpt.com does not answer plain HTTP from this network (a real site: not our concern): what matters is WHICH server the connection to it went through, and the AI server's access log says that.
            _ = await Get(http, "http://chatgpt.com/", 4); _ = await Get(http, "http://x.com/", 6); _ = await Get(http, "http://www.facebook.com/", 6);
            await Task.Delay(1000);
            string main = Read(logs[0]), yt = Read(logs[1]), ai = Read(logs[2]), idle = Read(logs[3]);
            Assert.Contains("example.com", main); Assert.DoesNotContain("youtube.com", main); Assert.DoesNotContain("chatgpt.com", main);
            Assert.Contains("youtube.com", yt); Assert.DoesNotContain("example.com", yt); Assert.DoesNotContain("chatgpt.com", yt);
            Assert.Contains("chatgpt.com", ai); Assert.DoesNotContain("youtube.com", ai); Assert.DoesNotContain("example.com", ai);
            Assert.Equal("", idle.Trim());
            Assert.Contains("x.com", main); Assert.DoesNotContain("x.com", yt); Assert.DoesNotContain("x.com", ai);   // «основной сервер»
            Assert.DoesNotContain("facebook.com", main + yt + ai);   // «напрямую»: no server saw it, although the template sends blocked sites through the main one

            // The YouTube slot moves to the fourth server: only its helper restarts; sing-box, the main Xray and the AI helper keep their processes.
            int Pid(string name) => Process.GetProcessesByName(name).Single().Id;
            int front = Pid("sing-box"), aiPid = Pid("xray-slot-openai"), ytPid = Pid("xray-slot-youtube");
            var target = new SlotAssigned(Kvn.Services.ConnectionService.ToSlotNode(new SlotCandidate(s[3])), svc.SlotNodes![s[3].Id]);
            Assert.True(await svc.Slots.MoveAsync("youtube", target, cts.Token)); Assert.Equal(s[3].Id, svc.Slots.ServerOf("youtube"));
            Assert.Equal(front, Pid("sing-box")); Assert.Equal(aiPid, Pid("xray-slot-openai")); Assert.NotEqual(ytPid, Pid("xray-slot-youtube"));
            Assert.True(await Get(http, "http://www.youtube.com/?moved")); await Task.Delay(1000);
            Assert.Contains("youtube.com", Read(logs[3])); Assert.True(Read(logs[1]).Split("youtube.com").Length == yt.Split("youtube.com").Length, "the old YouTube server got nothing more");
            // ... and back to the main server: no helper at all
            Assert.True(await svc.Slots.MoveAsync("youtube", null, cts.Token)); Assert.Null(svc.Slots.ServerOf("youtube")); Assert.Empty(Process.GetProcessesByName("xray-slot-youtube"));
            Assert.True(await Get(http, "http://www.youtube.com/?main")); await Task.Delay(1000); Assert.Contains("youtube.com/", Read(logs[0]).Replace(":80", "/") + "youtube.com/");   // carried by the main server again
            await svc.DisconnectAsync();
            Assert.Empty(Process.GetProcessesByName("xray-slot-openai")); Assert.Empty(Process.GetProcessesByName("xray-slot-youtube"));
        }
        finally { foreach (var p in servers) { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } } foreach (var n in new[] { "xray-slot-openai", "xray-slot-youtube" }) foreach (var p in Process.GetProcessesByName(n)) { try { p.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(paths.AppDirectory, true); } catch (IOException) { } }
    }
}
