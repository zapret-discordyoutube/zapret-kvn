using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Xunit;

namespace Kvn.Tests;

public class ProbePortsTests
{
    [Fact]
    public async Task Checks_started_together_never_get_the_same_local_port()
    {   // the real OS ports; a property of the new reservation (the old code was measured too and gave no duplicate on win10, so this test does not prove a fix)
        var ports = await Task.WhenAll(Enumerable.Range(0, 400).Select(_ => Task.Run(ProbePorts.Lease)));
        Assert.Equal(ports.Length, ports.Distinct().Count());
        Assert.All(ports, p => Assert.InRange(p, 1, 65535));
    }

    [Fact]
    public async Task A_listening_port_is_open_and_a_closed_one_is_not()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int open = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.True(await ProbePorts.IsOpenAsync(open, TimeSpan.FromMilliseconds(500)));
        var closed = ProbePorts.Lease();   // free and not listening
        Assert.False(await ProbePorts.IsOpenAsync(closed, TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task Polling_a_closed_port_leaves_no_failed_task_that_nobody_watches()
    {   // a guard for the new poll: it cancels its connect and leaves nothing for the finalizer (the old poll was measured on win10 and did not leave unobserved failures either, so this is not a proof of the 2026-12-02 report)
        var closed = ProbePorts.Lease();
        // other tests of the same process may leave unobserved failures of their own: only the ones that name THIS port count
        var seen = new List<Exception>(); void Watch(object? _, UnobservedTaskExceptionEventArgs e) { if (e.Exception.ToString().Contains($":{closed}")) lock (seen) seen.Add(e.Exception); }
        TaskScheduler.UnobservedTaskException += Watch;
        try
        {
            for (int i = 0; i < 12; i++) Assert.False(await ProbePorts.IsOpenAsync(closed, TimeSpan.FromMilliseconds(200)));
            await Task.Delay(3000);   // long enough for every refused connect to finish on Windows
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(100); }
            lock (seen) Assert.Empty(seen);
        }
        finally { TaskScheduler.UnobservedTaskException -= Watch; }
    }
}
