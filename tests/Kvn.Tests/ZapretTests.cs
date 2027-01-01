using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Zapret;
using Xunit;
namespace Kvn.Tests;

/// The Zapret engine against what the Python engine makes of the SHIPPED presets, strategy catalogs and servers (tools/golden_zapret.py records its answers).
/// The data is the real product data (zapret/ of the Python app: 33 presets, 466 + 73 strategies, 74 blobs), not invented. Parity of the command lines;
/// that winws2 then bypasses a censor can only be seen on a network that has one.
public sealed class ZapretFactAttribute : FactAttribute
{
    public static string Dir => Environment.GetEnvironmentVariable("KVN_ZAPRET_DIR") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-zapret-src\zapret";
    public ZapretFactAttribute() { if (!Directory.Exists(Path.Combine(Dir, "presets"))) Skip = "no zapret bundle here (KVN_ZAPRET_DIR)"; }
}

public class ZapretTests
{
    static JsonObject Golden => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "zapret.golden.json")))!.AsObject();
    static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant()[..16];
    static string HashLines(IEnumerable<string> lines) => Sha(string.Join("\n", lines));
    static string HashStrategy(Strategy s) => Sha(string.Join("\x1e", new[] { s.Name, s.Description, s.Author, s.Label, string.Join("\x1f", s.Args), string.Join("\x1f", s.BlobDependencies) }));

    [Fact]
    public void Every_corpus_server_has_the_same_wire_endpoint_as_in_python()
    {
        var problems = new List<string>(); int n = 0;
        foreach (var rec in Golden["endpoints"]!.AsArray())
        {
            n++; var input = rec!["input"]!.ToString(); var node = PlanNode.From(LinkParser.ParseSingle(input), "n"); var ep = Endpoints.ForNode(node); var exp = rec["endpoint"];
            if (exp is null) { if (ep is not null) problems.Add($"#{n} {node.Scheme}: python has no endpoint, c# has {ep.Kind}"); continue; }
            if (ep is null) { problems.Add($"#{n} {node.Scheme}: python has an endpoint, c# has none"); continue; }
            if (ep.Kind != exp["kind"]!.ToString()) problems.Add($"#{n} {node.Scheme}: kind {exp["kind"]} vs {ep.Kind}");
            if (!ep.Hosts.SequenceEqual(exp["hosts"]!.AsArray().Select(x => x!.ToString()))) problems.Add($"#{n} {node.Scheme}: hosts"); if (!ep.Ports.SequenceEqual(exp["ports"]!.AsArray().Select(x => x!.ToString()))) problems.Add($"#{n} {node.Scheme}: ports {string.Join(",", exp["ports"]!.AsArray())} vs {string.Join(",", ep.Ports)}");
        }
        Assert.True(n > 100, "corpus missing"); Assert.True(problems.Count == 0, $"{problems.Count} of {n} endpoints differ:\n" + string.Join("\n", problems.Take(20)));
    }

    [ZapretFact]
    public void The_strategy_catalogs_and_the_presets_read_exactly_as_in_python()
    {
        var problems = new List<string>(); var g = Golden;
        foreach (var (transport, t) in new[] { ("tcp", Transport.Tcp), ("udp", Transport.Udp) })
        {
            var mine = Strategies.LoadCatalog(ZapretFactAttribute.Dir, t); var exp = g["catalogs"]![transport]!.AsObject();
            if (mine.Count != exp.Count) problems.Add($"{transport}: {exp.Count} strategies in python, {mine.Count} in c#");
            foreach (var (id, hash) in exp) { if (!mine.TryGetValue(id, out var s)) problems.Add($"{transport}/{id}: missing in c#"); else if (HashStrategy(s) != hash!.ToString()) problems.Add($"{transport}/{id}: differs"); }
        }
        var presets = new Presets(ZapretFactAttribute.Dir); var names = presets.List();
        Assert.Equal(g["presets"]!.AsObject().Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal), names);
        foreach (var (name, exp) in g["presets"]!.AsObject())
        {
            var args = presets.Arguments(name); var e = exp!.AsObject();
            if (HashLines(args) != e["args_hash"]!.ToString()) problems.Add($"preset {name}: arguments"); if (args.Count != e["arg_count"]!.GetValue<int>()) problems.Add($"preset {name}: count");
            var (dropped, notes) = Command.DropMissingLists(args, n => File.Exists(Path.Combine(ZapretFactAttribute.Dir, n)));
            if (HashLines(dropped) != e["dropped_hash"]!.ToString()) problems.Add($"preset {name}: after dropping missing lists"); if (!notes.SequenceEqual(e["notes"]!.AsArray().Select(x => x!.ToString()))) problems.Add($"preset {name}: notes");
            var s = Presets.Summarize(args); var es = e["summary"]!.AsObject();
            if (s.Profiles != es["profiles"]!.GetValue<int>() || s.TcpPorts != es["tcp"]!.ToString() || s.UdpPorts != es["udp"]!.ToString() || s.CatchAll != es["catch_all"]!.GetValue<bool>() || !s.TargetList.SequenceEqual(es["targets"]!.AsArray().Select(x => x!.ToString())) || s.Short() != es["short"]!.ToString()) problems.Add($"preset {name}: summary");
            if (presets.ListInfos().First(i => i.Name == name).Description != e["description"]!.ToString()) problems.Add($"preset {name}: description");
        }
        foreach (var c in g["custom"]!.AsArray())
        {
            var text = c!["text"]!.ToString(); string? error = null; IReadOnlyList<string>? args = null; try { args = Strategies.ValidateCustom(text); } catch (ArgumentException e) { error = e.Message; }
            if (c["error"] is { } ee) { if (error != ee.ToString()) problems.Add($"custom '{text[..Math.Min(20, text.Length)]}': error {error}"); } else if (args is null || !args.SequenceEqual(c["args"]!.AsArray().Select(x => x!.ToString()))) problems.Add($"custom '{text[..Math.Min(20, text.Length)]}': args");
        }
        Assert.Empty(Blobs.MissingBlobFiles(ZapretFactAttribute.Dir));
        Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(25)));
    }

    [ZapretFact]
    public void The_winws2_command_line_is_the_same_as_in_python_for_every_preset_and_server_rule()
    {
        var dir = ZapretFactAttribute.Dir; var presets = new Presets(dir); var tcp = Strategies.LoadCatalog(dir, Transport.Tcp); var udp = Strategies.LoadCatalog(dir, Transport.Udp);
        ServerRule Rule(string kind, Strategy s, params string[] ips)
        {
            var ports = kind switch { "tcp" => new[] { "443" }, "quic" => new[] { "443", "5000-6000" }, _ => new[] { "51820" } };
            return new ServerRule(new ResolvedEndpoint(new ServerEndpoint(kind, new[] { "vpn.example.com" }, ports), ips), s);
        }
        var problems = new List<string>(); int checkedSets = 0; var tcpIds = tcp.Keys.Take(10).Append("alt9").ToList(); var udpIds = udp.Keys.Take(6).Append("general_bf_32").ToList();
        foreach (var (name, exp) in Golden["commands"]!.AsObject())
        {
            var (baseArgs, _) = Command.DropMissingLists(presets.Arguments(name), n => File.Exists(Path.Combine(dir, n)));
            void Check(string key, List<string> args) { checkedSets++; if (exp![key] is not { } h) { problems.Add($"{name}/{key}: not recorded"); return; } if (HashLines(args) != h.ToString()) problems.Add($"{name}/{key}"); }
            Check("none", Command.BuildArguments(baseArgs, null, zapretDirectory: dir));
            foreach (var id in tcpIds) { if (!tcp.TryGetValue(id, out var s)) continue; var r = Rule("tcp", s, "203.0.113.7", "2001:db8::7"); var pool = new[] { Rule("tcp", s, "203.0.113.8"), Rule("quic", udp[udpIds[0]], "203.0.113.9") }; Check($"tcp:{id}", Command.BuildArguments(baseArgs, r, zapretDirectory: dir)); Check($"tcp+pool:{id}", Command.BuildArguments(baseArgs, r, pool, dir)); }
            foreach (var id in udpIds) { if (!udp.TryGetValue(id, out var s)) continue; foreach (var kind in new[] { "quic", "wireguard" }) Check($"{kind}:{id}", Command.BuildArguments(baseArgs, Rule(kind, s, "198.51.100.4"), zapretDirectory: dir)); }
            Check("pass:udp", Command.BuildArguments(baseArgs, Rule("quic", Strategies.Pass(Transport.Udp), "198.51.100.5"), zapretDirectory: dir));
        }
        Assert.True(checkedSets > 1000, "the command corpus is missing or too small"); Assert.True(problems.Count == 0, $"{problems.Count} of {checkedSets} command lines differ:\n" + string.Join("\n", problems.Take(25)));
    }
}

