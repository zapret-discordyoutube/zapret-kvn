using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Xunit;

namespace Kvn.Tests;

public class ProbePortsTests
{
    [Fact]
    public async Task Checks_started_together_never_get_the_same_local_port()
    {   // the real OS ports: four checks at a time used to collide on one port («временное ядро не запустилось», or a core that was really another check's)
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
    {   // on Windows a refused loopback connect takes about two seconds, so a 500 ms poll used to abandon its connect task, which later failed unobserved and became an automatic «crash» report
        var seen = new List<Exception>(); void Watch(object? _, UnobservedTaskExceptionEventArgs e) { lock (seen) seen.Add(e.Exception); }
        TaskScheduler.UnobservedTaskException += Watch;
        try
        {
            var closed = ProbePorts.Lease();
            for (int i = 0; i < 12; i++) Assert.False(await ProbePorts.IsOpenAsync(closed, TimeSpan.FromMilliseconds(200)));
            await Task.Delay(3000);   // long enough for every refused connect to finish on Windows
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(100); }
            lock (seen) Assert.Empty(seen);
        }
        finally { TaskScheduler.UnobservedTaskException -= Watch; }
    }
}
