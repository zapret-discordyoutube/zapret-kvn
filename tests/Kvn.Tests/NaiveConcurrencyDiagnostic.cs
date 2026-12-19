using System.Diagnostics;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;

namespace Kvn.Tests;

/// Owner 2026-12-20 (0.9.56 screenshot: NaiveProxy pings of 0.4-3 s that read 175 ms a few seconds later): are the numbers the servers' or the
/// client's? The real naive test keys are measured one at a time and then all at once (each a temporary naive.exe), the same keys, minutes apart.
public class NaiveConcurrencyDiagnostic
{
    [RealCoreFact]
    public async Task Diagnostic_real_naive_keys_one_at_a_time_and_all_at_once()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"); var nodes = new List<(string Name, PlanNode Node)>();
        foreach (var file in Directory.GetFiles(dir, "kvn-test-naive-*").OrderBy(f => f))
        {
            try { nodes.Add((Path.GetFileName(file)["kvn-test-naive-".Length..], PlanNode.From(Kvn.Import.LinkParser.ParseSingle(File.ReadAllText(file).Trim()), "n"))); }
            catch (Exception e) when (e is Kvn.Import.LinkParseException or ArgumentException or FormatException) { }
        }
        Assert.True(nodes.Count >= 2, "the real naive keys are on this machine");
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "kvn-nc-" + Guid.NewGuid().ToString("N")[..8]), Path.Combine(Path.GetTempPath(), "kvn-nc-data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(paths.DataDirectory);
        var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(paths.DataDirectory, "speedtest"), new BootstrapDns(Path.Combine(paths.DataDirectory, "bootstrap-dns.json")));
        async Task<string> One((string Name, PlanNode Node) n) { var w = Stopwatch.StartNew(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var r = await probe.ProbeNodeAsync(n.Node, ct: cts.Token); return $"{n.Name}={(r.State == ProbeResult.Ok ? r.PingMs + "ms" : r.State)}/{w.ElapsedMilliseconds}"; }
        var report = new List<string>();
        var seq = new List<string>(); foreach (var n in nodes) seq.Add(await One(n)); report.Add("one at a time: " + string.Join(" ", seq));
        // the same keys twice over, all at once: as many naive.exe as a pass of 8 starts
        var all = nodes.Concat(nodes).Take(Math.Max(8, nodes.Count)).ToList();
        var par = await Task.WhenAll(all.Select(One)); report.Add($"{all.Count} at once: " + string.Join(" ", par));
        var seq2 = new List<string>(); foreach (var n in nodes) seq2.Add(await One(n)); report.Add("one at a time again: " + string.Join(" ", seq2));
        Console.WriteLine("[naive-concurrency] " + string.Join(" || ", report)); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "naive concurrency: " + string.Join(" || ", report) + Environment.NewLine);
    }

    /// A pass of the real NaiveProxy keys (every key twice, as a subscription repeats a server): never more than ProbeGate.HeavyParallel naive.exe at once, every
    /// server answered or said dead, the turn given back.
    [RealCoreFact]
    public async Task A_pass_runs_at_most_HeavyParallel_naive_cores_at_once()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "kvn-nh-" + Guid.NewGuid().ToString("N")[..8]), Path.Combine(Path.GetTempPath(), "kvn-nh-data-" + Guid.NewGuid().ToString("N")[..8])) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(paths.DataDirectory);
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        foreach (var file in Directory.GetFiles(dir, "kvn-test-naive-*").OrderBy(f => f)) { try { lib.AddLink(File.ReadAllText(file).Trim()); } catch (Exception e) when (e is Kvn.Import.LinkParseException or ArgumentException or FormatException or InvalidOperationException) { } }
        var targets = lib.State.Servers.Where(s => s.Scheme.StartsWith("naive")).ToList(); Assert.True(targets.Count > ProbeGate.HeavyParallel, $"more naive keys than the limit ({targets.Count})");
        var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(paths.DataDirectory, "speedtest"), new BootstrapDns(Path.Combine(paths.DataDirectory, "bootstrap-dns.json")));
        var outcomes = new List<PingOutcome>(); var done = new TaskCompletionSource(); int peak = 0; var gate = new ProbeGate();
        using var svc = new PingService(probe, () => null, gate, () => TimeSpan.Zero);
        svc.Measured += o => { lock (outcomes) outcomes.Add(o); }; svc.Progress += (_, _, finished) => { if (finished) done.TrySetResult(); };
        svc.Request(targets);
        using var sampler = new CancellationTokenSource();
        var sampling = Task.Run(async () => { while (!sampler.IsCancellationRequested) { int n = System.Diagnostics.Process.GetProcessesByName("naive-speedtest").Length; lock (outcomes) peak = Math.Max(peak, n); try { await Task.Delay(40, sampler.Token); } catch (OperationCanceledException) { } } });
        await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(120))); sampler.Cancel(); await sampling;
        Assert.True(done.Task.IsCompleted, "the pass did not end in 120 s");
        Assert.Equal(targets.Count, outcomes.Count);
        Assert.True(peak <= ProbeGate.HeavyParallel, $"{peak} naive.exe at once");
        Assert.Equal(1, gate.Turn.CurrentCount);
        Console.WriteLine($"[naive-heavy] {targets.Count} naive servers, peak {peak} naive-speedtest.exe; " + string.Join(" ", outcomes.Select(o => o.Result.State == ProbeResult.Ok ? o.Result.PingMs + "ms" : o.Result.State)));
    }
}
