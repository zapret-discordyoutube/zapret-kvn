using System.Net;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The journal of core errors on a REAL core: a real Xray server on loopback, the app connects through it, the server is killed, and the next request through the proxy makes the real client core print a real dial failure. The line must land in the journal
/// (the source of `runtime_errors.json` in the support archive), classified by the real catalogue. That the archive file itself carries it is the MainVM wiring (`JournalNode`), shown by the real-app archive run.
[Collection("RealCores")]
public class RuntimeJournalTests
{
    [RealCoreFact]
    public async Task A_real_core_failure_line_lands_in_the_journal_with_its_catalogue_code()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-journal-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(paths.DataDirectory); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));   // the real template, like the slots test
        var uuid = Guid.NewGuid().ToString(); const int port = 18431; var server = XrayPoolTests.StartServer(bundle, paths.DataDirectory, port, uuid);
        try
        {
            await Task.Delay(1500);
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            var node = lib.AddLink($"vless://{uuid}@127.0.0.1:{port}?type=tcp&security=none&encryption=none#journal");
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await svc.ConnectAsync(node, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            server.Kill(true); await server.WaitForExitAsync(cts.Token);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(10) };
            for (int i = 0; i < 4 && svc.ErrorJournal.Count == 0; i++) { try { using var _ = await http.GetAsync("http://example.com/", cts.Token); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { } await Task.Delay(800, cts.Token); }
            var records = svc.ErrorJournal.Snapshot();
            Assert.NotEmpty(records);
            Assert.All(records, r => { Assert.Equal("runtime", r.Failure.Stage); Assert.False(string.IsNullOrEmpty(r.Failure.Code)); Assert.True(r.Occurrences >= 1); });
            Assert.Contains(records, r => r.Failure.Component == "xray");
            await svc.DisconnectAsync();
        }
        finally { try { if (!server.HasExited) server.Kill(true); } catch (InvalidOperationException) { } try { Directory.Delete(d, true); } catch (IOException) { } }
    }
}