/// The real winws2.exe with the real WinDivert driver on the VM. It needs an elevated process, so it runs through tools/win10_admin_test.sh. The plan carries only a rule for a
/// documentation address (203.0.113.7), which no real traffic uses: the run cannot disturb the machine's network. Whether the bypass works against a censor is not provable here.
public class ZapretProcessTests
{
    static ServerRule Rule(string ip, string strategyId = "pass")
    {
        var dir = ZapretFactAttribute.Dir; var strategy = strategyId == "pass" ? Strategies.Pass(Transport.Tcp) : Strategies.LoadCatalog(dir, Transport.Tcp)[strategyId];
        return new ServerRule(new ResolvedEndpoint(new ServerEndpoint("tcp", new[] { "vpn.example.com" }, new[] { "443" }), new[] { ip }), strategy);
    }
    static int Winws2Running() => System.Diagnostics.Process.GetProcessesByName("winws2").Count(p => { try { return string.Equals(p.MainModule?.FileName, Path.Combine(ZapretFactAttribute.Dir, "exe", "winws2.exe"), StringComparison.OrdinalIgnoreCase); } catch { return false; } });

    [Fact]
    public void A_stronger_plan_needs_the_same_rule_text_and_an_equal_plan_is_equal()
    {
        var a = new ZapretPlan("Default", Rule("203.0.113.7")); var b = new ZapretPlan("Default", Rule("203.0.113.7")); var c = new ZapretPlan("Default", Rule("203.0.113.8"));
        Assert.True(a.Equals(b)); Assert.False(a.Equals(c)); Assert.True(a.Rule!.Target.Endpoint.Equals(c.Rule!.Target.Endpoint));
        Assert.True(a.Covers(new ResolvedEndpoint(a.Rule.Target.Endpoint, new[] { "203.0.113.7" }), a.Rule.Strategy)); Assert.False(a.Covers(new ResolvedEndpoint(a.Rule.Target.Endpoint, new[] { "203.0.113.8" }), a.Rule.Strategy));
    }

