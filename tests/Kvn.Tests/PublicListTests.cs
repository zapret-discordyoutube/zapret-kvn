using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Whole public lists of servers («подписка кое откуда», the complaint of 2026-12-26) in the pool beside ONE good server: whatever is in the list, both real cores must take the file, or the good server does not connect.
/// KVN_PUBLIC_LISTS = a folder with such lists (text or base64), KVN_XRAY_EXE and KVN_SINGBOX_EXE = the real cores, KVN_RULE_SETS = the folder with the rule sets of the template. The lists are other people's servers: they are only parsed, never contacted, and never committed.
public class PublicListTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static readonly string Dir = Environment.GetEnvironmentVariable("KVN_PUBLIC_LISTS") ?? "", Xray = Environment.GetEnvironmentVariable("KVN_XRAY_EXE") ?? "", Singbox = Environment.GetEnvironmentVariable("KVN_SINGBOX_EXE") ?? "";

    static (int Code, List<string> Lines) Ask(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!; var errors = p.StandardError.ReadToEndAsync(); var text = p.StandardOutput.ReadToEnd() + "\n" + errors.GetAwaiter().GetResult(); p.WaitForExit(); return (p.ExitCode, text.Split('\n').Where(l => l.Trim().Length > 0).ToList());
    }

    [Fact]
    public void A_whole_public_list_never_keeps_one_good_server_from_starting()
    {
        if (Dir.Length == 0 || !File.Exists(Xray) || !File.Exists(Singbox)) return;
        var work = Path.Combine(Path.GetTempPath(), "kvn-lists-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work); if (Environment.GetEnvironmentVariable("KVN_RULE_SETS") is { Length: > 0 } sets) { Directory.CreateDirectory(Path.Combine(work, "rule-set")); foreach (var f in Directory.GetFiles(sets, "*.srs")) File.Copy(f, Path.Combine(work, "rule-set", Path.GetFileName(f))); } var report = new StringBuilder(); var failures = new List<string>();
        try
        {
            var doc = SingboxContracts.Parse("default.json", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "template.json"))); var bundle = new CoreBundle(work); int n = 0;
            foreach (var file in Directory.GetFiles(Dir, "*.txt").OrderBy(f => f))
            {
                List<ImportedNode> nodes; try { nodes = SubscriptionPayload.Parse(File.ReadAllBytes(file)).Item1.ToList(); } catch (Exception e) { report.AppendLine($"{Path.GetFileName(file)}: not a list ({e.GetType().Name}: {e.Message})"); continue; }
                foreach (var (label, link) in new[] { ("xray", $"vless://{Guid.NewGuid()}@127.0.0.1:18400?type=tcp&security=none&encryption=none#good"), ("sing-box", "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:pass")) + "@127.0.0.1:18401#good") })
                {
                    var good = PlanNode.From(LinkParser.ParseSingle(link), "good"); var pool = nodes.Select(x => PlanNode.From(x, "n" + n++)).Prepend(good).ToList(); var name = $"{Path.GetFileName(file)} {label}: rows {nodes.Count}";
                    JsonObject plan; try { plan = RuntimePlanner.PlanProxy(doc, good, new SystemPlanEnvironment(bundle, work), "default.json", pool); } catch (Exception e) { failures.Add($"{name}: no plan: {e.GetType().Name}: {e.Message}"); continue; }
                    if (label == "xray")
                    {
                        // nothing is refused in vain: what `XrayRow` leaves out the core refuses too
                        var barred = pool.Where(p => p.Core == Kvn.Domain.ProtocolCore.Xray && Kvn.Domain.XrayRow.Problem(p.Outbound).Length > 0).ToList(); foreach (var g in barred.GroupBy(p => Kvn.Domain.XrayRow.Problem(p.Outbound))) report.AppendLine($"    left out {g.Count()} x {g.Key}");
                        foreach (var p in barred.Take(120)) { var path = Path.Combine(work, "one.json"); File.WriteAllText(path, new JsonObject { ["outbounds"] = new JsonArray(XrayOutbound.ForCore(p.Outbound)) }.ToJsonString()); if (Ask(Xray, "run", "-test", "-c", path).Code == 0) failures.Add($"{name}: left out in vain: {Kvn.Domain.XrayRow.Problem(p.Outbound)}"); }
                        var config = (JsonObject)plan["xray_sidecar"]!["config"]!; int inPool = XrayControl.PoolSize(config), starts = 0; bool alone = false, up = false; var said = new List<string>(); var selected = plan["selected_outbound_tag"]!.ToString();
                        while (starts < 8)
                        {
                            var path = Path.Combine(work, "xray.json"); File.WriteAllText(path, config.ToJsonString()); var (code, lines) = Ask(Xray, "run", "-test", "-c", path); starts++; if (code == 0) { up = true; break; }
                            said.Add(XrayControl.RefusalReason(lines)); if (XrayControl.AfterRefusal(config, XrayControl.FailedOutboundTag(lines), selected, starts - 1) is not { } next) break; (config, alone) = next;
                        }
                        if (Environment.GetEnvironmentVariable("KVN_PUBLIC_SURVEY") == "1" && said.Count > 0)
                        {   // every reason of the whole list, not only the first ones: what is worth refusing before the start
                            var all = (JsonObject)plan["xray_sidecar"]!["config"]!; var reasons = new Dictionary<string, int>();
                            for (int k = 0; k < 400; k++) { var path = Path.Combine(work, "xray.json"); File.WriteAllText(path, all.ToJsonString()); var (code, lines) = Ask(Xray, "run", "-test", "-c", path); if (code == 0) break; var why = System.Text.RegularExpressions.Regex.Replace(lines.Last(l => l.Contains("failed to")), "tag \\S+", "tag"); why = why[(why.IndexOf("tag", StringComparison.Ordinal) + 4)..]; reasons[why] = reasons.GetValueOrDefault(why) + 1; if (!XrayControl.Prune(all, XrayControl.FailedOutboundTag(lines))) break; }
                            foreach (var r in reasons.OrderByDescending(r => r.Value)) report.AppendLine($"    {r.Value} x {r.Key}");
                        }
                        report.AppendLine($"{name}, in the pool {inPool}, starts {starts}, alone {alone}, refusals: {string.Join(" | ", said)}"); if (!up) failures.Add(name + ": Xray never started");
                    }
                    var sing = (JsonObject)plan["singbox_config"]!; if (plan["provider_payload"] is JsonObject payload && (sing["providers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => p["tag"]?.ToString() == "__app_nodes")?["path"]?.ToString() is { } at) { Directory.CreateDirectory(Path.GetDirectoryName(at)!); File.WriteAllText(at, payload.ToJsonString()); }
                    var sp = Path.Combine(work, "singbox.json"); File.WriteAllText(sp, sing.ToJsonString()); var (rc, words) = Ask(Singbox, "check", "-D", work, "-c", sp); report.AppendLine($"{name}, sing-box check {rc}: {(rc == 0 ? "" : words.LastOrDefault())}"); if (rc != 0) failures.Add($"{name}: sing-box refuses: {words.LastOrDefault()}");
                }
            }
            output.WriteLine(report.ToString()); File.WriteAllText(Path.Combine(Path.GetTempPath(), "kvn-public-lists.txt"), report.ToString()); Assert.True(failures.Count == 0, string.Join("\n", failures));
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }
}
