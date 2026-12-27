using System.Diagnostics; using System.Net; using System.Net.Sockets;
using Kvn.Cores; using Xunit;
namespace Kvn.Tests;

/// The real filters of Windows on the real network of the machine: what the hold stops, what it lets through, and that nothing is left behind.
[Collection("RealCores")]
public class TrafficHoldTests
{
    const string Page = "https://www.cloudflare.com/cdn-cgi/trace";
    /// Another program (curl of Windows) asks for a page; `address` spares it the question to DNS.
    static async Task<bool> CurlAsync(string url, string? address = null)
    {
        using var p = Process.Start(new ProcessStartInfo("curl.exe", $"-s -o NUL -m 5 --noproxy * {(address is null ? "" : $"--resolve www.cloudflare.com:443:{address} ")}{url}") { UseShellExecute = false, CreateNoWindow = true })!;
        await p.WaitForExitAsync(); return p.ExitCode == 0;
    }
    static async Task<bool> NameAsync(string name) { try { return (await Dns.GetHostAddressesAsync(name)).Length > 0; } catch (SocketException) { return false; } }
    static async Task<bool> OwnAsync() { using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) }; try { return (await http.GetAsync(Page)).IsSuccessStatusCode; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; } }

    [RealTunFact]
    public async Task Other_programs_wait_ours_goes_on_and_everything_opens_again()
    {
        var log = new List<string>(); var address = (await Dns.GetHostAddressesAsync("www.cloudflare.com")).First(a => a.AddressFamily == AddressFamily.InterNetwork).ToString();
        Assert.True(await CurlAsync(Page, address), "no network here before the hold");
        var local = new TcpListener(IPAddress.Loopback, 0); local.Start(); int port = ((IPEndPoint)local.LocalEndpoint).Port;
        _ = Task.Run(async () => { using var c = await local.AcceptTcpClientAsync(); await c.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray()); });
        using (TrafficHold.Begin([Environment.ProcessPath!], log.Add))
        {
            Assert.True(TrafficHold.Active, string.Join(" | ", log)); Assert.False(await CurlAsync(Page, address), "another program went out during the hold");
            using (TrafficHold.Begin([], log.Add)) { }                                   // an inner hold ends: the outer one stays
            Assert.False(await CurlAsync(Page, address), "the end of an inner hold opened the traffic");
            Assert.True(await CurlAsync($"http://127.0.0.1:{port}/"), "the loopback must stay open");
            using (TrafficHold.LetSystemDnsOut()) { Assert.True(await NameAsync($"www.python.org"), "the last way to the name of a server is closed"); Assert.False(await CurlAsync(Page, address), "only DNS is let out"); }
            Assert.False(await NameAsync($"kvn{Guid.NewGuid():N}.sslip.io"), "a question to DNS went out during the hold"); Assert.True(await OwnAsync(), "our own program must go on");
        }
        Assert.False(TrafficHold.Active); Assert.True(await CurlAsync(Page), "the network did not open again"); Assert.Equal(2, log.Count);
    }
}
