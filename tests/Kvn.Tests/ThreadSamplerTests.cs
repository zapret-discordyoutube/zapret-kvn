using System.IO.Compression;
using System.Runtime.InteropServices;
using Kvn.Core;
using Kvn.Domain;
using Xunit;
namespace Kvn.Tests;

/// The module samples of a stalled thread (owner 2026-12-06: the window went black for seconds after a long time in the background and the stall line could only say «outside tracked
/// operations»). Real threads in real Windows modules: one asleep in the kernel, one compressing in the native zlib of .NET, one spinning in managed code; and the watchdog itself on a real
/// stalled «window» thread, with the line it writes.
[Collection("Tracing")]
public class ThreadSamplerTests
{
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern void Sleep(uint ms);

    static string SampleWhile(Action<ManualResetEventSlim> work, int samples = 20)
    {
        uint id = 0; using var ready = new ManualResetEventSlim(false); using var stop = new ManualResetEventSlim(false);
        var t = new Thread(() => { id = GetCurrentThreadId(); ready.Set(); work(stop); }) { IsBackground = true }; t.Start(); ready.Wait();
        Thread.Sleep(100);
        using var s = new ThreadSampler(id); Assert.True(s.Available);
        s.Begin(); for (int i = 0; i < samples; i++) { s.Sample(); Thread.Sleep(15); }
        stop.Set(); t.Join(10000);
        return s.Summary() ?? "";
    }

    [Fact]
    public void A_thread_asleep_in_the_kernel_is_seen_in_ntdll_called_from_kernelbase()
    {
        var text = SampleWhile(stop => { while (!stop.IsSet) Sleep(50); });
        Assert.StartsWith("окно было в (снимков 20): ntdll", text);
        Assert.Contains("KERNELBASE", text);
        Assert.Matches(@"пример: ntdll\+0x[0-9a-f]+", text);
    }

    [Fact]
    public void A_thread_compressing_in_native_zlib_is_seen_in_that_module()
    {
        var data = File.ReadAllBytes(typeof(object).Assembly.Location);   // a real file of several MB: the runtime's own System.Private.CoreLib
        var text = SampleWhile(stop => { while (!stop.IsSet) { using var z = new ZLibStream(Stream.Null, CompressionLevel.SmallestSize); z.Write(data); } });
        Assert.Contains("System.IO.Compression.Native", text.Split("; пример:")[0]);
    }

    [Fact]
    public void A_thread_spinning_in_managed_code_is_named_as_dotnet_code()
    {
        var text = SampleWhile(stop => { double x = 0; while (!stop.IsSet) for (int i = 0; i < 100000; i++) x += Math.Sqrt(i); GC.KeepAlive(x); });
        Assert.StartsWith("окно было в (снимков 20): ", text);
        Assert.Contains("код .NET", text.Split("; пример:")[0]);   // among the top places: in the full parallel suite other tests' collections pause this thread inside the runtime part of the time (gate 0.9.28)
    }

    [Fact]
    public void The_watchdog_line_of_a_stall_outside_tracked_operations_names_the_modules()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>(); var old = Tracing.Sink; var oldDetailed = Tracing.Detailed; Tracing.Detailed = false;
        Tracing.Sink = (l, a, t) => { if (a == "ui") lines.Enqueue(t); };
        try
        {
            var queue = new System.Collections.Concurrent.BlockingCollection<Action>(); uint native = 0; int managed = 0; using var ready = new ManualResetEventSlim(false);
            var window = new Thread(() => { native = GetCurrentThreadId(); managed = Environment.CurrentManagedThreadId; ready.Set(); foreach (var a in queue.GetConsumingEnumerable()) a(); }) { IsBackground = true }; window.Start(); ready.Wait();
            using var dog = new UiWatchdog(a => { queue.Add(a); return true; }, managed, native);
            Thread.Sleep(1200); queue.Add(() => Sleep(1500));   // the «window» freezes in a kernel wait, outside any tracked operation
            var until = DateTime.UtcNow.AddSeconds(10); while (lines.IsEmpty && DateTime.UtcNow < until) Thread.Sleep(50);
            dog.Dispose(); queue.CompleteAdding();
            Assert.True(lines.TryDequeue(out var line), "no stall line");
            Assert.Contains("вне отслеживаемых операций", line); Assert.Contains("окно было в (снимков", line); Assert.Contains("ntdll", line);
        }
        finally { Tracing.Sink = old; Tracing.Detailed = oldDetailed; }
    }
}