    [Fact]
    public async Task A_missing_preset_is_reported_and_nothing_is_started()
    {
        if (!Directory.Exists(Path.Combine(ZapretFactAttribute.Dir, "presets"))) return;
        await using var manager = new ZapretManager(ZapretFactAttribute.Dir); var errors = new List<string>(); manager.Error += errors.Add;
        Assert.False(await manager.ApplyAsync(new ZapretPlan("no-such-preset"))); Assert.Contains(errors, e => e.Contains("Пресет не найден")); Assert.Null(manager.Plan); Assert.Equal(0, Winws2Running());
    }

    [AdminFact]
    public async Task Real_winws2_runs_the_server_rule_restarts_for_a_changed_rule_and_leaves_nothing_behind()
    {
        if (!Directory.Exists(Path.Combine(ZapretFactAttribute.Dir, "presets"))) return;
        await using var manager = new ZapretManager(ZapretFactAttribute.Dir); var errors = new List<string>(); var log = new List<string>(); manager.Error += errors.Add; manager.LogLine += log.Add;
        try
        {
            var plan = new ZapretPlan("", Rule("203.0.113.7")); Assert.True(await manager.ApplyAsync(plan), "winws2 did not start: " + string.Join(" | ", errors) + " / " + string.Join(" | ", log.TakeLast(6)));
            Assert.True(manager.IsApplied(plan)); Assert.Equal(1, Winws2Running()); Assert.Contains("--ipset-ip=203.0.113.7", manager.LastArguments); Assert.Contains("--wf-tcp-out=443", manager.LastArguments);
            Assert.True(await manager.ApplyAsync(plan)); Assert.Equal(1, Winws2Running());   // the same plan again: free, no restart
            var other = new ZapretPlan("", Rule("203.0.113.9")); Assert.True(await manager.ApplyAsync(other)); Assert.True(manager.IsApplied(other)); Assert.False(manager.IsApplied(plan)); Assert.Equal(1, Winws2Running()); Assert.Contains("--ipset-ip=203.0.113.9", manager.LastArguments);
            await manager.StopAsync(); await Task.Delay(500); Assert.Equal(0, Winws2Running()); Assert.Null(manager.Plan);
        }
        finally { await manager.StopAsync(); manager.KillOrphans(); }
    }

