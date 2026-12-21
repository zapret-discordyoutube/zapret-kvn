using System.Diagnostics;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;

namespace Kvn.Tests;

/// The package carries no `geosite.dat` and `geoip.dat` of Xray (111 MB, owner 2026-12-21 «размер пакета жирный»): the app writes every Xray config itself and routes in it by inbound tag only.
/// REAL data: the plans of every real server of the recorded subscription, read by the real Xray in a folder that holds nothing but xray.exe.
[Collection("RealCores")]
public class XrayGeodataTests
{
    static IEnumerable<string> Strings(JsonNode? n) => n switch
    {
        JsonObject o => o.SelectMany(kv => Strings(kv.Value)), JsonArray a => a.SelectMany(Strings), JsonValue v when v.TryGetValue<string>(out var s) => new[] { s }, _ => Array.Empty<string>(),
    };

    [RealCoreFact]
    public async Task Xray_reads_the_config_of_every_real_server_without_the_geodata_files()
    {
        var work = Path.Combine(Path.GetTempPath(), "kvn-geodata-" + Guid.NewGuid().ToString("N")[..8]); var alone = Path.Combine(work, "core"); Directory.CreateDirectory(alone);
        try
        {
            var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var exe = Path.Combine(alone, "xray.exe"); File.Copy(bundle.Xray, exe);
            var nodes = RealData.ImportAll().Select((x, i) => PlanNode.From(x.node, $"real-{i}")).Where(n => n.Core == ProtocolCore.Xray).ToList(); Assert.True(nodes.Count > 50, $"only {nodes.Count} real Xray servers");
            var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); int checkedConfigs = 0;
            foreach (var tun in new[] { false, true })
            {
                var env = new SystemPlanEnvironment(bundle, Path.Combine(work, "run"));
                var plan = tun ? RuntimePlanner.PlanTun(doc, nodes[0], env, "default.json", nodes) : RuntimePlanner.PlanProxy(doc, nodes[0], env, "default.json", nodes);
                var config = plan["xray_sidecar"]!["config"]!.AsObject(); Assert.True(((JsonArray)config["outbounds"]!).Count >= nodes.Count);
                Assert.DoesNotContain(Strings(config), s => s.StartsWith("geosite:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("geoip:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("ext-", StringComparison.OrdinalIgnoreCase));
                var file = Path.Combine(work, $"xray-{tun}.json"); File.WriteAllText(file, config.ToJsonString());
                var start = new ProcessStartInfo(exe) { WorkingDirectory = alone, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "run", "-test", "-c", file }) start.ArgumentList.Add(a);
                start.Environment["XRAY_LOCATION_ASSET"] = alone;
                using var p = Process.Start(start)!; var err = p.StandardError.ReadToEndAsync(); var text = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync();
                Assert.True(p.ExitCode == 0, $"tun={tun}: xray refused the config without the geodata: " + (text + await err).Split('\n').LastOrDefault(l => l.Trim().Length > 0)); checkedConfigs++;
            }
            Assert.Equal(2, checkedConfigs);
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
