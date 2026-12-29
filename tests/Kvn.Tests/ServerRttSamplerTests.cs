using System.Net;
using System.Net.Sockets;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// «До сервера»: the passively read round trip of the tunnel's own connection. The reading itself is the kernel's (`TcpRttTests` proves it against real servers); here the sampler is proven on REAL live TCP connections of this machine.
[Collection("Timed")]
public class ServerRttSamplerTests
{
    [Fact]
    public void The_lowest_smoothed_value_of_the_connections_that_have_enough_samples_wins()
    {
        Assert.Equal(40, ServerRttSampler.Pick(new[] { (90, 80, 12), (40, 35, 5), (10, 9, 1) }));   // the connection with one sample is too new to say anything
        Assert.Null(ServerRttSampler.Pick(new[] { (30, 30, 1), (20, 20, 2) }));
        Assert.Null(ServerRttSampler.Pick(Array.Empty<(int, int, int)>()));
    }

    [Fact]
    public void A_zero_millisecond_reading_from_a_public_address_is_not_shown_but_a_local_one_is()
    {
        // Owner's PC, Dev 27, 2026-11-30: the first read of the tunnel's own connection (7 s after connecting) said 0 ms, the same connection later read smoothed 23, min 12, 2579 samples (kernel counters taken with the app's own call).
        var server = IPAddress.Parse("93.184.216.34");   // a public address (documentation-style example, not one of ours)
        Assert.False(ServerRttSampler.Believable(server, (0, 0, 4)));
        Assert.True(ServerRttSampler.Believable(server, (23, 12, 2579)));
        Assert.True(ServerRttSampler.Believable(IPAddress.Loopback, (0, 0, 4)));      // the same machine really is under a millisecond
        Assert.True(ServerRttSampler.Believable(IPAddress.Parse("192.168.1.10"), (0, 0, 4)));   // so is the home network
        Assert.Equal(23, ServerRttSampler.Pick(new[] { (23, 12, 2579) }));
    }

    [Fact]
    public void A_toserver_column_is_shown_by_default_and_sits_after_the_ping()
    {
        var cols = new Kvn.Core.ServerColumns(); var all = cols.All.Select(c => c.Key).ToList();
        Assert.True(cols.Find("toserver")!.Visible); Assert.Equal(all.IndexOf("ping") + 1, all.IndexOf("toserver")); Assert.Equal(Kvn.Core.ServerColumns.Order, all);
    }

    /// Needs administrator rights (`tools/win10_admin_test.sh`): without them the kernel refuses the statistics and the sampler says so in its note instead of inventing a number.
    [Fact]
    public async Task A_live_connection_to_a_server_port_is_read_without_sending_anything_and_a_closed_one_reads_nothing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port); using var server = await listener.AcceptTcpClientAsync();
        var notes = new List<string>(); var sampler = new ServerRttSampler(() => null, (h, ct) => Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Loopback }), _ => { }, notes.Add);
        var target = new ServerRttSampler.Target("s1", "127.0.0.1", port);
        // the first look switches the statistics on; the connection's own traffic then fills them
        var traffic = Task.Run(async () => { var data = new byte[1000]; var buffer = new byte[1000]; for (int i = 0; i < 12; i++) { await client.GetStream().WriteAsync(data); int got = 0; while (got < 1000) got += await server.GetStream().ReadAsync(buffer.AsMemory(got)); await Task.Delay(300); } });
        Kvn.Services.ServerRttSampler.Sample? sample = null; for (int i = 0; i < 6 && sample?.Ms is null; i++) { sample = await sampler.SampleAsync(target, CancellationToken.None); if (notes.Count > 0) break; await Task.Delay(500); }
        await traffic;
        if (notes.Count > 0) { Assert.False(IsAdmin(), "refused although this test runs with administrator rights: " + notes[0]); return; }
        Assert.NotNull(sample); Assert.True(sample!.Connections >= 1); Assert.NotNull(sample.Ms); var dump = Kvn.Cores.TcpRtt.ReadAll((IPEndPoint)client.Client.LocalEndPoint!, (IPEndPoint)client.Client.RemoteEndPoint!); Assert.True(sample.Ms!.Value is >= 0 and <= 50, $"read {sample.Ms} ms; counters: {(dump is null ? "n/a" : string.Join(",", dump))}");
        client.Dispose(); server.Dispose(); await Task.Delay(400);
        var after = await sampler.SampleAsync(target, CancellationToken.None); Assert.Null(after.Ms);
    }

    static bool IsAdmin() { using var id = System.Security.Principal.WindowsIdentity.GetCurrent(); return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
}