    /// Another copy with the same filter is still letting go when the program starts (win10, 2026-12-26: the second of six starts stayed without the VPN). The copy has its own file name, so it is not swept away as an orphan.
    [AdminFact]
    public async Task A_start_refused_because_another_copy_is_still_leaving_succeeds_on_the_second_try()
    {
        if (!Directory.Exists(Path.Combine(ZapretFactAttribute.Dir, "presets"))) return;
        await using var manager = new ZapretManager(ZapretFactAttribute.Dir); var errors = new List<string>(); var log = new List<string>(); manager.Error += errors.Add; manager.LogLine += l => { lock (log) log.Add(l); }; var stranger = Path.Combine(Path.GetDirectoryName(manager.Exe)!, "kvn-test-other-copy.exe");
        System.Diagnostics.Process? other = null;
        try
        {
            var plan = new ZapretPlan("", Rule("203.0.113.7")); Assert.True(await manager.ApplyAsync(plan)); var args = manager.LastArguments.ToList(); await manager.StopAsync(); await Task.Delay(300);
            File.Copy(manager.Exe, stranger, true); var psi = new System.Diagnostics.ProcessStartInfo(stranger) { WorkingDirectory = ZapretFactAttribute.Dir, UseShellExecute = false, CreateNoWindow = true }; foreach (var a in args) psi.ArgumentList.Add(a);
            other = System.Diagnostics.Process.Start(psi)!; await Task.Delay(800); Assert.False(other.HasExited, "the other copy did not start");
            // the other copy leaves when the first start has been refused, not after a second by the clock: on a loaded PC the start came later than that and met nobody (gate of 1.1.4, 2027-01-01)
            manager.LogLine += l => { if (l.Contains("пробую ещё раз")) try { other.Kill(); } catch (InvalidOperationException) { } };
            bool started = await manager.ApplyAsync(plan); string said; lock (log) said = string.Join(" | ", log.TakeLast(14)); Assert.True(started, said); Assert.Contains("пробую ещё раз", said); Assert.Empty(errors); Assert.True(manager.IsApplied(plan));
        }
        finally { try { other?.Kill(); } catch (InvalidOperationException) { } await manager.StopAsync(); manager.KillOrphans(); await Task.Delay(500); try { File.Delete(stranger); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}
