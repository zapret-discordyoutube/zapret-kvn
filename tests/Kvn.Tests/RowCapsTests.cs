using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// V6 (owner via main 2026-12-03): «where there IS IPv6, the app must use it». vpnbot sends `zapret-row-caps: <server_id>=v4,v6; <server_id>=v4` on every subscription answer (live since 18:29Z; absent = every
/// row IPv4 only). The app joins it to its servers through `zapret-server-ids` and tells programs IPv6 only on rows that carry it (setting «Авто»), or as the person chose.
public class RowCapsTests
{
    [Fact]
    public void The_header_of_the_contract_gives_the_rows_that_carry_IPv6()
    {
        Assert.Equal(new[] { "srv-1", "srv-3" }, ReportContract.ParseRowCaps("srv-1=v4,v6; srv-2=v4; srv-3=v6,v4").Order());   // the documented shape (the order of the families does not matter)
        Assert.Equal(new[] { "a" }, ReportContract.ParseRowCaps(" a = ipv4 , IPv6 ;b=ipv4").Order());                    // spelled as the family names, any case and spacing
        Assert.Empty(ReportContract.ParseRowCaps(null)); Assert.Empty(ReportContract.ParseRowCaps(""));                     // absent = IPv4 only
        Assert.Equal(new[] { "ok" }, ReportContract.ParseRowCaps("=v6; broken; ok=v6; x=v7").Order());                      // malformed entries and unknown words are skipped
    }

    [Theory]
    [InlineData("auto", true, true, false)] [InlineData("auto", false, true, true)]
    [InlineData("v4", true, true, true)] [InlineData("v4", false, true, true)]
    [InlineData("dual", true, true, false)] [InlineData("dual", false, true, false)]
    // a row with IPv6 on a network without it: IPv4 only in "auto" (a direct IPv6 dial dies after the TUN accepted it: ERR_CONNECTION_RESET); an explicit "dual" still wins
    [InlineData("auto", true, false, true)] [InlineData("auto", false, false, true)] [InlineData("dual", true, false, false)]
    public void Auto_follows_the_row_and_the_network_and_an_explicit_choice_always_wins(string family, bool rowHasIpv6, bool uplinkIpv6, bool ipv4Only) =>
        Assert.Equal(ipv4Only, ConnectionService.AppsIpv4For(family, rowHasIpv6, uplinkIpv6));

    static string ServerIds(IEnumerable<string> names, string product)
    {
        var map = new JsonObject(); int i = 0; foreach (var n in names) map[n] = new JsonObject { ["server_id"] = $"srv-{i++}", ["product"] = product };
        using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(Encoding.UTF8.GetBytes(map.ToJsonString()));
        return Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// The REAL VLESS subscription of the test person, served with the service's headers the way vpnbot sends them: the rows the row header marks get IPv6, the others and a later answer without the header do not.
    [RealDataFact]
    public async Task The_real_subscription_marks_exactly_the_rows_of_the_header_and_an_answer_without_it_takes_IPv6_away()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-rowcaps-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            var nodes = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("vless")).Item1; Assert.True(nodes.Count >= 4);
            var lib = new Library(new StateStore(Path.Combine(dir, "s.enc")), new SubscriptionService());
            var ids = ServerIds(nodes.Select(n => n.Name), "vless");
            using var srv = new RealBodyServer(RealData.Body("vless")) { ExtraHeaders = $"zapret-vpn-service: 1\r\nzapret-server-ids: {ids}\r\nzapret-row-caps: srv-0=v4,v6; srv-1=v4; srv-2=v4,v6\r\n" };
            var sub = await lib.AddSubscriptionAsync("real", srv.Url);
            var servers = lib.State.Servers.Where(s => s.SubscriptionId == sub.Id).ToList();
            var v6 = servers.Where(lib.RowHasIpv6).Select(s => s.ProviderName).OrderBy(n => n).ToList();
            Assert.Equal(new[] { nodes[0].Name, nodes[2].Name }.OrderBy(n => n), v6);
            srv.ExtraHeaders = $"zapret-vpn-service: 1\r\nzapret-server-ids: {ids}\r\n";   // the service took IPv6 away (no row carries it): the header is absent
            await lib.UpdateSubscriptionAsync(sub.Id, force: true);
            Assert.DoesNotContain(lib.State.Servers.Where(s => s.SubscriptionId == sub.Id), lib.RowHasIpv6);
            var stray = new StoredServer { Id = "x", Name = "own", ProviderName = nodes[0].Name, Scheme = "vless", Server = "198.51.100.7", Port = 443, SubscriptionId = "other" };
            Assert.False(lib.RowHasIpv6(stray));   // a server of another subscription or added by hand: IPv4 only
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Older_settings_migrate_the_old_switch_and_a_new_choice_survives_a_save()
    {
        Kvn.Core.Settings Load(string json) => System.Text.Json.JsonSerializer.Deserialize<Kvn.Core.Settings>(json)!;
        Assert.Equal("dual", Load("""{"AppsIpv4Only": false}""").AppsFamily);   // the person had turned the old switch off: IPv4 and IPv6 stays
        Assert.Equal("auto", Load("""{"AppsIpv4Only": true}""").AppsFamily);    // the old default: «Авто» now
        Assert.Equal("auto", Load("{}").AppsFamily);
        var chosen = Load("{}"); chosen.AppsFamilyIndex = 1; Assert.Equal("v4", chosen.AppsFamily);
        Assert.Equal("v4", Load(System.Text.Json.JsonSerializer.Serialize(chosen)).AppsFamily);
    }
}
