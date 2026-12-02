using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// A core that cannot bind a LOCAL port is not a failing server (tester's PC, 2026-12-02). The first line is the tester's own log line.
public class LocalPortFailureTests
{
    [Fact]
    public void The_testers_real_log_line_and_the_windows_reserved_range_message_are_found_with_their_port()
    {
        Assert.Equal(19180, LocalPortFailure.Detect(new[] { "ERROR sing-box start service: finish-start clash server: external controller listen error: listen tcp 127.0.0.1:19180: bind: Only one usage of each socket address (protocol/network address/port) is normally permitted." }));
        Assert.Equal(19095, LocalPortFailure.Detect(new[] { "FATAL start service: listen tcp 127.0.0.1:19095: bind: An attempt was made to access a socket in a way forbidden by its access permissions." }));
        Assert.Equal(1390, LocalPortFailure.Detect(new[] { "x", "listen tcp [::1]:1390: bind: address already in use" }));
    }

    [Fact]
    public void Other_failures_are_not_mistaken_for_a_local_port_problem()
    {
        Assert.Null(LocalPortFailure.Detect(new[] { "ERROR dns: exchange failed for www.google.com. IN A: context deadline exceeded", "xray: failed to dial to 203.0.113.5:443 > i/o timeout", "" }));
        Assert.Null(LocalPortFailure.Detect(Array.Empty<string>()));
    }
}
