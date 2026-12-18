using System.Text;
using Kvn.Import;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Field log 2026-12-18 (0.9.47, «Соединение прекращается через 1-3 часа, помогает только удаление подписки»): after a refresh of a provider that rotates its servers every connect failed with
/// «An item with the same key has already been added»: two stored servers carried one id. REAL subscription body; the refresh is the same list with one server listed once more under another name,
/// ahead of the original, which is how a rotating provider hands back a link whose id an older line still carries.
public class SubscriptionIdCollisionTests
{
    static Library NewLibrary(out string file)
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-idclash-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); file = Path.Combine(dir, "state.dat");
        return new Library(new StateStore(file), new SubscriptionService());
    }

    static List<string> Links(byte[] body)
    {
        var (nodes, _, _) = SubscriptionPayload.Parse(body);
        return nodes.Select(n => n.Link).Where(l => l.StartsWith("vless://", StringComparison.Ordinal)).ToList();
    }

    static string Renamed(string link, string name) { int hash = link.IndexOf('#'); return (hash < 0 ? link : link[..hash]) + "#" + Uri.EscapeDataString(name); }

    [RealDataFact]
    public async Task A_refresh_that_hands_back_an_old_link_never_gives_two_servers_one_id()
    {
        var links = Links(RealData.Body("vless")).Take(12).ToList(); Assert.True(links.Count >= 3, "the real VLESS capture has too few lines");
        var lib = NewLibrary(out _);
        using var srv = new RealBodyServer(Encoding.UTF8.GetBytes(string.Join("\n", links)));
        await lib.AddSubscriptionAsync("rotating", srv.Url);
        var firstId = lib.State.Servers.First(s => s.Link == links[0]).Id;

        srv.Body = Encoding.UTF8.GetBytes(string.Join("\n", new[] { Renamed(links[0], "Rotated copy") }.Concat(links)));
        var outcome = await lib.UpdateSubscriptionAsync(lib.State.Subscriptions.Single().Id, force: true);
        Assert.True(outcome.Success, outcome.Message);

        var ids = lib.State.Servers.Select(s => s.Id).ToList();
        Assert.Equal(links.Count + 1, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains(firstId, ids);   // the line that was there keeps its id (pins, measurements)
    }

    [RealDataFact]
    public async Task A_state_with_two_servers_on_one_id_is_repaired_on_load_and_the_first_keeps_it()
    {
        var links = Links(RealData.Body("vless")).Take(6).ToList();
        var lib = NewLibrary(out var file);
        using (var srv = new RealBodyServer(Encoding.UTF8.GetBytes(string.Join("\n", links)))) await lib.AddSubscriptionAsync("old", srv.Url);
        var keep = lib.State.Servers[0].Id; var second = lib.State.Servers[3];
        second.Id = keep;   // what 0.9.47 wrote after such a refresh
        lib.Rename(second.Id, "");   // any change writes the state
        lib.Flush();

        var again = new Library(new StateStore(file), new SubscriptionService());
        var ids = again.State.Servers.Select(s => s.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(keep, again.State.Servers[0].Id);
        Assert.StartsWith(keep, again.State.Servers[3].Id);
        Assert.NotEqual(keep, again.State.Servers[3].Id);
    }
}
