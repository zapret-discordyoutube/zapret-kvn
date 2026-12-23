using Kvn.Services;
using Kvn.Services.Subscriptions;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-16: «подписка просто пишется подпиской, по умолчанию давай писать название протокола». A subscription its provider did not name is
/// called after its protocols; one stored under the old generic «Подписка» gets them on its next update. REAL subscription bodies.
public class SubscriptionDefaultNameTests
{
    static Library NewLibrary() { var dir = Path.Combine(Path.GetTempPath(), "kvn-subname-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); return new Library(new StateStore(Path.Combine(dir, "state.dat")), new SubscriptionService()); }

    [Fact]
    public void Protocols_by_count_first_three_then_plus_n()
    {
        Assert.Equal("Hysteria2", SubscriptionLabels.DefaultName(new[] { "hy2", "hysteria2" }));
        Assert.Equal("VLESS · Hysteria2", SubscriptionLabels.DefaultName(new[] { "vless", "hy2", "vless" }));
        Assert.Equal("VLESS · Trojan · NaiveProxy · +1", SubscriptionLabels.DefaultName(new[] { "vless", "vless", "trojan", "trojan", "naive", "ss" }));
        Assert.Equal("Подписка", SubscriptionLabels.DefaultName(Array.Empty<string>()));
    }

    [Fact]
    public void A_link_without_a_name_gives_no_title_not_its_token()
    {
        Assert.Equal("", SubscriptionMetadata.Parse(new Dictionary<string, string>(), "https://sub.example-provider.net/sub/3J3jrb4jfc").Title);
        Assert.Equal("Мой", SubscriptionMetadata.Parse(new Dictionary<string, string>(), "https://sub.example-provider.net/sub/3J3jrb4jfc#%D0%9C%D0%BE%D0%B9").Title);
    }

    [RealDataFact]
    public async Task An_unnamed_subscription_is_called_after_its_protocols_and_the_old_generic_name_moves_to_them()
    {
        var lib = NewLibrary();
        using (var srv = new RealBodyServer(RealData.Body("hysteria2")) { Title = null }) await lib.AddSubscriptionAsync("", srv.Url);
        Assert.Equal("Hysteria2", lib.State.Subscriptions.Single().Name);

        var old = NewLibrary();
        using var again = new RealBodyServer(RealData.Body("hysteria2")) { Title = null };
        await old.AddSubscriptionAsync("", again.Url);
        old.State.Subscriptions.Single().Name = "Подписка";   // what an older version stored
        await old.UpdateSubscriptionAsync(old.State.Subscriptions.Single().Id, force: true);
        Assert.Equal("Hysteria2", old.State.Subscriptions.Single().Name);

        var named = NewLibrary();
        using (var srv = new RealBodyServer(RealData.Body("hysteria2")) { Title = "base64:WmFwcmV0IFZQTg==" }) await named.AddSubscriptionAsync("", srv.Url);
        Assert.Equal("Zapret VPN", named.State.Subscriptions.Single().Name);   // the provider's own name wins
    }
}
