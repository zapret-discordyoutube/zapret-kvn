using System.Diagnostics;
using System.Runtime.InteropServices;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;

namespace Kvn.Tests;

/// Owner 2026-12-21 (step #100): what does a mass check cost on Windows? Android measured it (584 VLESS servers, 222 s of CPU, then 161 s after the log and screen fixes). Here the real
/// VLESS subscription of the test person is fetched live, a random part of it is checked with the production PingService (8 at once, the random stagger, a temporary core per server),
/// and ALL the CPU of the run is counted by a Job Object: the test host and every core it starts, including the ones that have already exited. Prints counts and times only.
/// Runs only when KVN_MASS_N names the number of servers (default tier does not run it).
public class MassCheckCostDiagnostic
{
    [StructLayout(LayoutKind.Sequential)]
    struct JobAccounting { public long TotalUser, TotalKernel, PeriodUser, PeriodKernel; public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out JobAccounting info, int size, out int returned);

    [RealCoreFact]
    public async Task Diagnostic_cpu_of_a_mass_check_of_the_real_vless_subscription()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("KVN_MASS_N"), out var n) || n <= 0) return;
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvn-test-subscription");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "kvn-mc-" + Guid.NewGuid().ToString("N")[..8]), Path.Combine(Path.GetTempPath(), "kvn-mc-data-" + Guid.NewGuid().ToString("N")[..8])) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(paths.DataDirectory);
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        await lib.AddSubscriptionAsync("Test VLESS", doc.RootElement.GetProperty("vless_subscription_url").GetString()!);
        var all = lib.State.Servers.ToList(); var targets = all.OrderBy(_ => Random.Shared.Next()).Take(n).ToList();
        Assert.True(targets.Count >= Math.Min(n, 20), $"servers in the subscription: {all.Count}");

        var job = CreateJobObject(IntPtr.Zero, null); Assert.NotEqual(IntPtr.Zero, job);
        Assert.True(AssignProcessToJobObject(job, Process.GetCurrentProcess().Handle), "job assign: " + Marshal.GetLastWin32Error());
        JobAccounting Read() { Assert.True(QueryInformationJobObject(job, 1, out var a, Marshal.SizeOf<JobAccounting>(), out _)); return a; }

        var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(paths.DataDirectory, "speedtest"), new BootstrapDns(Path.Combine(paths.DataDirectory, "bootstrap-dns.json")));
        var outcomes = new List<PingOutcome>(); var done = new TaskCompletionSource(); using var svc = new PingService(probe, () => null);
        svc.Measured += o => { lock (outcomes) outcomes.Add(o); }; svc.Progress += (_, _, finished) => { if (finished) done.TrySetResult(); };
        var self = Process.GetCurrentProcess(); var selfBefore = self.TotalProcessorTime; var before = Read(); var wall = Stopwatch.StartNew();
        svc.Request(targets);
        await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(14)));
        wall.Stop(); self.Refresh(); var after = Read(); var selfCpu = (self.TotalProcessorTime - selfBefore).TotalSeconds;
        double Sec(long ticks) => ticks / 1e7;
        var jobUser = Sec(after.TotalUser - before.TotalUser); var jobKernel = Sec(after.TotalKernel - before.TotalKernel); var cores = after.TotalProcesses - before.TotalProcesses;
        int ok, dead, unmeasured; lock (outcomes) { ok = outcomes.Count(o => o.Result.State == ProbeResult.Ok); dead = outcomes.Count(o => o.Result.State == ProbeResult.NoAnswer); unmeasured = outcomes.Count(o => o.Result.State == ProbeResult.Unmeasured); }
        var line = $"mass check on Windows: {targets.Count} of {all.Count} VLESS servers, {outcomes.Count} answered (ok {ok}, dead {dead}, unmeasured {unmeasured}), wall {wall.Elapsed.TotalSeconds:F0} s; CPU in the job {jobUser + jobKernel:F1} s (user {jobUser:F1}, kernel {jobKernel:F1}), of it this process {selfCpu:F1} s, cores and helpers {jobUser + jobKernel - selfCpu:F1} s; {cores} processes started; {(jobUser + jobKernel) / Math.Max(1, targets.Count):F2} s of CPU per server, {(jobUser + jobKernel) / Math.Max(1, wall.Elapsed.TotalSeconds):F2} cores on average";
        Console.WriteLine("[mass-check] " + line); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), line + Environment.NewLine);
        Assert.True(done.Task.IsCompleted, "the pass did not end in 14 minutes");
    }
}
