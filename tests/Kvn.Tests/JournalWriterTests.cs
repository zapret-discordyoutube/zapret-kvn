using System.Diagnostics;
using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The journal file must never make the window wait. Owner's journals of 2026-11-30 and 12-01: 18 freezes of 220-1500 ms «MainVM.FlushLogs», because the flush waited (up to 3 s, four times a second) for the redaction and the disk write of the queued lines.
/// Real file I/O and the REAL redactor (a core line with an address and an identifier gives it real work to do).
public class JournalWriterTests
{
    static string Dir() => Path.Combine(Path.GetTempPath(), "kvn-journal-" + Guid.NewGuid().ToString("N")[..8]);
    const string KnownServer = "45.9.8.7";   // registered as a server's address: the real redactor must hide it
    static string Redact(string s) => Kvn.Services.Diagnostics.LogRedactor.Shared.Registry.Redact(s);
    static LogLine Line(int i) => new() { Level = "INFO", Source = i % 3 == 0 ? "xray" : "naive", Text = $"[1201/015623.{i:000}:INFO:net\\tools\\naive\\naive_connection.cc:286] Connection {i} to cp.cloudflare.com:80 via HTTPS 46.8.{i % 255}.{(i * 7) % 255}:443 id {Guid.NewGuid()} server {KnownServer}" };

    [Fact]
    public async Task Flush_returns_at_once_while_a_big_queue_is_still_being_written_and_every_line_reaches_the_disk()
    {
        Kvn.Services.Diagnostics.LogRedactor.Shared.Registry.RegisterServers(new[] { ("journal-test", KnownServer) }); string dir; JournalWriter w; TimeSpan returned, wrote; int tries = 0;
        do   // a loaded machine only adds time to a return (101 ms once, 2026-12-27): the quickest of three says what the code does; a Flush that waits for the queue is slow every time
        {
            dir = Dir(); w = new JournalWriter(dir, Redact); for (int i = 0; i < 40_000; i++) w.Enqueue(DateTime.Now, Line(i));
            var clock = Stopwatch.StartNew(); var task = w.Flush(); returned = clock.Elapsed; await task; wrote = clock.Elapsed;
        } while (returned >= TimeSpan.FromMilliseconds(80) && ++tries < 3);
        Assert.True(returned < TimeSpan.FromMilliseconds(80), $"Flush took {returned.TotalMilliseconds:0} ms to return: the window thread would wait for it");
        Assert.True(wrote > returned * 4, $"the write took {wrote.TotalMilliseconds:0} ms against {returned.TotalMilliseconds:0} ms to return: the case is not the slow one, the test proves nothing");
        var lines = File.ReadAllLines(Path.Combine(dir, "app.log")); Assert.Equal(40_000, lines.Length); Assert.DoesNotContain(lines, l => l.Contains(KnownServer));   // redacted by the real redactor
        Assert.False(w.Pending);
    }

    [Fact]
    public void FlushAndWait_for_the_exit_has_everything_on_disk_when_it_returns_and_a_full_file_rolls_over()
    {
        var dir = Dir(); var w = new JournalWriter(dir, Redact); for (int i = 0; i < 12_000; i++) w.Enqueue(DateTime.Now, Line(i)); w.FlushAndWait(TimeSpan.FromSeconds(10));
        Assert.Equal(12_000, File.ReadAllLines(Path.Combine(dir, "app.log")).Length);
        Assert.True(new FileInfo(Path.Combine(dir, "app.log")).Length > JournalWriter.MaxBytes, "the test must fill the file past the limit");
        w.Enqueue(DateTime.Now, Line(1)); w.FlushAndWait(TimeSpan.FromSeconds(10));   // the next write finds a full file: it becomes app.1.log and a new app.log starts
        Assert.True(File.Exists(Path.Combine(dir, "app.1.log"))); Assert.Single(File.ReadAllLines(Path.Combine(dir, "app.log")));
    }
}
