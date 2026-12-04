using System.Collections.Concurrent;
using System.Diagnostics;
using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The window thread only STARTS a connect, a switch or a stop; the work itself never runs on it (owner 2026-12-05: «move everything out of the GUI into a separate thread»). On the owner's PC the continuation after
/// every connect read the network adapters on the window thread (`NetworkFingerprint.Current`, 270-430 ms with 14 adapters) and the window froze 0.4-0.7 s right after «Подключено».
/// Proven with REAL cores: a real local Xray server, the real supervisor and connection service, called from a stand-in window thread (one thread with its own synchronization context, like the WinUI dispatcher)
/// that times every piece of work posted to it.
[Collection("RealCores")]
public class WindowThreadTests
{
    /// One thread that runs what is posted to it, in order, and keeps the longest run.
    sealed class WindowThread : SynchronizationContext, IDisposable
    {
        readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new(); readonly Thread _thread; public double LongestMs; public string Longest = ""; public int Runs;
        public WindowThread() { _thread = new Thread(Loop) { IsBackground = true, Name = "window" }; _thread.Start(); }
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("the window thread is never waited on");
        void Loop()
        {
            SetSynchronizationContext(this);
            foreach (var (d, state) in _queue.GetConsumingEnumerable())
            {
                var t = Stopwatch.StartNew(); d(state); var ms = t.Elapsed.TotalMilliseconds; Runs++;
                if (ms > LongestMs) { LongestMs = ms; Longest = d.Method.DeclaringType?.FullName + "." + d.Method.Name; }
            }
        }
        /// Runs `work` on the window thread the way a click does, and waits for the whole of it (its continuations come back here too).
        public Task Run(Func<Task> work) { var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Post(async _ => { try { await work(); done.SetResult(); } catch (Exception e) { done.SetException(e); } }, null); return done.Task; }
        public void Dispose() => _queue.CompleteAdding();
    }

    [RealCoreFact]
    public async Task A_connect_a_switch_and_a_stop_leave_the_window_thread_free()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-wt-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        using var a = new AutoSwitchOffTests.LocalXray(bundle, "line-A"); using var b = new AutoSwitchOffTests.LocalXray(bundle, "line-B");
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var sa = lib.AddLink(a.Link); var sb = lib.AddLink(b.Link);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { NetworkPoll = TimeSpan.FromMinutes(5) };
        using var window = new WindowThread(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var clock = Stopwatch.StartNew();
        await window.Run(() => sup.ConnectAsync(sa, TunnelMode.Proxy, ct: cts.Token)); Assert.Equal(LinkState.On, svc.State);
        await window.Run(() => sup.SwitchAsync(sb, TunnelMode.Proxy, ct: cts.Token)); Assert.Equal(LinkState.On, svc.State); Assert.Equal(sb.Id, svc.Current?.Id);
        await window.Run(() => sup.ReconnectAsync(sa, TunnelMode.Proxy, cts.Token)); Assert.Equal(sa.Id, svc.Current?.Id);
        await window.Run(sup.DisconnectAsync); Assert.Equal(LinkState.Off, svc.State);
        var report = $"{window.Runs} pieces of work on the window thread in {clock.ElapsedMilliseconds} ms, the longest {window.LongestMs:0} ms ({window.Longest})";
        Console.WriteLine(report);
        // a posted piece that only hands the work over and takes the result back is a few milliseconds; an adapter read is 80-130 ms on win10 and 270-430 ms on the owner's PC
        Assert.True(window.LongestMs < 40, "the window thread did real work during a connect: " + report);
    }
}
