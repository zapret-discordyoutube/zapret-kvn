using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The family of a connection to the server is read from the OS table of real TCP connections: real sockets on `::1` and `127.0.0.1` of this machine and one real
/// connection to a public server (the same checks as the Python `test_connection_family.py`).
public class ConnectionFamilyTests
{
    [Fact]
    public void The_family_is_read_from_the_connections_to_the_servers_addresses()
    {
        var table = new[] { "2001:db8::5", "192.0.2.9", "192.0.2.10", "203.0.113.1" }.Select(IPAddress.Parse).ToArray();
        Assert.Equal(6, ConnectionFamily.OfConnections(table, new[] { "2001:db8::5" }));
        Assert.Equal(4, ConnectionFamily.OfConnections(table, new[] { "192.0.2.9", "2001:db8::6" }));
        Assert.Equal(4, ConnectionFamily.OfConnections(table, new[] { "192.0.2.9", "192.0.2.10", "2001:db8::5" }));
        Assert.Null(ConnectionFamily.OfConnections(table, new[] { "198.51.100.7" }));
        Assert.Null(ConnectionFamily.OfConnections(Array.Empty<IPAddress>(), new[] { "192.0.2.9" }));
    }

    [Fact]
    public async Task A_pinned_family_is_taken_as_it_is_and_nothing_is_read()
    {
        Assert.Equal(6, await ConnectionFamily.ObserveAsync("never-resolved.invalid", 6, null));
        Assert.Equal(4, await ConnectionFamily.ObserveAsync("never-resolved.invalid", 4, null));
        Assert.Null(await ConnectionFamily.ObserveAsync("never-resolved.invalid", null, null));
        Assert.Equal(("IPv6", "IPv4", ""), (ConnectionFamily.Label(6), ConnectionFamily.Label(4), ConnectionFamily.Label(null)));
    }

    [Theory]
    [InlineData("::1", 6)]
    [InlineData("127.0.0.1", 4)]
    public async Task A_real_loopback_connection_of_each_family_is_found_by_address(string address, int expected)
    {
        var ip = IPAddress.Parse(address); using var listener = new TcpListener(ip, 0);
        try { listener.Start(); } catch (SocketException) { return; }   // this machine has no such loopback
        using var client = new TcpClient(ip.AddressFamily); await client.ConnectAsync(ip, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var accepted = await listener.AcceptTcpClientAsync();
        Assert.Equal(expected, await ConnectionFamily.ObserveAsync(address, null, null));
    }

    [Fact]
    public async Task A_real_connection_to_a_public_server_is_seen_as_ipv4_on_a_network_without_ipv6()
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        try { using var cts = new CancellationTokenSource(8000); await client.ConnectAsync(IPAddress.Parse("1.1.1.1"), 443, cts.Token); } catch (Exception e) when (e is SocketException or OperationCanceledException) { return; }   // no route to the public test server
        Assert.Equal(4, await ConnectionFamily.ObserveAsync("1.1.1.1", null, null));
    }
}
